using System.Reflection;
using System.Text.Json.Serialization;

namespace NVMeScan;

public static class SurfaceMapConfig
{
    public const int TotalCells = 1024; // 64 cols x 16 rows — small squares, fine granularity
}

public static class AppVersion
{
    public static string Current
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.1";
        }
    }
}

public enum RunVerdict
{
    Pass,
    Warn,
    Fail,
    Running
}

public enum BlockCellState
{
    Unscanned = 0,
    FastLt1Ms = 1,
    Normal1To10Ms = 2,
    SlowLeakageRetry = 3,
    BadUre = 4
}

public enum ForensicDiagnosisType
{
    ChargeLeakageRetention,
    OxideCellWear,
    AutoRefreshedByFtl,
    TransientJitterIgnored,
    UnrecoverableUre
}

public sealed class NvmeDeviceInfo
{
    public int DriveNumber { get; set; }
    public string DevicePath { get; set; } = "";
    public string Model { get; set; } = "Unknown NVMe SSD";
    public string Serial { get; set; } = "N/A";
    public string Firmware { get; set; } = "N/A";
    public string NvmeVersion { get; set; } = "1.4";
    public string BusDescription { get; set; } = "PCIe NVMe";
    public long CapacityBytes { get; set; }
    public long TotalLba { get; set; }
    public int SectorSize { get; set; } = 512;
    public bool SupportsVerify0x0C { get; set; }
    public bool IsDemoDevice { get; set; }
    public int CurrentTempCelsius { get; set; } = 36;
    public RunVerdict LastVerdict { get; set; } = RunVerdict.Pass;
    public string LastSummary { get; set; } = "Ready for read-only verification";

    public double CapacityGb => Math.Round(CapacityBytes / 1_000_000_000.0, 1);

    public string SubtitleText =>
        $"{Serial} · {CapacityGb:0.0} GB · {BusDescription} · NVMe {NvmeVersion} · FW {Firmware}";
}

public sealed class NvmeSmartLog
{
    public byte CriticalWarning { get; set; }
    public int TemperatureCelsius { get; set; } = 34;
    public int AvailableSparePct { get; set; } = 100;
    public int AvailableSpareThresholdPct { get; set; } = 10;
    public int PercentageUsed { get; set; }
    public long DataUnitsRead { get; set; }
    public long DataUnitsWritten { get; set; }
    public long PowerOnHours { get; set; }
    public long UnsafeShutdowns { get; set; }
    public long MediaErrors { get; set; }
    public long ErrorLogEntries { get; set; }
    public long ReallocatedBlocks { get; set; }
    public long PendingUnstableLba { get; set; }
    public long CrcErrors { get; set; }

    public NvmeSmartLog Clone() => (NvmeSmartLog)MemberwiseClone();
}

public sealed class SmartDiffRow
{
    public string Metric { get; set; } = "";
    public long Before { get; set; }
    public long After { get; set; }
    public long Delta => After - Before;
    public bool IsAdverse { get; set; }

    [JsonIgnore]
    public string DeltaFormatted => Delta > 0 ? $"+{Delta}" : Delta.ToString();
}

public sealed class NvmeSelfTestEntry
{
    public int Slot { get; set; }
    public byte SelfTestCode { get; set; }
    public byte ResultCode { get; set; }
    public long PowerOnHours { get; set; }
    public uint NamespaceId { get; set; }
    public ulong FailingLba { get; set; }
    public byte StatusCodeType { get; set; }
    public byte StatusCode { get; set; }

    public string TypeLabel => SelfTestCode switch
    {
        0x1 => "Short DST (0x1)",
        0x2 => "Extended DST (0x2)",
        _ => $"DST (0x{SelfTestCode:X})"
    };

    public string ResultLabel => ResultCode switch
    {
        0x0 => "Completed without error",
        0x1 => "Aborted by command",
        0x2 => "Aborted by controller reset",
        0x3 => "Aborted due to namespace removal",
        0x4 => "Aborted due to format",
        0x5 => "Fatal error",
        0x6 => "Completed with unknown failed segment",
        0x7 => "Completed with failed NAND segment",
        0x8 => "Interrupted",
        _ => $"Code 0x{ResultCode:X}"
    };
}

