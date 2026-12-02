using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NVMeScan;

/// <summary>
/// Read-only ATA command layer (SATA SSD/HDD, PATA, best-effort USB bridges) via
/// IOCTL_ATA_PASS_THROUGH_DIRECT. Only non-destructive commands are ever sent:
/// IDENTIFY DEVICE (0xEC), SMART READ DATA/THRESHOLDS/STATUS/ENABLE (0xB0).
/// No self-test is executed, no log is written, no write opcode exists here.
/// </summary>
public static class AtaInterop
{
    private const uint IOCTL_ATA_PASS_THROUGH_DIRECT = 0x4D030;

    private const byte ATA_IDENTIFY = 0xEC;
    private const byte ATA_SMART = 0xB0;
    private const byte SMART_READ_DATA = 0xD0;
    private const byte SMART_READ_THRESHOLDS = 0xD1;
    private const byte SMART_ENABLE = 0xD8;
    private const byte SMART_RETURN_STATUS = 0xDA;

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

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct AtaPassThroughEx
    {
        public ushort Length;
        public ushort AtaFlags;
        public byte PathId;
        public byte TargetId;
        public byte Lun;
        public byte Reserved;
        public uint DataTransferLength;
        public uint TimeOutValue;
        public uint DataBufferOffset;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] PreviousTaskFile;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] CurrentTaskFile;
    }

    /// <summary>Sends a PIO data-in ATA command and returns 512 bytes. Never throws.</summary>
    private static bool AtaCommand(SafeFileHandle handle, byte command, byte features,
        byte sectorCount, byte lbaLo, byte lbaMid, byte lbaHi, byte[] data)
    {
        const int headerSize = 36;
        const int dataSize = 512;
        IntPtr buf = IntPtr.Zero;
        try
        {
            buf = Marshal.AllocHGlobal(headerSize + dataSize);
            for (int i = 0; i < headerSize + dataSize; i++) Marshal.WriteByte(buf, i, 0);

            var req = new AtaPassThroughEx
            {
                Length = headerSize,
                AtaFlags = 0x02, // DATA_IN
                DataTransferLength = (uint)dataSize,
                TimeOutValue = 20,
                DataBufferOffset = (uint)headerSize,
                PreviousTaskFile = new byte[8],
                CurrentTaskFile = new byte[8]
            };
            req.CurrentTaskFile[0] = features;
            req.CurrentTaskFile[1] = sectorCount;
            req.CurrentTaskFile[2] = lbaLo;
            req.CurrentTaskFile[3] = lbaMid;
            req.CurrentTaskFile[4] = lbaHi;
            req.CurrentTaskFile[5] = 0xA0;
            req.CurrentTaskFile[6] = command;
            Marshal.StructureToPtr(req, buf, false);

            if (!DeviceIoControl(handle, IOCTL_ATA_PASS_THROUGH_DIRECT,
                    buf, headerSize + dataSize, buf, headerSize + dataSize,
                    out int returned, IntPtr.Zero) || returned < headerSize)
                return false;

            byte status = Marshal.ReadByte(buf, headerSize - 2); // CurrentTaskFile[6] = Status
            if ((status & 0x01) != 0)
                return false; // ERR bit set

            Marshal.Copy(IntPtr.Add(buf, headerSize), data, 0, dataSize);
            return true;
        }
        catch { return false; }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
    }

    /// <summary>SMART RETURN STATUS without data transfer: Cyl 0x4F/0xC2 means OK.</summary>
    private static bool AtaSmartOk(SafeFileHandle handle)
    {
        const int headerSize = 36;
        IntPtr buf = IntPtr.Zero;
        try
        {
            buf = Marshal.AllocHGlobal(headerSize);
            for (int i = 0; i < headerSize; i++) Marshal.WriteByte(buf, i, 0);

            var req = new AtaPassThroughEx
            {
                Length = headerSize,
                AtaFlags = 0x01, // DRDY required, no data
                TimeOutValue = 15,
                DataBufferOffset = (uint)headerSize,
                PreviousTaskFile = new byte[8],
                CurrentTaskFile = new byte[8]
            };
            req.CurrentTaskFile[0] = SMART_RETURN_STATUS;
            req.CurrentTaskFile[3] = 0x4F;
            req.CurrentTaskFile[4] = 0xC2;
            req.CurrentTaskFile[5] = 0xA0;
            req.CurrentTaskFile[6] = ATA_SMART;
            Marshal.StructureToPtr(req, buf, false);

            if (!DeviceIoControl(handle, IOCTL_ATA_PASS_THROUGH_DIRECT,
                    buf, headerSize, buf, headerSize,
                    out int returned, IntPtr.Zero) || returned < headerSize)
                return false;

            byte status = Marshal.ReadByte(buf, headerSize - 2);
            if ((status & 0x01) != 0)
                return false;
            // Returned Cylinder registers carry the verdict.
            byte cylLo = Marshal.ReadByte(buf, 28 + 3);
            byte cylHi = Marshal.ReadByte(buf, 28 + 4);
            return cylLo == 0x4F && cylHi == 0xC2;
        }
        catch { return false; }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
    }

    private static string DecodeAtaString(byte[] data, int startWord, int wordCount)
    {
        var sb = new StringBuilder(wordCount * 2);
        for (int w = 0; w < wordCount; w++)
        {
            int off = (startWord + w) * 2;
            sb.Append((char)data[off + 1]);
            sb.Append((char)data[off]);
        }
        return sb.ToString().Trim();
    }

    public static bool TryIdentifyDevice(SafeFileHandle handle, out AtaIdentity identity)
    {
        identity = new AtaIdentity();
        var data = new byte[512];
        if (!AtaCommand(handle, ATA_IDENTIFY, 0, 0, 0, 0, 0, data))
            return false;

        identity.Serial = DecodeAtaString(data, 10, 10);
        identity.Firmware = DecodeAtaString(data, 23, 4);
        identity.Model = DecodeAtaString(data, 27, 40);
        if (string.IsNullOrWhiteSpace(identity.Model))
            return false;

        bool lba48 = (BitConverter.ToUInt16(data, 83 * 2) & (1 << 10)) != 0;
        ulong sectors = lba48
            ? BitConverter.ToUInt64(data, 100 * 2)
            : BitConverter.ToUInt32(data, 60 * 2);
        identity.CapacityBytes = (long)(sectors * 512UL);
        identity.IsSsd = BitConverter.ToUInt16(data, 217 * 2) == 0x0001;
        return true;
    }

    public static bool TryQueryAtaSmartLog(SafeFileHandle handle, out AtaSmartLog log)
    {
        log = new AtaSmartLog();
        var data = new byte[512];
        if (!AtaCommand(handle, ATA_SMART, SMART_READ_DATA, 0, 0, 0x4F, 0xC2, data))
            return false;

        var attrs = new Dictionary<int, (int Value, int Worst, long Raw)>();
        for (int i = 0; i < 30; i++)
        {
            int off = 2 + i * 12;
            int id = data[off];
            if (id == 0)
                continue;
            int val = data[off + 3], worst = data[off + 4];
            long raw = (long)BitConverter.ToUInt32(data, off + 5)
                     | ((long)BitConverter.ToUInt16(data, off + 9) << 32);
            attrs[id] = (val, worst, raw);
        }
        if (attrs.Count == 0)
            return false;

        // Optional but standard: enable SMART when supported but off.
        var thr = new byte[512];
        bool haveThresholds = AtaCommand(handle, ATA_SMART, SMART_READ_THRESHOLDS, 0, 0, 0x4F, 0xC2, thr);

        long Get(int id) => attrs.TryGetValue(id, out var a) ? a.Raw : 0;
        log.PowerOnHours = Get(9);
        log.PowerCycles = Get(12);
        log.UnsafeShutdowns = Get(192);
        log.Reallocated = Get(5);
        log.ReallocEvents = Get(196);
        log.Pending = Get(197);
        log.Uncorrectable = Get(198);
        log.ReportedUncorrectable = Get(187);
        log.CrcErrors = Get(199);
        log.EndToEndErrors = Get(184);
        log.CommandTimeouts = Get(188);

        if (attrs.TryGetValue(194, out var t194) && (t194.Raw & 0xFF) != 0)
            log.TemperatureCelsius = (int)(t194.Raw & 0xFF);
        else if (attrs.TryGetValue(190, out var t190) && (t190.Raw & 0xFF) != 0)
            log.TemperatureCelsius = (int)(t190.Raw & 0xFF);

        if (haveThresholds)
        {
            for (int i = 0; i < 30; i++)
            {
                int off = 2 + i * 12;
                int id = thr[off];
                if (id == 0 || !attrs.TryGetValue(id, out var a))
                    continue;
                int threshold = thr[off + 1];
                if (threshold > 0 && a.Value <= threshold)
                    log.FailingAttributeCount++;
            }
            log.AttributeFailing = log.FailingAttributeCount > 0;
        }

        log.SmartStatusOk = AtaSmartOk(handle);
        return true;
    }
}
