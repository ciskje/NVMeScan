using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NVMeScan;

public static class ReadOnlyGuard
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;

    public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;
    public const uint IOCTL_STORAGE_PROTOCOL_COMMAND = 0x002DD3C0;

    // Allowed non-destructive NVMe opcodes only
    private static readonly HashSet<byte> AllowedNvmeOpcodes =
    [
        0x02, // Admin Get Log Page / NVM Read
        0x06, // Admin Identify
        0x0C, // NVM Verify (Controller-internal ECC verify, zero write)
        0x14  // Admin Device Self-Test (Short 0x1 / Extended 0x2 / Abort 0xF)
    ];

    public static void AssertReadOnlyAccess(uint desiredAccess)
    {
        if ((desiredAccess & GENERIC_WRITE) != 0 || (desiredAccess != 0 && desiredAccess != GENERIC_READ))
            throw new InvalidOperationException($"ReadOnlyGuard blocked non-read access mask: 0x{desiredAccess:X8}");
    }

    public static void AssertSafeIoctl(uint ioctlCode, byte? nvmeOpcode = null)
    {
        if (ioctlCode is IOCTL_STORAGE_QUERY_PROPERTY or IOCTL_DISK_GET_DRIVE_GEOMETRY_EX)
            return;

        if (ioctlCode == IOCTL_STORAGE_PROTOCOL_COMMAND && nvmeOpcode.HasValue && AllowedNvmeOpcodes.Contains(nvmeOpcode.Value))
            return;

        throw new InvalidOperationException(
            $"ReadOnlyGuard blocked IOCTL 0x{ioctlCode:X8} (NVMe Opcode: {(nvmeOpcode.HasValue ? $"0x{nvmeOpcode.Value:X2}" : "none")})");
    }
}

public sealed class AlignedBuffer : IDisposable
{
    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;

    public IntPtr Pointer { get; private set; }
    public int Size { get; }

