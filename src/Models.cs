using System.Reflection;
using System.Text.Json.Serialization;

namespace NVMeScan;

/// <summary>Drive family: NVMe (Log Pages) vs ATA (SMART attributes). Covers SATA SSD/HDD, PATA and pass-through USB.</summary>
public enum DriveKind
{
    Nvme,
    Ata
}

/// <summary>Minimal common health data shared by NVMe and ATA logs (live temperature tracking).</summary>
public interface IHealthLog
{
    int TemperatureCelsius { get; }
}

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
    UnrecoverableUre,
    SlowSectorHdd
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
    public DriveKind Kind { get; set; } = DriveKind.Nvme;
    public bool IsSsd { get; set; } = true;
    public string InterfaceLabel { get; set; } = "NVMe";
    public int CurrentTempCelsius { get; set; } = 36;
    public RunVerdict LastVerdict { get; set; } = RunVerdict.Pass;
    public string LastSummary { get; set; } = "Ready for read-only verification";

    public double CapacityGb => Math.Round(CapacityBytes / 1_000_000_000.0, 1);

    public string SubtitleText =>
        $"{Serial} · {CapacityGb:0.0} GB · {BusDescription} · {InterfaceLabel} · FW {Firmware}";
}

public sealed class NvmeSmartLog : IHealthLog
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
    public long PowerCycles { get; set; }
    public long HostReadCommands { get; set; }
    public long HostWriteCommands { get; set; }
    public long ControllerBusyTimeMinutes { get; set; }
    public long MediaErrors { get; set; }
    public long ErrorLogEntries { get; set; }
    public long ReallocatedBlocks { get; set; }
    public long PendingUnstableLba { get; set; }
    public long CrcErrors { get; set; }

    public NvmeSmartLog Clone() => (NvmeSmartLog)MemberwiseClone();
}

/// <summary>ATA SMART snapshot (SATA SSD/HDD, PATA, pass-through USB). Field semantics mirror NvmeSmartLog where applicable.</summary>
public sealed class AtaSmartLog : IHealthLog
{
    public int TemperatureCelsius { get; set; } = 36;
    public long PowerOnHours { get; set; }
    public long PowerCycles { get; set; }
    public long UnsafeShutdowns { get; set; }
    public long Reallocated { get; set; }
    public long ReallocEvents { get; set; }
    public long Pending { get; set; }
    public long Uncorrectable { get; set; }
    public long ReportedUncorrectable { get; set; }
    public long CrcErrors { get; set; }
    public long EndToEndErrors { get; set; }
    public long CommandTimeouts { get; set; }
    public bool SmartStatusOk { get; set; } = true;
    public bool AttributeFailing { get; set; }
    public int FailingAttributeCount { get; set; }

    public AtaSmartLog Clone() => (AtaSmartLog)MemberwiseClone();
}

/// <summary>ATA IDENTIFY DEVICE result.</summary>
public sealed class AtaIdentity
{
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Firmware { get; set; } = "";
    public long CapacityBytes { get; set; }
    public bool IsSsd { get; set; }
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
        FileLastWriteDays < 0 ? L10n.T("Age.Unallocated") :
        FileLastWriteDays == 0 ? L10n.T("Age.Today") :
        FileLastWriteDays < 30 ? L10n.T("Age.Days", FileLastWriteDays) :
        L10n.T("Age.Months", Math.Max(1, FileLastWriteDays / 30));

    [JsonIgnore]
    public string DiagnosisLabel => Diagnosis switch
    {
        ForensicDiagnosisType.ChargeLeakageRetention => L10n.T("Diag.Leakage"),
        ForensicDiagnosisType.OxideCellWear => L10n.T("Diag.Wear"),
        ForensicDiagnosisType.AutoRefreshedByFtl => L10n.T("Diag.Refreshed"),
        ForensicDiagnosisType.TransientJitterIgnored => L10n.T("Diag.Jitter"),
        ForensicDiagnosisType.UnrecoverableUre => L10n.T("Diag.Ure"),
        ForensicDiagnosisType.SlowSectorHdd => L10n.T("Diag.SlowSector"),
        _ => "Unknown"
    };
}

/// <summary>Single live-throughput sample for the speed graph (EMA, MB/s).</summary>
public sealed class SpeedSample
{
    public long ElapsedMs { get; set; }
    public double Mbps { get; set; }
}

/// <summary>Single temperature sample for the temperature graph (°C, Log 0x02).</summary>
public sealed class TempSample
{
    public long ElapsedMs { get; set; }
    public int Celsius { get; set; }
}

/// <summary>Vertical marker on the speed graph where a slow/bad block was found.</summary>
public sealed class SpeedEventMark
{
    public int SampleIndex { get; set; }
    public bool IsBad { get; set; } // false = slow/leakage (amber), true = URE (red)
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
    public bool HighPriority { get; set; } = true;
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
    public double LiveSpeedMbps { get; set; }
    /// <summary>Maximum sequential read speed from the multi-queue peak burst (QD=8), MB/s.</summary>
    public double PeakSpeedMbps { get; set; }
    public List<SpeedSample> SpeedHistory { get; set; } = [];
    public List<SpeedEventMark> SpeedEventMarks { get; set; } = [];
    public List<TempSample> TempHistory { get; set; } = [];
    public int LiveTemperatureC { get; set; }
    public int OsDiskEventsDuringRun { get; set; }
    public string OsDiskEventSummary { get; set; } = "";
    public string FwLatestErrorBefore { get; set; } = "";
    public string FwLatestErrorAfter { get; set; } = "";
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