public sealed class NvmeSelfTestLog
{
    public byte CurrentOperation { get; set; }
    public byte CurrentCompletionPct { get; set; }
    public List<NvmeSelfTestEntry> Entries { get; set; } = [];
}

public sealed class SlowBlockForensicRecord
{
    public long Lba { get; set; }
    public double OffsetGb { get; set; }
    public string FilePath { get; set; } = "[Free space / Unallocated]";
    public int FileLastWriteDays { get; set; } = -1;
    public double InitialScanMs { get; set; }
    public bool IsReadError { get; set; }
    public double[] CacheFlushedPassesMs { get; set; } = new double[5];
    public double Verify0x0CMs { get; set; }
    public string EstimatedRetryMode { get; set; } = "";
    public ForensicDiagnosisType Diagnosis { get; set; }

    [JsonIgnore]
    public string LbaDisplay => Lba.ToString("N0");

    [JsonIgnore]
    public string InitialDisplay => IsReadError ? "ERR" : $"{InitialScanMs:0.#} ms";

    [JsonIgnore]
    public string WriteAgeDisplay =>
        FileLastWriteDays < 0 ? "Unallocated" :
        FileLastWriteDays == 0 ? "Today" :
        FileLastWriteDays < 30 ? $"{FileLastWriteDays} days ago" :
        $"{Math.Max(1, FileLastWriteDays / 30)} mo ago";

    [JsonIgnore]
    public string DiagnosisLabel => Diagnosis switch
    {
        ForensicDiagnosisType.ChargeLeakageRetention => "Charge leakage (Retention)",
        ForensicDiagnosisType.OxideCellWear => "Oxide cell wear",
        ForensicDiagnosisType.AutoRefreshedByFtl => "Auto-refreshed by FTL",
        ForensicDiagnosisType.TransientJitterIgnored => "Transient jitter (Ignored)",
        ForensicDiagnosisType.UnrecoverableUre => "Unrecoverable URE",
        _ => "Unknown"
    };
}

public sealed class ScanSettings
{
    public bool UseExtendedSelfTest { get; set; }
    public bool PreferNvmeVerify0x0C { get; set; }
    public int ChunkSizeKb { get; set; } = 1024;
    public double SlowThresholdMs { get; set; } = 10.0;
    public int ForensicsPassCount { get; set; } = 5;
    public int CacheEvictMegabytes { get; set; } = 64;
    public int ThermalPauseCelsius { get; set; } = 72;
    public int ThermalResumeCelsius { get; set; } = 58;
    public int SurfaceScanPercent { get; set; } = 100; // 25, 50, 75, 100 (steps of 25%)
}

public sealed class RunRecord
{
    public string RunId { get; set; } = $"run_{DateTime.UtcNow:yyyyMMdd_HHmmss}";
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime FinishedAtUtc { get; set; } = DateTime.UtcNow;
    public bool ReadOnlyEnforced { get; set; } = true;
    public int SurfaceScanPercent { get; set; } = 100;
    public string DevicePath { get; set; } = "";
    public string DeviceModel { get; set; } = "";
    public string DeviceSerial { get; set; } = "";
    public string DeviceFirmware { get; set; } = "";
    public long CapacityBytes { get; set; }
    public long ScannedBytes { get; set; }
    public long TotalLba { get; set; }
    public long CurrentLba { get; set; }
    public RunVerdict Verdict { get; set; } = RunVerdict.Pass;
    public string VerdictReason { get; set; } = "";
    public double AvgSpeedMbps { get; set; }
    public int PeakTemperatureC { get; set; }
    public long FastBlocksCount { get; set; }
    public long NormalBlocksCount { get; set; }
    public long SlowLeakageBlocksCount { get; set; }
    public long BadUreBlocksCount { get; set; }
    public List<SmartDiffRow> SmartDiff { get; set; } = [];
    public List<SlowBlockForensicRecord> Forensics { get; set; } = [];
    public BlockCellState[] BlockMap { get; set; } = new BlockCellState[SurfaceMapConfig.TotalCells];
}

public sealed class AuditEntry
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string DriveSerial { get; set; } = "";
    public string Operation { get; set; } = "";
    public RunVerdict Verdict { get; set; } = RunVerdict.Pass;
}