    public AlignedBuffer(int sizeBytes)
    {
        Size = (sizeBytes + 4095) & ~4095;
        Pointer = VirtualAlloc(IntPtr.Zero, (UIntPtr)Size, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        if (Pointer == IntPtr.Zero)
            throw new OutOfMemoryException("VirtualAlloc failed for page-aligned DMA buffer.");
    }

    public void Dispose()
    {
        if (Pointer != IntPtr.Zero)
        {
            VirtualFree(Pointer, UIntPtr.Zero, MEM_RELEASE);
            Pointer = IntPtr.Zero;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFree(IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);
}

public static class NvmeInterop
{
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_NO_BUFFERING = 0x20000000;

    private const int StorageDeviceProperty = 0;
    private const int StorageDeviceProtocolSpecificProperty = 49;
    private const int PropertyStandardQuery = 0;
    private const int ProtocolTypeNvme = 3;

    private const int NVMeDataTypeIdentify = 1;
    private const int NVMeDataTypeLogPage = 2;

    private const int NVME_IDENTIFY_CNS_CONTROLLER = 1;
    private const int NVME_LOG_PAGE_ERROR_INFO = 0x01;
    private const int NVME_LOG_PAGE_HEALTH_INFO = 0x02;
    private const int NVME_LOG_PAGE_DEVICE_SELF_TEST = 0x06;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        int nInBufferSize,
        IntPtr lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFilePointerEx(
        SafeFileHandle hFile,
        long liDistanceToMove,
        out long lpNewFilePointer,
        uint dwMoveMethod);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        IntPtr lpOverlapped);

    public static SafeFileHandle OpenDriveReadOnly(string devicePath, bool unbuffered, bool metadataOnly = false)
    {
        uint access = metadataOnly ? 0u : ReadOnlyGuard.GENERIC_READ;
        ReadOnlyGuard.AssertReadOnlyAccess(access);
        uint flags = unbuffered ? FILE_FLAG_NO_BUFFERING : 0u;
        return CreateFileW(devicePath, access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
    }

    public static List<NvmeDeviceInfo> EnumerateDrives()
    {
        var list = new List<NvmeDeviceInfo>();

        for (int i = 0; i < 16; i++)
        {
            string path = $@"\\.\PhysicalDrive{i}";
            using var hMeta = OpenDriveReadOnly(path, unbuffered: false, metadataOnly: true);
            if (hMeta.IsInvalid)
                continue;

            var info = new NvmeDeviceInfo
            {
                DriveNumber = i,
                DevicePath = path
            };

            QueryGeometry(hMeta, info);
            bool isNvme = QueryStorageDescriptor(hMeta, info);
            QueryNvmeIdentifyController(hMeta, info);

            if (TryQueryNvmeSmartLog(hMeta, out var smart) && smart != null)
            {
                info.Kind = DriveKind.Nvme;
                info.IsSsd = true;
                info.InterfaceLabel = string.IsNullOrWhiteSpace(info.NvmeVersion) ? "NVMe" : $"NVMe {info.NvmeVersion}";
                info.CurrentTempCelsius = smart.TemperatureCelsius;
                info.LastVerdict = (smart.MediaErrors > 0 || smart.CriticalWarning != 0)
                    ? RunVerdict.Fail
                    : (smart.PercentageUsed > 85 ? RunVerdict.Warn : RunVerdict.Pass);
                info.LastSummary = L10n.T("Dash.Summary", smart.TemperatureCelsius, smart.AvailableSparePct, smart.MediaErrors, smart.PowerOnHours);
                list.Add(info);
                continue;
            }

            // ATA fallback: SATA SSD/HDD, PATA, and USB bridges that pass commands through.
            if (AtaInterop.TryQueryAtaSmartLog(hMeta, out var ata) && ata != null &&
                AtaInterop.TryIdentifyDevice(hMeta, out var ataId))
            {
                info.Kind = DriveKind.Ata;
                info.IsSsd = ataId.IsSsd;
                info.Model = ataId.Model;
                info.Serial = ataId.Serial;
                info.Firmware = ataId.Firmware;
                if (ataId.CapacityBytes > 0)
                {
                    info.CapacityBytes = ataId.CapacityBytes;
                    info.TotalLba = ataId.CapacityBytes / Math.Max(512, info.SectorSize);
                }
                string prefix = info.BusDescription.Contains("USB") ? "USB · " : "";
                info.InterfaceLabel = prefix + (ataId.IsSsd ? "SATA SSD" : "SATA HDD");
                info.CurrentTempCelsius = ata.TemperatureCelsius;
                info.LastVerdict = (!ata.SmartStatusOk || ata.AttributeFailing || ata.Reallocated > 0
                        || ata.Pending > 0 || ata.Uncorrectable > 0 || ata.ReportedUncorrectable > 0)
                    ? RunVerdict.Fail
                    : RunVerdict.Pass;
                info.LastSummary = L10n.T("Dash.SummaryAta",
                    ata.TemperatureCelsius, ata.Reallocated, ata.Pending, ata.PowerOnHours);
                list.Add(info);
            }
            else if (info.CapacityBytes > 0 || isNvme)
            {
                list.Add(info);
            }
        }

        return list;
    }

    private static void QueryGeometry(SafeFileHandle handle, NvmeDeviceInfo info)
    {
        ReadOnlyGuard.AssertSafeIoctl(ReadOnlyGuard.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX);
        int size = 64;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (DeviceIoControl(handle, ReadOnlyGuard.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, IntPtr.Zero, 0, buf, size, out int ret, IntPtr.Zero) && ret >= 32)
            {
                int bytesPerSector = Marshal.ReadInt32(buf, 20);
                long diskSize = Marshal.ReadInt64(buf, 24);
                if (bytesPerSector > 0 && diskSize > 0)
                {
                    info.SectorSize = bytesPerSector;
                    info.CapacityBytes = diskSize;
                    info.TotalLba = diskSize / bytesPerSector;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static bool QueryStorageDescriptor(SafeFileHandle handle, NvmeDeviceInfo info)
    {
        ReadOnlyGuard.AssertSafeIoctl(ReadOnlyGuard.IOCTL_STORAGE_QUERY_PROPERTY);
        int inSize = 12;
        int outSize = 1024;
        IntPtr inBuf = Marshal.AllocHGlobal(inSize);
        IntPtr outBuf = Marshal.AllocHGlobal(outSize);
        try
        {
            Marshal.WriteInt32(inBuf, 0, StorageDeviceProperty);
            Marshal.WriteInt32(inBuf, 4, PropertyStandardQuery);
            Marshal.WriteInt32(inBuf, 8, 0);

            if (!DeviceIoControl(handle, ReadOnlyGuard.IOCTL_STORAGE_QUERY_PROPERTY, inBuf, inSize, outBuf, outSize, out int ret, IntPtr.Zero) || ret < 36)
                return false;

            int vendorOffset = Marshal.ReadInt32(outBuf, 12);
            int productOffset = Marshal.ReadInt32(outBuf, 16);
            int revOffset = Marshal.ReadInt32(outBuf, 20);
            int serialOffset = Marshal.ReadInt32(outBuf, 24);
            byte busType = Marshal.ReadByte(outBuf, 28); // 0x11 (17) == BusTypeNvme

            string vendor = ReadAsciiZ(outBuf, vendorOffset, ret);
            string product = ReadAsciiZ(outBuf, productOffset, ret);
            string rev = ReadAsciiZ(outBuf, revOffset, ret);
            string serial = ReadAsciiZ(outBuf, serialOffset, ret);

            string fullModel = $"{vendor} {product}".Trim();
            if (!string.IsNullOrWhiteSpace(fullModel))
                info.Model = fullModel;
            if (!string.IsNullOrWhiteSpace(rev))
                info.Firmware = rev.Trim();
            if (!string.IsNullOrWhiteSpace(serial))
                info.Serial = serial.Trim();

            info.BusDescription = busType switch
            {
                17 => "PCIe NVMe",
                11 => "SATA",
                7 => "USB bridge (inner disk hidden)",
                3 => "ATA",
                8 => "RAID",
                1 => "SCSI",
                2 => "ATAPI",
                _ => $"Bus 0x{busType:X2}"
            };
            return busType == 17;
        }
        finally
        {
            Marshal.FreeHGlobal(inBuf);
            Marshal.FreeHGlobal(outBuf);
        }
    }

    public static void QueryNvmeIdentifyController(SafeFileHandle handle, NvmeDeviceInfo info)
    {
        if (!TryQueryNvmeProtocolData(handle, NVMeDataTypeIdentify, NVME_IDENTIFY_CNS_CONTROLLER, 0, 4096, out byte[]? data) || data == null)
            return;

        string sn = Encoding.ASCII.GetString(data, 4, 20).Trim();
        string mn = Encoding.ASCII.GetString(data, 24, 40).Trim();
        string fr = Encoding.ASCII.GetString(data, 64, 8).Trim();

        if (!string.IsNullOrWhiteSpace(sn)) info.Serial = sn;
        if (!string.IsNullOrWhiteSpace(mn)) info.Model = mn;
        if (!string.IsNullOrWhiteSpace(fr)) info.Firmware = fr;

        uint ver = BitConverter.ToUInt32(data, 80);
        if (ver != 0)
        {
            uint major = (ver >> 16) & 0xFFFF;
            uint minor = (ver >> 8) & 0xFF;
            info.NvmeVersion = $"{major}.{minor}";
        }

        // ONCS (Optional NVM Command Support) at offset 520: bit 7 = Verify command support
        ushort oncs = BitConverter.ToUInt16(data, 520);
        info.SupportsVerify0x0C = (oncs & (1 << 7)) != 0;
    }

    public static bool TryQueryNvmeSmartLog(SafeFileHandle handle, out NvmeSmartLog log)
    {
        log = new NvmeSmartLog();
        if (!TryQueryNvmeProtocolData(handle, NVMeDataTypeLogPage, NVME_LOG_PAGE_HEALTH_INFO, 0, 512, out byte[]? data) || data == null || data.Length < 192)
            return false;

        log.CriticalWarning = data[0];
        ushort tempKelvin = BitConverter.ToUInt16(data, 1);
        log.TemperatureCelsius = tempKelvin > 200 ? (tempKelvin - 273) : 36;
        log.AvailableSparePct = data[3];
        log.AvailableSpareThresholdPct = data[4];
        log.PercentageUsed = data[5];
        log.DataUnitsRead = BitConverter.ToInt64(data, 32);
        log.DataUnitsWritten = BitConverter.ToInt64(data, 48);
        log.PowerOnHours = BitConverter.ToInt64(data, 128);
        log.UnsafeShutdowns = BitConverter.ToInt64(data, 144);
        log.PowerCycles = BitConverter.ToInt64(data, 112);
        log.HostReadCommands = BitConverter.ToInt64(data, 64);
        log.HostWriteCommands = BitConverter.ToInt64(data, 80);
        log.ControllerBusyTimeMinutes = BitConverter.ToInt64(data, 96);
        log.MediaErrors = BitConverter.ToInt64(data, 160);
        log.ErrorLogEntries = BitConverter.ToInt64(data, 176);
        log.ReallocatedBlocks = Math.Max(0, 100 - log.AvailableSparePct);
        return true;
    }

    /// <summary>
    /// Latest NVMe Error Information Log (0x01) entry: first non-zero 64-byte record.
    /// Returns "" when the log is empty/unreadable (read-only).
    /// </summary>
    public static string QueryNvmeLatestErrorSummary(SafeFileHandle handle)
    {
        if (!TryQueryNvmeProtocolData(handle, NVMeDataTypeLogPage, NVME_LOG_PAGE_ERROR_INFO, 0, 4096, out byte[]? data) || data == null)
            return "";

        for (int i = 0; i < 64; i++)
        {
            int off = i * 64;
            if (off + 64 > data.Length)
                break;
            ulong count = BitConverter.ToUInt64(data, off);
            if (count == 0)
                continue;
            ushort sqid = BitConverter.ToUInt16(data, off + 8);
            ushort status = BitConverter.ToUInt16(data, off + 12);
            return $"#{count} SQID {sqid} / SC 0x{status:X4}";
        }
        return "";
    }

    public static bool TryQueryNvmeSelfTestLog(SafeFileHandle handle, out NvmeSelfTestLog dstLog)
    {
        dstLog = new NvmeSelfTestLog();
        if (!TryQueryNvmeProtocolData(handle, NVMeDataTypeLogPage, NVME_LOG_PAGE_DEVICE_SELF_TEST, 0, 564, out byte[]? data) || data == null || data.Length < 4)
            return false;

        dstLog.CurrentOperation = (byte)(data[0] & 0x0F);
        dstLog.CurrentCompletionPct = (byte)(data[1] & 0x7F);

        // Up to 20 descriptors starting at offset 4, each 28 bytes
        for (int i = 0; i < 20; i++)
        {
            int off = 4 + i * 28;
            if (off + 28 > data.Length)
                break;

            byte statusByte = data[off];
            byte resultCode = (byte)(statusByte & 0x0F);
            byte dstCode = (byte)((statusByte >> 4) & 0x0F);
            if (resultCode == 0x0F || dstCode == 0)
                continue;

            dstLog.Entries.Add(new NvmeSelfTestEntry
            {
                Slot = i + 1,
                SelfTestCode = dstCode,
                ResultCode = resultCode,
                PowerOnHours = BitConverter.ToInt64(data, off + 4),
                NamespaceId = BitConverter.ToUInt32(data, off + 12),
                FailingLba = BitConverter.ToUInt64(data, off + 16),
                StatusCodeType = data[off + 25],
                StatusCode = data[off + 26]
            });
        }
        return true;
    }

    private static bool TryQueryNvmeProtocolData(SafeFileHandle handle, int dataType, int requestValue, int subValue, int payloadSize, out byte[]? payload)
    {
        payload = null;
        ReadOnlyGuard.AssertSafeIoctl(ReadOnlyGuard.IOCTL_STORAGE_QUERY_PROPERTY);

        // STORAGE_PROPERTY_QUERY (8 bytes prefix) + STORAGE_PROTOCOL_SPECIFIC_DATA (40 bytes) = 48 bytes header
        int headerSize = 48;
        int totalSize = headerSize + payloadSize;
        IntPtr buffer = Marshal.AllocHGlobal(totalSize);
        try
        {
            for (int i = 0; i < totalSize; i++) Marshal.WriteByte(buffer, i, 0);

            Marshal.WriteInt32(buffer, 0, StorageDeviceProtocolSpecificProperty);
            Marshal.WriteInt32(buffer, 4, PropertyStandardQuery);
            Marshal.WriteInt32(buffer, 8, ProtocolTypeNvme);
            Marshal.WriteInt32(buffer, 12, dataType);
            Marshal.WriteInt32(buffer, 16, requestValue);
            Marshal.WriteInt32(buffer, 20, subValue);
            Marshal.WriteInt32(buffer, 24, 40); // Offset from STORAGE_PROTOCOL_SPECIFIC_DATA start (byte 8) to payload (byte 48)
            Marshal.WriteInt32(buffer, 28, payloadSize);

            if (!DeviceIoControl(handle, ReadOnlyGuard.IOCTL_STORAGE_QUERY_PROPERTY, buffer, totalSize, buffer, totalSize, out int returned, IntPtr.Zero))
                return false;

            if (returned < headerSize)
                return false;

            payload = new byte[payloadSize];
            Marshal.Copy(IntPtr.Add(buffer, headerSize), payload, 0, payloadSize);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static (bool Success, double ElapsedMs, int Win32Error) ReadAlignedChunk(
        SafeFileHandle handle,
        long byteOffset,
        AlignedBuffer buffer,
        int bytesToRead)
    {
        if (!SetFilePointerEx(handle, byteOffset, out _, 0))
            return (false, 0, Marshal.GetLastWin32Error());

        long t0 = Stopwatch.GetTimestamp();
        bool ok = ReadFile(handle, buffer.Pointer, (uint)bytesToRead, out uint bytesRead, IntPtr.Zero);
        long t1 = Stopwatch.GetTimestamp();
        double elapsedMs = (t1 - t0) * 1000.0 / Stopwatch.Frequency;

        if (!ok || bytesRead == 0)
            return (false, elapsedMs, Marshal.GetLastWin32Error());

        return (true, elapsedMs, 0);
    }

    private static string ReadAsciiZ(IntPtr basePtr, int offset, int maxLen)
    {
        if (offset <= 0 || offset >= maxLen)
            return "";
        var sb = new StringBuilder();
        for (int i = offset; i < maxLen; i++)
        {
            byte b = Marshal.ReadByte(basePtr, i);
            if (b == 0) break;
            if (b >= 32 && b < 127) sb.Append((char)b);
        }
        return sb.ToString();
    }
}
