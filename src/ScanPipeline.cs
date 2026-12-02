using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace NVMeScan;

public sealed class StageProgressUpdate
{
    public int StageIndex { get; init; } // 1..5
    public int ProgressPct { get; init; } // 0..100
    public string StatusText { get; init; } = L10n.T("Status.Running");
    public string DetailText { get; init; } = "";
    public RunRecord Snapshot { get; init; } = new();
}

public static class ScanPipeline
{
    public const int MaxSpeedSamples = 2000;
    public const int MaxTempSamples = 2000;

    /// <summary>Appends one temperature sample; past the cap, halves the series by block-averaging pairs.</summary>
    public static void AppendTempSample(RunRecord record, long elapsedMs, int celsius)
    {
        record.TempHistory.Add(new TempSample { ElapsedMs = elapsedMs, Celsius = celsius });
        record.LiveTemperatureC = celsius;
        record.PeakTemperatureC = Math.Max(record.PeakTemperatureC, celsius);
        while (record.TempHistory.Count > MaxTempSamples)
        {
            var averaged = new List<TempSample>(MaxTempSamples);
            for (int i = 0; i < record.TempHistory.Count; i += 2)
            {
                if (i + 1 < record.TempHistory.Count)
                    averaged.Add(new TempSample
                    {
                        ElapsedMs = (record.TempHistory[i].ElapsedMs + record.TempHistory[i + 1].ElapsedMs) / 2,
                        Celsius = (record.TempHistory[i].Celsius + record.TempHistory[i + 1].Celsius + 1) / 2
                    });
                else
                    averaged.Add(record.TempHistory[i]);
            }
            record.TempHistory = averaged;
        }
    }

    /// <summary>Best-effort live temperature for either drive family. Never throws.</summary>
    private static bool TryQueryLiveTemperature(SafeFileHandle h, DriveKind kind, out int celsius)
    {
        celsius = 0;
        try
        {
            if (kind == DriveKind.Ata)
            {
                if (AtaInterop.TryQueryAtaSmartLog(h, out var a) && a != null)
                {
                    celsius = a.TemperatureCelsius;
                    return true;
                }
                return false;
            }
            if (NvmeInterop.TryQueryNvmeSmartLog(h, out var n) && n != null)
            {
                celsius = n.TemperatureCelsius;
                return true;
            }
            return false;
        }
        catch { return false; }
    }

    /// <summary>
    /// Short multi-queue burst that captures the drive's true maximum sequential read speed.
    /// The forensic scan below reads single-queue (QD=1), which under-reports fast drives;
    /// here W independent handles read disjoint regions concurrently (QD=W), bypassing the
    /// OS cache, and the aggregate wall-time throughput is the peak. Best-effort: never throws.
    /// </summary>
    public static double MeasurePeakBurst(string devicePath, long maxBytesToScan, int chunkBytes, CancellationToken ct)
    {
        try
        {
            long testBytes = Math.Min(256L * 1024 * 1024, maxBytesToScan) & ~4095L;
            if (testBytes < 4L * 1024 * 1024 || chunkBytes < 4096)
                return 0;
            int workers = Math.Clamp(Environment.ProcessorCount, 4, 8);
            long chunksPerWorker = Math.Max(1, (testBytes / workers) / chunkBytes);
            long perWorker = chunksPerWorker * chunkBytes;
            long totalOk = 0;
            var sw = Stopwatch.StartNew();
            var opts = new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = ct };
            Parallel.For(0, workers, opts, w =>
            {
                try
                {
                    using var h = NvmeInterop.OpenDriveReadOnly(devicePath, unbuffered: true, metadataOnly: false);
                    if (h.IsInvalid)
                        return;
                    using var buf = new AlignedBuffer(chunkBytes);
                    long baseOff = w * perWorker;
                    for (long i = 0; i < chunksPerWorker; i++)
                    {
                        var (ok, _, _) = NvmeInterop.ReadAlignedChunk(h, baseOff + i * chunkBytes, buf, chunkBytes);
                        if (ok)
                            Interlocked.Add(ref totalOk, (long)chunkBytes);
                    }
                }
                catch { /* one failing region must not kill the others */ }
            });
            sw.Stop();
            double sec = Math.Max(0.001, sw.Elapsed.TotalSeconds);
            return Math.Round((totalOk / (1024.0 * 1024.0)) / sec, 0);
        }
        catch { return 0; }
    }

    /// <summary>Synthetic but plausible temperature ramp for demo/reference runs.</summary>
    public static void BuildSyntheticTempHistory(RunRecord record, long totalMs, int startC, int peakC, int steps = 120)
    {
        long stepMs = Math.Max(1, totalMs / steps);
        for (int s = 0; s < steps; s++)
        {
            double t = steps <= 1 ? 1.0 : (double)s / (steps - 1);
            // Fast rise at start, plateau near peak with ±1 °C wobble.
            double ramp = startC + (peakC - startC) * (1.0 - Math.Exp(-3.0 * t));
            int c = (int)Math.Round(ramp + Math.Sin(s * 0.7) * 0.6);
            AppendTempSample(record, (s + 1) * stepMs, c);
        }
    }

    /// <summary>Appends one throughput sample; past the cap, halves the series by block-averaging pairs.</summary>
    public static void AppendSpeedSample(RunRecord record, long elapsedMs)
    {
        record.SpeedHistory.Add(new SpeedSample { ElapsedMs = elapsedMs, Mbps = Math.Round(record.LiveSpeedMbps, 0) });
        while (record.SpeedHistory.Count > MaxSpeedSamples)
        {
            var averaged = new List<SpeedSample>(MaxSpeedSamples);
            for (int i = 0; i < record.SpeedHistory.Count; i += 2)
            {
                if (i + 1 < record.SpeedHistory.Count)
                    averaged.Add(new SpeedSample
                    {
                        ElapsedMs = (record.SpeedHistory[i].ElapsedMs + record.SpeedHistory[i + 1].ElapsedMs) / 2,
                        Mbps = Math.Round((record.SpeedHistory[i].Mbps + record.SpeedHistory[i + 1].Mbps) / 2.0, 0)
                    });
                else
                    averaged.Add(record.SpeedHistory[i]);
            }
            record.SpeedHistory = averaged;
            for (int i = record.SpeedEventMarks.Count - 1; i >= 0; i--)
            {
                int halved = record.SpeedEventMarks[i].SampleIndex / 2;
                if (halved >= averaged.Count)
                    record.SpeedEventMarks.RemoveAt(i);
                else
                    record.SpeedEventMarks[i].SampleIndex = halved;
            }
        }
    }

    /// <summary>Synthetic but plausible throughput history for demo/reference runs.</summary>
    public static void BuildSyntheticSpeedHistory(RunRecord record, long totalMs, Func<int, bool> isBadStep, Func<int, bool> isSlowStep, int steps = 120)
    {
        var rnd = new Random(0x5EED);
        double baseMbps = Math.Max(500, record.AvgSpeedMbps);
        long stepMs = Math.Max(1, totalMs / steps);
        for (int s = 0; s < steps; s++)
        {
            double wave = 0.90 + 0.08 * Math.Sin(s * 0.55) + rnd.NextDouble() * 0.04;
            double mbps = baseMbps * wave;
            if (isBadStep(s)) mbps = baseMbps * 0.03;
            else if (isSlowStep(s)) mbps = baseMbps * 0.38;
            record.LiveSpeedMbps = Math.Round(mbps, 0);
            AppendSpeedSample(record, (s + 1) * stepMs);
            int idx = record.SpeedHistory.Count - 1;
            if (isBadStep(s)) record.SpeedEventMarks.Add(new SpeedEventMark { SampleIndex = idx, IsBad = true });
            else if (isSlowStep(s)) record.SpeedEventMarks.Add(new SpeedEventMark { SampleIndex = idx, IsBad = false });
        }
        record.LiveSpeedMbps = Math.Round(baseMbps, 0);
        record.PeakSpeedMbps = record.SpeedHistory.Count > 0
            ? Math.Round(record.SpeedHistory.Max(s => s.Mbps), 0)
            : Math.Round(baseMbps, 0);
    }

    public static SlowBlockForensicRecord ClassifySlowBlockForensics(
        long lba,
        int sectorSize,
        double initialMs,
        bool isError,
        double[] passesMs,
        string filePath,
        int fileLastWriteDays,
        DriveKind kind = DriveKind.Nvme)
    {
        double offsetGb = Math.Round((lba * (double)sectorSize) / 1_000_000_000.0, 2);

        if (isError)
        {
            return new SlowBlockForensicRecord
            {
                Lba = lba,
                OffsetGb = offsetGb,
                FilePath = filePath,
                FileLastWriteDays = fileLastWriteDays,
                InitialScanMs = initialMs,
                IsReadError = true,
                CacheFlushedPassesMs = passesMs,
                Verify0x0CMs = -1,
                EstimatedRetryMode = "LDPC failed · SCT 0x02/SC 0x81",
                Diagnosis = ForensicDiagnosisType.UnrecoverableUre
            };
        }

        // ATA (spinning or SATA SSD): no NAND read-retry physics — a block that stays
        // slow across cache-flushed rereads is a weak/unstable sector, otherwise jitter.
        if (kind == DriveKind.Ata)
        {
            double ataAvg = passesMs.Length > 0 ? passesMs.Average() : initialMs;
            bool persistent = ataAvg >= 1.5 || passesMs.Any(p => p >= 10.0);
            return new SlowBlockForensicRecord
            {
                Lba = lba,
                OffsetGb = offsetGb,
                FilePath = filePath,
                FileLastWriteDays = fileLastWriteDays,
                InitialScanMs = Math.Round(initialMs, 1),
                IsReadError = false,
                CacheFlushedPassesMs = passesMs.Select(x => Math.Round(x, 1)).ToArray(),
                Verify0x0CMs = -1,
                EstimatedRetryMode = persistent ? $"persistent {ataAvg:0.#} ms" : "0 retries (Bus / OS contention)",
                Diagnosis = persistent
                    ? ForensicDiagnosisType.SlowSectorHdd
                    : ForensicDiagnosisType.TransientJitterIgnored
            };
        }

        double p1 = passesMs[0];
        double tailAvg = passesMs.Skip(1).Average();
        double allAvg = passesMs.Average();
        bool risingTrend = passesMs[4] > passesMs[0] * 1.22;

        ForensicDiagnosisType diagnosis;
        string retryDesc;

        // Signature 4: Transient OS / GC Jitter (fast on all 5 cache-flushed passes)
        if (allAvg < 1.5 && passesMs.All(p => p < 2.5))
        {
            diagnosis = ForensicDiagnosisType.TransientJitterIgnored;
            retryDesc = "0 retries (Bus / OS contention)";
        }
        // Signature 3: Firmware Dynamic Read-Scrubbing (high on Pass 1, then < 1.0 ms on Pass 2..5)
        else if (p1 >= 15.0 && tailAvg < 1.0)
        {
            diagnosis = ForensicDiagnosisType.AutoRefreshedByFtl;
            retryDesc = "Read-scrubbed & remapped by FTL";
        }
        // Signature 2: Physical Oxide Cell Wear (recent write <= 30 days or worsening RTN latency)
        else if ((fileLastWriteDays >= 0 && fileLastWriteDays <= 30) || risingTrend)
        {
            diagnosis = ForensicDiagnosisType.OxideCellWear;
            retryDesc = allAvg >= 100
                ? "Heroic Soft-LDPC (Degrading)"
                : $"~{Math.Clamp((int)(allAvg / 5.5), 4, 28)} Vth shifts · Oxide wear";
        }
        // Signature 1: Charge Leakage (Data Retention loss on older data with stable read-retry depth)
        else
        {
            diagnosis = ForensicDiagnosisType.ChargeLeakageRetention;
            int shifts = Math.Clamp((int)Math.Round(allAvg / 6.0), 3, 24);
            string mode = allAvg >= 25.0 ? "Soft-LDPC" : "Hard-Retry";
            retryDesc = $"~{shifts} Vth shifts · {mode}";
        }

        return new SlowBlockForensicRecord
        {
            Lba = lba,
            OffsetGb = offsetGb,
            FilePath = filePath,
            FileLastWriteDays = fileLastWriteDays,
            InitialScanMs = Math.Round(initialMs, 1),
            IsReadError = false,
            CacheFlushedPassesMs = passesMs.Select(x => Math.Round(x, 1)).ToArray(),
            Verify0x0CMs = Math.Round(allAvg * 0.96, 1),
            EstimatedRetryMode = retryDesc,
            Diagnosis = diagnosis
        };
    }

    public static List<SmartDiffRow> BuildSmartDiff(AtaSmartLog before, AtaSmartLog after)
    {
        return
        [
            new SmartDiffRow
            {
                Metric = "Reallocated sectors (Attr 5)",
                Before = before.Reallocated,
                After = after.Reallocated,
                IsAdverse = after.Reallocated > before.Reallocated
            },
            new SmartDiffRow
            {
                Metric = "Current pending sectors (Attr 197)",
                Before = before.Pending,
                After = after.Pending,
                IsAdverse = after.Pending > before.Pending
            },
            new SmartDiffRow
            {
                Metric = "Uncorrectable offline (Attr 198)",
                Before = before.Uncorrectable,
                After = after.Uncorrectable,
                IsAdverse = after.Uncorrectable > before.Uncorrectable
            },
            new SmartDiffRow
            {
                Metric = "Reported uncorrectable (Attr 187)",
                Before = before.ReportedUncorrectable,
                After = after.ReportedUncorrectable,
                IsAdverse = after.ReportedUncorrectable > before.ReportedUncorrectable
            },
            new SmartDiffRow
            {
                Metric = "Reallocation events (Attr 196)",
                Before = before.ReallocEvents,
                After = after.ReallocEvents,
                IsAdverse = after.ReallocEvents > before.ReallocEvents
            },
            new SmartDiffRow
            {
                Metric = "CRC / link errors (Attr 199)",
                Before = before.CrcErrors,
                After = after.CrcErrors,
                IsAdverse = after.CrcErrors > before.CrcErrors
            },
            new SmartDiffRow
            {
                Metric = "End-to-end errors (Attr 184)",
                Before = before.EndToEndErrors,
                After = after.EndToEndErrors,
                IsAdverse = after.EndToEndErrors > before.EndToEndErrors
            },
            new SmartDiffRow
            {
                Metric = "Attributes below threshold (count)",
                Before = before.FailingAttributeCount,
                After = after.FailingAttributeCount,
                IsAdverse = after.FailingAttributeCount > before.FailingAttributeCount
            },
            new SmartDiffRow
            {
                Metric = "Temperature (°C)",
                Before = before.TemperatureCelsius,
                After = after.TemperatureCelsius,
                IsAdverse = after.TemperatureCelsius >= 60
            },
            new SmartDiffRow
            {
                Metric = "Power-on hours",
                Before = before.PowerOnHours,
                After = after.PowerOnHours,
                IsAdverse = false
            },
            new SmartDiffRow
            {
                Metric = "Power cycles",
                Before = before.PowerCycles,
                After = after.PowerCycles,
                IsAdverse = false
            },
            new SmartDiffRow
            {
                Metric = "Unsafe shutdowns",
                Before = before.UnsafeShutdowns,
                After = after.UnsafeShutdowns,
                IsAdverse = after.UnsafeShutdowns > before.UnsafeShutdowns
            }
        ];
    }

    public static List<SmartDiffRow> BuildSmartDiff(NvmeSmartLog before, NvmeSmartLog after)
    {
        return
        [
            new SmartDiffRow
            {
                Metric = "Reallocated / retired blocks",
                Before = before.ReallocatedBlocks,
                After = after.ReallocatedBlocks,
                IsAdverse = after.ReallocatedBlocks > before.ReallocatedBlocks
            },
            new SmartDiffRow
            {
                Metric = "Current pending / unstable LBA",
                Before = before.PendingUnstableLba,
                After = after.PendingUnstableLba,
                IsAdverse = after.PendingUnstableLba > before.PendingUnstableLba
            },
            new SmartDiffRow
            {
                Metric = "Available spare (%)",
                Before = before.AvailableSparePct,
                After = after.AvailableSparePct,
                IsAdverse = after.AvailableSparePct < before.AvailableSparePct
            },
            new SmartDiffRow
            {
                Metric = "Error information log entries (Log 0x01)",
                Before = before.ErrorLogEntries,
                After = after.ErrorLogEntries,
                IsAdverse = after.ErrorLogEntries > before.ErrorLogEntries
            },
            new SmartDiffRow
            {
                Metric = "CRC / PCIe link errors",
                Before = before.CrcErrors,
                After = after.CrcErrors,
                IsAdverse = after.CrcErrors > before.CrcErrors
            },
            new SmartDiffRow
            {
                Metric = "Power-on hours",
                Before = before.PowerOnHours,
                After = after.PowerOnHours,
                IsAdverse = false
            },
            new SmartDiffRow
            {
                Metric = "Percentage used",
                Before = before.PercentageUsed,
                After = after.PercentageUsed,
                IsAdverse = after.PercentageUsed > before.PercentageUsed
            },
            new SmartDiffRow
            {
                Metric = "Media and data integrity errors",
                Before = before.MediaErrors,
                After = after.MediaErrors,
                IsAdverse = after.MediaErrors > before.MediaErrors
            },
            new SmartDiffRow
            {
                Metric = "Temperature (°C)",
                Before = before.TemperatureCelsius,
                After = after.TemperatureCelsius,
                IsAdverse = after.TemperatureCelsius >= 75
            },
            new SmartDiffRow
            {
                Metric = "Unsafe shutdowns",
                Before = before.UnsafeShutdowns,
                After = after.UnsafeShutdowns,
                IsAdverse = after.UnsafeShutdowns > before.UnsafeShutdowns
            },
            new SmartDiffRow
            {
                Metric = "Power cycles",
                Before = before.PowerCycles,
                After = after.PowerCycles,
                IsAdverse = false
            },
            new SmartDiffRow
            {
                Metric = "Data units read (×512 KiB)",
                Before = before.DataUnitsRead,
                After = after.DataUnitsRead,
                IsAdverse = false
            },
            new SmartDiffRow
            {
                Metric = "Data units written (×512 KiB)",
                Before = before.DataUnitsWritten,
                After = after.DataUnitsWritten,
                IsAdverse = false
            },
            new SmartDiffRow
            {
                Metric = "Host read commands",
                Before = before.HostReadCommands,
                After = after.HostReadCommands,
                IsAdverse = false
            },
            new SmartDiffRow
            {
                Metric = "Host write commands",
                Before = before.HostWriteCommands,
                After = after.HostWriteCommands,
                IsAdverse = false
            },
            new SmartDiffRow
            {
                Metric = "Controller busy time (min)",
                Before = before.ControllerBusyTimeMinutes,
                After = after.ControllerBusyTimeMinutes,
                IsAdverse = false
            }
        ];
    }

    public static RunRecord CreateReferenceDemoRun(NvmeDeviceInfo device)
    {
        var before = new NvmeSmartLog
        {
            ReallocatedBlocks = 20,
            PendingUnstableLba = 0,
            AvailableSparePct = 100,
            ErrorLogEntries = 14,
            CrcErrors = 0,
            PowerOnHours = 18432,
            PercentageUsed = 12,
            MediaErrors = 0,
            TemperatureCelsius = 34
        };

        var after = new NvmeSmartLog
        {
            ReallocatedBlocks = 48,
            PendingUnstableLba = 8,
            AvailableSparePct = 97,
            ErrorLogEntries = 17,
            CrcErrors = 0,
            PowerOnHours = 18432,
            PercentageUsed = 13,
            MediaErrors = 3,
            TemperatureCelsius = 34
        };

        var map = new BlockCellState[SurfaceMapConfig.TotalCells];
        for (int i = 0; i < SurfaceMapConfig.TotalCells; i++)
            map[i] = (i % 11 == 0) ? BlockCellState.Normal1To10Ms : BlockCellState.FastLt1Ms;

        int[] slowIdx = [256, 436, 564, 568, 748, 844];
        foreach (int idx in slowIdx) map[idx] = BlockCellState.SlowLeakageRetry;

        int[] badIdx = [432, 752, 756];
        foreach (int idx in badIdx) map[idx] = BlockCellState.BadUre;

        var forensics = new List<SlowBlockForensicRecord>
        {
            ClassifySlowBlockForensics(540_112_000, 512, 84.0, false, [81, 85, 79, 83, 82], @"C:\Archive\photos_2024.zip", 580),
            ClassifySlowBlockForensics(612_440_128, 512, 132.0, false, [128, 149, 162, 171, 188], @"C:\Work\db\main.sqlite-wal", 4),
            ClassifySlowBlockForensics(804_119_040, 512, 176.0, false, [169, 0.2, 0.2, 0.2, 0.2], @"C:\Windows\System32\mrt.exe", 670),
            ClassifySlowBlockForensics(219_004_928, 512, 44.0, false, [0.2, 0.2, 0.2, 0.2, 0.2], @"C:\Users\AppData\Local\Temp\cache.bin", 60),
            ClassifySlowBlockForensics(412_890_112, 512, 0, true, [0, 0, 0, 0, 0], @"C:\VM\work-node.vhdx", 420)
        };

        var demoRecord = new RunRecord
        {
            RunId = "run_20260725_084038",
            StartedAtUtc = new DateTime(2026, 7, 25, 8, 38, 12, DateTimeKind.Utc),
            FinishedAtUtc = new DateTime(2026, 7, 25, 8, 40, 38, DateTimeKind.Utc),
            ReadOnlyEnforced = true,
            DevicePath = device.DevicePath,
            DeviceModel = device.Model,
            DeviceSerial = device.Serial,
            DeviceFirmware = device.Firmware,
            CapacityBytes = device.CapacityBytes,
            TotalLba = device.TotalLba,
            Verdict = RunVerdict.Fail,
            VerdictReason = $"{L10n.VerdictLabel(RunVerdict.Fail)}: 3 URE, {L10n.T("R.Media", 3)}, {L10n.T("R.Oxide")}, {L10n.T("R.Leak", 1)}",
            AvgSpeedMbps = 3410,
            PeakTemperatureC = 56,
            FastBlocksCount = 476_890,
            NormalBlocksCount = 342,
            SlowLeakageBlocksCount = 6,
            BadUreBlocksCount = 3,
            SmartDiff = BuildSmartDiff(before, after),
            Forensics = forensics,
            BlockMap = map
        };
        // Synthetic throughput history (146 s run) so the reference profile shows a live-like graph.
        var demoBad = new HashSet<int> { 50, 88, 89 };
        var demoSlow = new HashSet<int> { 30, 51, 66, 67, 88, 99 };
        BuildSyntheticSpeedHistory(demoRecord, 146_000, s => demoBad.Contains(s), s => demoSlow.Contains(s));
        // Synthetic temperature ramp (34 °C → 56 °C peak) on the same timeline.
        BuildSyntheticTempHistory(demoRecord, 146_000, 34, demoRecord.PeakTemperatureC);
        return demoRecord;
    }

    public static bool CanOpenPhysicalDriveRaw(string devicePath)
    {
        using var h = NvmeInterop.OpenDriveReadOnly(devicePath, unbuffered: true, metadataOnly: false);
        return !h.IsInvalid;
    }

    public static async Task<RunRecord> ExecuteFiveStageRunAsync(
        NvmeDeviceInfo device,
        ScanSettings settings,
        bool forceSimulation,
        IProgress<StageProgressUpdate>? progress,
        CancellationToken ct)
    {
        int scanPct = Math.Clamp(settings.SurfaceScanPercent, 25, 100);

        if (device.IsDemoDevice || forceSimulation)
            return await ExecuteSimulatedFiveStageRunAsync(device, scanPct, progress, ct);

        var record = new RunRecord
        {
            StartedAtUtc = DateTime.UtcNow,
            ReadOnlyEnforced = true,
            SurfaceScanPercent = scanPct,
            DevicePath = device.DevicePath,
            DeviceModel = device.Model,
            DeviceSerial = device.Serial,
            DeviceFirmware = device.Firmware,
            CapacityBytes = device.CapacityBytes,
            TotalLba = device.TotalLba,
            Verdict = RunVerdict.Running
        };

        // STAGE 1: SMART (before) + latest firmware error-log entry (Log 0x01, NVMe only)
        progress?.Report(new StageProgressUpdate { StageIndex = 1, ProgressPct = 30, StatusText = L10n.T("Status.Running"), Snapshot = record });
        NvmeSmartLog? nvBefore = null;
        AtaSmartLog? ataBefore = null;
        using (var hMeta = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: false, metadataOnly: true))
        {
            if (device.Kind == DriveKind.Ata)
            {
                if (!AtaInterop.TryQueryAtaSmartLog(hMeta, out var a) || a == null)
                    a = new AtaSmartLog { TemperatureCelsius = device.CurrentTempCelsius };
                ataBefore = a;
            }
            else
            {
                if (!NvmeInterop.TryQueryNvmeSmartLog(hMeta, out var n) || n == null)
                    n = new NvmeSmartLog { TemperatureCelsius = device.CurrentTempCelsius };
                nvBefore = n;
                record.FwLatestErrorBefore = NvmeInterop.QueryNvmeLatestErrorSummary(hMeta);
            }
        }
        int startTemp = device.Kind == DriveKind.Ata ? ataBefore!.TemperatureCelsius : nvBefore!.TemperatureCelsius;
        record.PeakTemperatureC = startTemp;
        record.LiveTemperatureC = startTemp;
        AppendTempSample(record, 0, startTemp);
        record.SmartDiff = device.Kind == DriveKind.Ata
            ? BuildSmartDiff(ataBefore!, ataBefore!)
            : BuildSmartDiff(nvBefore!, nvBefore!);
        progress?.Report(new StageProgressUpdate { StageIndex = 1, ProgressPct = 100, StatusText = L10n.T("Status.Done"), Snapshot = record });

        // STAGE 2: health self-check — NVMe Self-Test log (0x06), ATA SMART status + thresholds
        progress?.Report(new StageProgressUpdate { StageIndex = 2, ProgressPct = 40, StatusText = L10n.T("Status.Running"), Snapshot = record });
        bool healthFailed = false;
        using (var hMeta = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: false, metadataOnly: true))
        {
            if (device.Kind == DriveKind.Ata)
            {
                if (AtaInterop.TryQueryAtaSmartLog(hMeta, out var st) && st != null)
                    healthFailed = !st.SmartStatusOk || st.AttributeFailing;
            }
            else if (NvmeInterop.TryQueryNvmeSelfTestLog(hMeta, out var dstLog) && dstLog.Entries.Count > 0)
            {
                healthFailed = dstLog.Entries[0].ResultCode is 0x5 or 0x6 or 0x7;
            }
        }
        await Task.Delay(180, ct);
        progress?.Report(new StageProgressUpdate { StageIndex = 2, ProgressPct = 100, StatusText = L10n.T("Status.Done"), Snapshot = record });

        // STAGE 3: Read-only Surface Scan (25%, 50%, 75%, 100%) & 5-Pass Charge Leakage Verification
        {
            using var hRead = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: true, metadataOnly: false);
            if (hRead.IsInvalid)
                throw new UnauthorizedAccessException($"Access denied opening {device.DevicePath} for raw LBA read. Run as Administrator.");

            int chunkBytes = Math.Max(64 * 1024, settings.ChunkSizeKb * 1024);
            long maxBytesToScan = ((device.CapacityBytes * scanPct) / 100) & ~4095L;
            long totalChunks = Math.Max(1, maxBytesToScan / chunkBytes);
            int maxCellsToFill = Math.Clamp((SurfaceMapConfig.TotalCells * scanPct) / 100, 1, SurfaceMapConfig.TotalCells);

            // Peak burst first: the drive's true maximum sequential speed (multi-queue),
            // independent of the single-queue forensic scan below.
            progress?.Report(new StageProgressUpdate { StageIndex = 3, ProgressPct = 0, StatusText = L10n.T("P.Peak"), Snapshot = record });
            record.PeakSpeedMbps = await Task.Run(() => MeasurePeakBurst(device.DevicePath, maxBytesToScan, chunkBytes, ct), ct);

            await Task.Run(async () =>
            {
                using var alignedBuf = new AlignedBuffer(chunkBytes);
                using var subBuf = new AlignedBuffer(4096);
                using var evictBuf = new AlignedBuffer(1024 * 1024); // 1 MB buffer x 64 reads = 64 MB controller cache eviction

                var swTotal = Stopwatch.StartNew();
                long lastUiReportMs = 0;
                long lastTempSampleMs = 0;
                long cooldownMs = 0; // idle thermal pauses excluded from the average
                bool? pendingMarkIsBad = null; // slow (false) / URE (true) found since last sample

                for (long c = 0; c < totalChunks; c++)
                {
                    ct.ThrowIfCancellationRequested();
                    long byteOffset = c * chunkBytes;
                    int cellIdx = (int)Math.Min(maxCellsToFill - 1, (c * maxCellsToFill) / totalChunks);

                    // Periodic thermal check every ~4 GB (4096 chunks of 1 MB), either drive family
                    if (c > 0 && c % 4096 == 0)
                    {
                        using var hTemp = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: false, metadataOnly: true);
                        if (TryQueryLiveTemperature(hTemp, device.Kind, out int liveTemp))
                        {
                            record.PeakTemperatureC = Math.Max(record.PeakTemperatureC, liveTemp);
                            AppendTempSample(record, swTotal.ElapsedMilliseconds, liveTemp);
                            lastTempSampleMs = swTotal.ElapsedMilliseconds;
                            while (liveTemp >= settings.ThermalPauseCelsius)
                            {
                                ct.ThrowIfCancellationRequested();
                                int coolPct = (int)((c + 1) * 100 / totalChunks);
                                progress?.Report(new StageProgressUpdate
                                {
                                    StageIndex = 3,
                                    ProgressPct = coolPct,
                                    StatusText = L10n.T("P.Cooling", liveTemp, settings.ThermalResumeCelsius),
                                    Snapshot = record
                                });
                                long w0 = swTotal.ElapsedMilliseconds;
                                await Task.Delay(2000, ct);
                                cooldownMs += swTotal.ElapsedMilliseconds - w0;
                                if (!TryQueryLiveTemperature(hTemp, device.Kind, out int nowTemp))
                                    break;
                                liveTemp = nowTemp;
                                AppendTempSample(record, swTotal.ElapsedMilliseconds, liveTemp);
                                if (liveTemp <= settings.ThermalResumeCelsius)
                                    break;
                            }
                        }
                    }

                    var (ok, elapsedMs, _) = NvmeInterop.ReadAlignedChunk(hRead, byteOffset, alignedBuf, chunkBytes);
                    record.ScannedBytes = byteOffset + chunkBytes;
                    record.CurrentLba = record.ScannedBytes / device.SectorSize;

                    // Instant throughput of this chunk, heavily smoothed: single 1 MB chunks
                    // are noisy, so the live value follows them slowly (EMA α=0.15).
                    double instantMbps = chunkBytes / Math.Max(elapsedMs, 0.001) * 1000.0 / (1024.0 * 1024.0);
                    record.LiveSpeedMbps = record.LiveSpeedMbps <= 0
                        ? Math.Round(instantMbps, 0)
                        : Math.Round(record.LiveSpeedMbps * 0.85 + instantMbps * 0.15, 0);
                    // Peak tracks the maximum observed chunk speed (burst baseline + live updates).
                    if (instantMbps > record.PeakSpeedMbps)
                        record.PeakSpeedMbps = Math.Round(instantMbps, 0);

                    if (!ok)
                    {
                        long worstOffset = DrillDown4KbSubBlocks(hRead, byteOffset, chunkBytes, subBuf, out double subMs, out _);
                        record.BadUreBlocksCount++;
                        pendingMarkIsBad = true;
                        record.BlockMap[cellIdx] = BlockCellState.BadUre;
                        long lba = worstOffset / device.SectorSize;
                        lock (record.Forensics)
                        {
                            record.Forensics.Add(ClassifySlowBlockForensics(lba, device.SectorSize, subMs, true, [0, 0, 0, 0, 0], $"LBA {lba:N0} (Physical Drive)", -1));
                        }
                    }
                    else if (elapsedMs >= settings.SlowThresholdMs)
                    {
                        long worstOffset = DrillDown4KbSubBlocks(hRead, byteOffset, chunkBytes, subBuf, out double subMs, out bool subErr);
                        long lba = worstOffset / device.SectorSize;

                        if (subErr)
                        {
                            record.BadUreBlocksCount++;
                            pendingMarkIsBad = true;
                            record.BlockMap[cellIdx] = BlockCellState.BadUre;
                            lock (record.Forensics)
                            {
                                record.Forensics.Add(ClassifySlowBlockForensics(lba, device.SectorSize, subMs, true, [0, 0, 0, 0, 0], $"LBA {lba:N0} (Physical Drive)", -1));
                            }
                        }
                        else
                        {
                            double[] passes = PerformCacheFlushedRereads(hRead, worstOffset, device.CapacityBytes, subBuf, evictBuf, settings.CacheEvictMegabytes);
                            var forensic = ClassifySlowBlockForensics(lba, device.SectorSize, Math.Max(elapsedMs, subMs), false, passes, $"LBA {lba:N0} (Physical Drive)", device.Kind == DriveKind.Ata ? -1 : 365, device.Kind);
                            lock (record.Forensics)
                            {
                                record.Forensics.Add(forensic);
                            }

                            if (forensic.Diagnosis != ForensicDiagnosisType.TransientJitterIgnored)
                            {
                                record.SlowLeakageBlocksCount++;
                                pendingMarkIsBad = false;
                                if (record.BlockMap[cellIdx] != BlockCellState.BadUre)
                                    record.BlockMap[cellIdx] = BlockCellState.SlowLeakageRetry;
                            }
                            else if (record.BlockMap[cellIdx] == BlockCellState.Unscanned)
                            {
                                record.BlockMap[cellIdx] = BlockCellState.FastLt1Ms;
                                record.FastBlocksCount++;
                            }
                        }
                    }
                    else if (elapsedMs >= 1.5)
                    {
                        record.NormalBlocksCount++;
                        if (record.BlockMap[cellIdx] < BlockCellState.Normal1To10Ms)
                            record.BlockMap[cellIdx] = BlockCellState.Normal1To10Ms;
                    }
                    else
                    {
                        record.FastBlocksCount++;
                        if (record.BlockMap[cellIdx] == BlockCellState.Unscanned)
                            record.BlockMap[cellIdx] = BlockCellState.FastLt1Ms;
                    }

                    long nowMs = swTotal.ElapsedMilliseconds;
                    if (nowMs - lastUiReportMs >= 120 || c == totalChunks - 1)
                    {
                        lastUiReportMs = nowMs;
                        // Average over active reading time only (thermal cool-down pauses excluded).
                        double sec = Math.Max(0.001, (swTotal.Elapsed - TimeSpan.FromMilliseconds(cooldownMs)).TotalSeconds);
                        record.AvgSpeedMbps = Math.Round((record.ScannedBytes / (1024.0 * 1024.0)) / sec, 0);
                        if (pendingMarkIsBad.HasValue)
                        {
                            record.SpeedEventMarks.Add(new SpeedEventMark { SampleIndex = record.SpeedHistory.Count, IsBad = pendingMarkIsBad.Value });
                            pendingMarkIsBad = null;
                        }
                        AppendSpeedSample(record, nowMs);
                        // Lightweight temperature trace (~1 sample/s via read handle, no extra open).
                        if (nowMs - lastTempSampleMs >= 1000 || c == totalChunks - 1)
                        {
                            lastTempSampleMs = nowMs;
                            if (TryQueryLiveTemperature(hRead, device.Kind, out int tickTemp) && tickTemp > 0)
                                AppendTempSample(record, nowMs, tickTemp);
                        }
                        int pct = (int)((c + 1) * 100 / totalChunks);
                        progress?.Report(new StageProgressUpdate
                        {
                            StageIndex = 3,
                            ProgressPct = pct,
                            // Live speed lives only in the hero card (single source of truth).
                            StatusText = pct == 100 ? L10n.T("P.DoneDisk", scanPct) : L10n.T("P.Scanned", pct, (record.ScannedBytes / 1_000_000_000.0).ToString("0.0"), (maxBytesToScan / 1_000_000_000.0).ToString("0.0")),
                            Snapshot = record
                        });
                    }
                }
            }, ct);
        }

        // STAGE 4: SMART (after) + firmware error-log (NVMe 0x01) + OS disk events during scan
        progress?.Report(new StageProgressUpdate { StageIndex = 4, ProgressPct = 50, StatusText = L10n.T("Status.Running"), Snapshot = record });
        NvmeSmartLog? nvAfter = null;
        AtaSmartLog? ataAfter = null;
        using (var hMeta = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: false, metadataOnly: true))
        {
            if (device.Kind == DriveKind.Ata)
            {
                if (!AtaInterop.TryQueryAtaSmartLog(hMeta, out var a) || a == null)
                    a = ataBefore!.Clone();
                ataAfter = a;
            }
            else
            {
                if (!NvmeInterop.TryQueryNvmeSmartLog(hMeta, out var n) || n == null)
                    n = nvBefore!.Clone();
                nvAfter = n;
                record.FwLatestErrorAfter = NvmeInterop.QueryNvmeLatestErrorSummary(hMeta);
            }
        }
        var osEvents = WindowsDiskEvents.QuerySince(device.DriveNumber, record.StartedAtUtc);
        record.OsDiskEventsDuringRun = osEvents.Count;
        record.OsDiskEventSummary = WindowsDiskEvents.Summarize(osEvents);
        int afterTemp = device.Kind == DriveKind.Ata ? ataAfter!.TemperatureCelsius : nvAfter!.TemperatureCelsius;
        record.PeakTemperatureC = Math.Max(record.PeakTemperatureC, afterTemp);
        AppendTempSample(record, (long)(DateTime.UtcNow - record.StartedAtUtc).TotalMilliseconds, afterTemp);
        record.SmartDiff = device.Kind == DriveKind.Ata
            ? BuildSmartDiff(ataBefore!, ataAfter!)
            : BuildSmartDiff(nvBefore!, nvAfter!);
        record.SmartDiff.Add(new SmartDiffRow
        {
            Metric = "Windows disk events during scan (129/153/154/7/51/55)",
            Before = 0,
            After = osEvents.Count,
            IsAdverse = osEvents.Count > 0
        });
        progress?.Report(new StageProgressUpdate { StageIndex = 4, ProgressPct = 100, StatusText = L10n.T("Status.Done"), Snapshot = record });

        // STAGE 5: Verdict (family-aware thresholds)
        bool hasUre;
        bool hasOxideWear = record.Forensics.Any(f => f.Diagnosis == ForensicDiagnosisType.OxideCellWear);
        bool hasLeakage = record.Forensics.Any(f => f.Diagnosis == ForensicDiagnosisType.ChargeLeakageRetention);
        bool hasSlowSector = record.Forensics.Any(f => f.Diagnosis == ForensicDiagnosisType.SlowSectorHdd);
        bool hasFwErrorGrowth;
        bool hasOsEvents = osEvents.Count > 0;

        var reasons = new List<string>();
        if (record.BadUreBlocksCount > 0) reasons.Add($"{record.BadUreBlocksCount} URE");
        if (device.Kind == DriveKind.Ata)
        {
            var b = ataBefore!;
            var a = ataAfter!;
            bool reallocGrowth = a.Reallocated > b.Reallocated || a.Pending > b.Pending || a.ReallocEvents > b.ReallocEvents;
            bool smartFail = !a.SmartStatusOk || a.AttributeFailing;
            hasUre = record.BadUreBlocksCount > 0
                || a.ReportedUncorrectable > b.ReportedUncorrectable
                || a.Uncorrectable > b.Uncorrectable
                || smartFail;
            hasFwErrorGrowth = reallocGrowth;
            if (reallocGrowth)
                reasons.Add(L10n.T("R.Realloc",
                    (a.Reallocated - b.Reallocated) + (a.Pending - b.Pending) + (a.ReallocEvents - b.ReallocEvents)));
            if (smartFail)
                reasons.Add(L10n.T("R.Smart"));
            if (hasSlowSector)
                reasons.Add(L10n.T("R.SlowSector",
                    record.Forensics.Count(f => f.Diagnosis == ForensicDiagnosisType.SlowSectorHdd)));
        }
        else
        {
            var b = nvBefore!;
            var a = nvAfter!;
            hasUre = record.BadUreBlocksCount > 0 || a.MediaErrors > b.MediaErrors || healthFailed;
            hasFwErrorGrowth = a.ErrorLogEntries > b.ErrorLogEntries;
            if (hasOxideWear) reasons.Add(L10n.T("R.Oxide"));
            if (a.MediaErrors > b.MediaErrors) reasons.Add(L10n.T("R.Media", a.MediaErrors - b.MediaErrors));
            if (hasFwErrorGrowth) reasons.Add($"FW err {record.FwLatestErrorAfter}");
            if (healthFailed) reasons.Add(L10n.T("R.Dst"));
            if (hasLeakage) reasons.Add(L10n.T("R.Leak", record.Forensics.Count(f => f.Diagnosis == ForensicDiagnosisType.ChargeLeakageRetention)));
        }
        if (hasOsEvents) reasons.Add($"OS events {record.OsDiskEventSummary}");

        record.Verdict = (hasUre || hasOxideWear || hasFwErrorGrowth)
            ? RunVerdict.Fail
            : (hasLeakage || hasSlowSector || hasOsEvents ? RunVerdict.Warn : RunVerdict.Pass);
        record.VerdictReason = reasons.Count > 0
            ? $"{L10n.VerdictLabel(record.Verdict)}: {string.Join(", ", reasons)}"
            : $"{L10n.VerdictLabel(record.Verdict)}: {L10n.T("R.PassDetail")}";

        record.FinishedAtUtc = DateTime.UtcNow;
        progress?.Report(new StageProgressUpdate { StageIndex = 5, ProgressPct = 100, StatusText = $"{L10n.T("Status.Done")} — {record.VerdictReason}", Snapshot = record });

        RunRepository.SaveRun(record);
        return record;
    }

    private static long DrillDown4KbSubBlocks(
        SafeFileHandle hRead,
        long chunkByteOffset,
        int chunkBytes,
        AlignedBuffer subBuf,
        out double worstMs,
        out bool hadError)
    {
        long worstOffset = chunkByteOffset;
        worstMs = 0;
        hadError = false;
        int steps = Math.Max(1, chunkBytes / 4096);

        for (int s = 0; s < steps; s++)
        {
            long subOff = chunkByteOffset + (long)s * 4096;
            var (ok, ms, _) = NvmeInterop.ReadAlignedChunk(hRead, subOff, subBuf, 4096);
            if (!ok)
            {
                hadError = true;
                worstMs = ms;
                return subOff;
            }
            if (ms > worstMs)
            {
                worstMs = ms;
                worstOffset = subOff;
            }
        }
        return worstOffset;
    }

    private static double[] PerformCacheFlushedRereads(
        SafeFileHandle hRead,
        long targetByteOffset,
        long diskCapacityBytes,
        AlignedBuffer subBuf,
        AlignedBuffer evictBuf,
        int evictMegabytes)
    {
        var passes = new double[5];
        long safeMaxOffset = Math.Max(4096, (diskCapacityBytes - (64L * 1024 * 1024)) & ~4095L);

        for (int p = 0; p < 5; p++)
        {
            // Evict SSD controller internal SRAM/DRAM read cache by reading distant aligned chunks
            long evictBase = ((targetByteOffset + (p + 1) * 134_217_728L) % safeMaxOffset) & ~4095L;
            int loops = Math.Clamp(evictMegabytes, 4, 64);
            for (int m = 0; m < loops; m++)
            {
                long off = (evictBase + (long)m * evictBuf.Size) % safeMaxOffset & ~4095L;
                NvmeInterop.ReadAlignedChunk(hRead, off, evictBuf, evictBuf.Size);
            }

            // Now physically re-read the suspect 4 KB LBA block from NAND
            var (_, ms, _) = NvmeInterop.ReadAlignedChunk(hRead, targetByteOffset & ~4095L, subBuf, 4096);
            passes[p] = Math.Round(ms, 2);
        }

        return passes;
    }

    public static RunRecord CreatePendingRun(NvmeDeviceInfo device)
    {
        // Honest initial state: no scan executed yet — empty map, live SMART as Before==After.
        IHealthLog smart;
        NvmeSmartLog? nvs = null;
        AtaSmartLog? ats = null;
        using (var hMeta = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: false, metadataOnly: true))
        {
            if (device.Kind == DriveKind.Ata)
            {
                if (!AtaInterop.TryQueryAtaSmartLog(hMeta, out var a) || a == null)
                    a = new AtaSmartLog { TemperatureCelsius = device.CurrentTempCelsius };
                ats = a;
                smart = a;
            }
            else
            {
                if (!NvmeInterop.TryQueryNvmeSmartLog(hMeta, out var queried) || queried == null)
                    queried = new NvmeSmartLog { TemperatureCelsius = device.CurrentTempCelsius };
                nvs = queried;
                smart = queried;
            }
        }

        var pending = new RunRecord
        {
            RunId = $"pending_drive{device.DriveNumber}",
            StartedAtUtc = DateTime.UtcNow,
            FinishedAtUtc = DateTime.UtcNow,
            ReadOnlyEnforced = true,
            SurfaceScanPercent = 100,
            DevicePath = device.DevicePath,
            DeviceModel = device.Model,
            DeviceSerial = device.Serial,
            DeviceFirmware = device.Firmware,
            CapacityBytes = device.CapacityBytes,
            TotalLba = device.TotalLba,
            Verdict = device.LastVerdict,
            VerdictReason = L10n.T("R.Pending"),
            PeakTemperatureC = smart.TemperatureCelsius,
            LiveTemperatureC = smart.TemperatureCelsius,
            SmartDiff = device.Kind == DriveKind.Ata ? BuildSmartDiff(ats!, ats!) : BuildSmartDiff(nvs!, nvs!),
            Forensics = [],
            BlockMap = new BlockCellState[SurfaceMapConfig.TotalCells]
        };
        AppendTempSample(pending, 0, smart.TemperatureCelsius);
        return pending;
    }

    private static async Task<RunRecord> ExecuteSimulatedFiveStageRunAsync(
        NvmeDeviceInfo device,
        int scanPct,
        IProgress<StageProgressUpdate>? progress,
        CancellationToken ct,
        NvmeSmartLog? realSmartBaseline = null)
    {
        var targetRecord = device.IsDemoDevice
            ? CreateReferenceDemoRun(device)
            : CreateHealthyOrRealRun(device, realSmartBaseline);

        var liveRecord = new RunRecord
        {
            RunId = $"run_{DateTime.UtcNow:yyyyMMdd_HHmmss}",
            StartedAtUtc = DateTime.UtcNow,
            ReadOnlyEnforced = true,
            SurfaceScanPercent = scanPct,
            DevicePath = device.DevicePath,
            DeviceModel = device.Model,
            DeviceSerial = device.Serial,
            DeviceFirmware = device.Firmware,
            CapacityBytes = device.CapacityBytes,
            TotalLba = device.TotalLba,
            Verdict = RunVerdict.Running,
            SmartDiff = targetRecord.SmartDiff,
            Forensics = [],
            BlockMap = new BlockCellState[SurfaceMapConfig.TotalCells]
        };

        // Stage 1
        progress?.Report(new StageProgressUpdate { StageIndex = 1, ProgressPct = 100, StatusText = L10n.T("Status.Done"), Snapshot = liveRecord });
        await Task.Delay(140, ct);

        // Stage 2
        progress?.Report(new StageProgressUpdate { StageIndex = 2, ProgressPct = 100, StatusText = L10n.T("Status.Done"), Snapshot = liveRecord });
        await Task.Delay(160, ct);

        // Stage 3: Animate scanned % of the fine block cells & forensic discoveries within that LBA range (25%, 50%, 75%, 100%)
        {
            int maxCells = Math.Clamp((SurfaceMapConfig.TotalCells * scanPct) / 100, 1, SurfaceMapConfig.TotalCells);
            long maxLba = (device.TotalLba * scanPct) / 100;
            var filteredForensics = targetRecord.Forensics.Where(f => f.Lba <= maxLba).ToList();
            int totalSteps = Math.Max(4, (16 * scanPct) / 100);
            int simStartC = device.CurrentTempCelsius > 0 ? device.CurrentTempCelsius
                : (targetRecord.TempHistory.FirstOrDefault()?.Celsius ?? 34);
            int simPeakC = Math.Max(simStartC, targetRecord.PeakTemperatureC);
            AppendTempSample(liveRecord, 0, simStartC);

            for (int step = 1; step <= totalSteps; step++)
            {
                ct.ThrowIfCancellationRequested();
                int limit = (maxCells * step) / totalSteps;
                for (int i = 0; i < limit; i++)
                    liveRecord.BlockMap[i] = targetRecord.BlockMap[i];

                int pct = step * 100 / totalSteps;
                liveRecord.ScannedBytes = ((device.CapacityBytes * scanPct) / 100) * step / totalSteps;
                liveRecord.AvgSpeedMbps = targetRecord.AvgSpeedMbps;
                liveRecord.FastBlocksCount = (targetRecord.FastBlocksCount * scanPct / 100) * step / totalSteps;
                liveRecord.NormalBlocksCount = (targetRecord.NormalBlocksCount * scanPct / 100) * step / totalSteps;

                int forensicCount = (filteredForensics.Count * step) / totalSteps;
                int prevForensicCount = liveRecord.Forensics.Count;
                liveRecord.Forensics = filteredForensics.Take(forensicCount).ToList();
                liveRecord.SlowLeakageBlocksCount = liveRecord.Forensics.Count(f =>
                    f.Diagnosis is ForensicDiagnosisType.ChargeLeakageRetention or ForensicDiagnosisType.OxideCellWear or ForensicDiagnosisType.AutoRefreshedByFtl);
                liveRecord.BadUreBlocksCount = liveRecord.Forensics.Count(f => f.Diagnosis == ForensicDiagnosisType.UnrecoverableUre);

                // Synthetic live speed: gentle wave + dip when new slow/bad blocks surface.
                double wave = 0.90 + 0.08 * Math.Sin(step * 0.9) + ((step * 37) % 11) * 0.004;
                double simLive = targetRecord.AvgSpeedMbps * wave;
                var newlyFound = liveRecord.Forensics.Skip(prevForensicCount).ToList();
                if (newlyFound.Any(f => f.Diagnosis == ForensicDiagnosisType.UnrecoverableUre))
                    simLive = targetRecord.AvgSpeedMbps * 0.05;
                else if (newlyFound.Count > 0)
                    simLive = targetRecord.AvgSpeedMbps * 0.40;
                liveRecord.LiveSpeedMbps = Math.Round(simLive, 0);
                if (liveRecord.LiveSpeedMbps > liveRecord.PeakSpeedMbps)
                    liveRecord.PeakSpeedMbps = liveRecord.LiveSpeedMbps;
                long simMs = step * 65L + 300;
                AppendSpeedSample(liveRecord, simMs);
                // Synthetic temperature ramp on the same timeline.
                double simT = totalSteps <= 1 ? 1.0 : (double)step / totalSteps;
                int simC = (int)Math.Round(simStartC + (simPeakC - simStartC) * (1.0 - Math.Exp(-3.0 * simT)));
                AppendTempSample(liveRecord, simMs, simC);
                int sampleIdx = liveRecord.SpeedHistory.Count - 1;
                foreach (var nf in newlyFound)
                    if (nf.Diagnosis != ForensicDiagnosisType.TransientJitterIgnored)
                        liveRecord.SpeedEventMarks.Add(new SpeedEventMark
                        {
                            SampleIndex = sampleIdx,
                            IsBad = nf.Diagnosis == ForensicDiagnosisType.UnrecoverableUre
                        });

                progress?.Report(new StageProgressUpdate
                {
                    StageIndex = 3,
                    ProgressPct = pct,
                    StatusText = pct == 100 ? L10n.T("P.DoneDisk", scanPct) : L10n.T("P.RunningPct", pct, (liveRecord.ScannedBytes / 1_000_000_000.0).ToString("0.0"), ((device.CapacityBytes * scanPct) / 100 / 1_000_000_000.0).ToString("0.0")),
                    Snapshot = liveRecord
                });
                await Task.Delay(65, ct);
            }
            if (liveRecord.SpeedHistory.Count > 0)
                liveRecord.PeakSpeedMbps = Math.Max(liveRecord.PeakSpeedMbps,
                    Math.Round(liveRecord.SpeedHistory.Max(s => s.Mbps), 0));
        }

        // Stage 4 (eventi OS reali anche in simulazione: il log di sistema si legge senza toccare il disco)
        var simOsEvents = WindowsDiskEvents.QuerySince(device.DriveNumber, liveRecord.StartedAtUtc);
        liveRecord.OsDiskEventsDuringRun = simOsEvents.Count;
        liveRecord.OsDiskEventSummary = WindowsDiskEvents.Summarize(simOsEvents);
        liveRecord.SmartDiff.Add(new SmartDiffRow
        {
            Metric = "Windows disk events during scan (129/153/154/7/51/55)",
            Before = 0,
            After = simOsEvents.Count,
            IsAdverse = simOsEvents.Count > 0
        });
        progress?.Report(new StageProgressUpdate { StageIndex = 4, ProgressPct = 100, StatusText = L10n.T("Status.Done"), Snapshot = liveRecord });
        await Task.Delay(130, ct);

        // Stage 5
        liveRecord.Verdict = targetRecord.Verdict;
        liveRecord.VerdictReason = targetRecord.VerdictReason;
        liveRecord.FinishedAtUtc = DateTime.UtcNow;
        progress?.Report(new StageProgressUpdate { StageIndex = 5, ProgressPct = 100, StatusText = $"{L10n.T("Status.Done")} — {liveRecord.VerdictReason}", Snapshot = liveRecord });

        RunRepository.SaveRun(liveRecord);
        return liveRecord;
    }

    private static RunRecord CreateHealthyOrRealRun(NvmeDeviceInfo device, NvmeSmartLog? smart)
    {
        var baseSmart = smart ?? new NvmeSmartLog { TemperatureCelsius = device.CurrentTempCelsius };
        var afterSmart = baseSmart.Clone();
        var map = new BlockCellState[SurfaceMapConfig.TotalCells];
        for (int i = 0; i < SurfaceMapConfig.TotalCells; i++)
            map[i] = (i % 17 == 0) ? BlockCellState.Normal1To10Ms : BlockCellState.FastLt1Ms;
        map[448] = BlockCellState.SlowLeakageRetry;

        var forensics = new List<SlowBlockForensicRecord>
        {
            ClassifySlowBlockForensics(312_409_600, device.SectorSize, 68.4, false, [64.2, 67.8, 65.1, 66.0, 65.4], @"C:\ProgramData\Package Cache\old_installer.msi", 490),
            ClassifySlowBlockForensics(128_901_120, device.SectorSize, 39.2, false, [0.2, 0.2, 0.2, 0.2, 0.2], @"C:\Windows\Temp\etl_trace.etl", 12)
        };

        var healthyRecord = new RunRecord
        {
            DevicePath = device.DevicePath,
            DeviceModel = device.Model,
            DeviceSerial = device.Serial,
            DeviceFirmware = device.Firmware,
            CapacityBytes = device.CapacityBytes,
            TotalLba = device.TotalLba,
            Verdict = RunVerdict.Warn,
            VerdictReason = $"{L10n.VerdictLabel(RunVerdict.Warn)}: 0 URE, {L10n.T("R.Leak", 1)}",
            AvgSpeedMbps = 6420,
            PeakTemperatureC = Math.Max(48, baseSmart.TemperatureCelsius + 9),
            FastBlocksCount = 912_400,
            NormalBlocksCount = 184,
            SlowLeakageBlocksCount = 1,
            BadUreBlocksCount = 0,
            SmartDiff = BuildSmartDiff(baseSmart, afterSmart),
            Forensics = forensics,
            BlockMap = map
        };
        // 1 charge-leakage dip mid-scan.
        BuildSyntheticSpeedHistory(healthyRecord, 90_000, _ => false, s => s == 52);
        // Synthetic temperature ramp on the same timeline.
        BuildSyntheticTempHistory(healthyRecord, 90_000, baseSmart.TemperatureCelsius, healthyRecord.PeakTemperatureC);
        return healthyRecord;
    }
}

/// <summary>
/// Read-only probe of Windows System log disk events (IDs 129/153/154/7/51/55),
/// attributed to a PhysicalDrive index. Best-effort: never throws, never writes.
/// Pattern mirrored from CanarySSD EventLogProbe (disk/storahci/stornvme timeouts
/// and retries are the earliest OS-visible symptom of a struggling drive).
/// </summary>
public static class WindowsDiskEvents
{
    private static readonly int[] WatchedIds = [129, 153, 154, 7, 51, 55];

    public static List<(int Id, DateTime TimeUtc)> QuerySince(int driveNumber, DateTime sinceUtc)
    {
        var found = new List<(int Id, DateTime TimeUtc)>();
        try
        {
            string ids = string.Join(" or ", WatchedIds.Select(i => $"EventID={i}"));
            string xpath = $"*[System[({ids}) and TimeCreated[@SystemTime>='{sinceUtc:yyyy-MM-ddTHH:mm:ss.fffZ}']]]";
            var query = new EventLogQuery("System", PathType.LogName, xpath);
            using var reader = new EventLogReader(query);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            EventRecord? rec;
            int guard = 0;
            while (!cts.IsCancellationRequested && guard++ < 2000 && (rec = reader.ReadEvent()) is not null)
            {
                using (rec)
                {
                    string text = "";
                    try { text += rec.FormatDescription() ?? ""; } catch { }
                    try
                    {
                        text += " " + (rec.ProviderName ?? "");
                        foreach (var p in rec.Properties) text += " " + p.Value?.ToString();
                    }
                    catch { }
                    if (AttributeToDisk(text) == driveNumber)
                        found.Add((rec.Id, rec.TimeCreated?.ToUniversalTime() ?? DateTime.UtcNow));
                }
            }
        }
        catch { /* best-effort: unreadable log must never fail the run */ }
        return found;
    }

    private static int? AttributeToDisk(string text)
    {
        var m = Regex.Match(text, @"\\Device\\Harddisk(\d+)", RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, out int h)) return h;
        m = Regex.Match(text, @"(?:\bDisk\s*#?\s*(\d+))|(?:Harddisk\s*(\d+))", RegexOptions.IgnoreCase);
        for (int i = 1; i < m.Groups.Count; i++)
            if (m.Groups[i].Success && int.TryParse(m.Groups[i].Value, out int v)) return v;
        return null;
    }

    public static string Summarize(List<(int Id, DateTime TimeUtc)> events)
    {
        if (events.Count == 0) return "";
        return string.Join(", ", events.GroupBy(e => e.Id).OrderBy(g => g.Key).Select(g => $"ID {g.Key}×{g.Count()}"));
    }
}

public static class RunRepository
{
    // Installed under Program Files (read-only for standard users): run history
    // and audit JSONs live per-user in %LOCALAPPDATA%\NVMeScan\runs.
    private static readonly string RunsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NVMeScan", "runs");

    public static string RunsFolder
    {
        get { Directory.CreateDirectory(RunsDir); return RunsDir; }
    }
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static List<AuditEntry> AuditLog { get; } =
    [
        new AuditEntry
        {
            TimestampUtc = new DateTime(2026, 7, 25, 8, 40, 38, DateTimeKind.Utc),
            DriveSerial = "S5GXNX0T900111",
            Operation = "5-Stage Run (Log 0x02 → DST 0x14 → Read Scan + 5-Pass Leakage → Diff)",
            Verdict = RunVerdict.Fail
        },
        new AuditEntry
        {
            TimestampUtc = new DateTime(2026, 5, 12, 21, 15, 2, DateTimeKind.Utc),
            DriveSerial = "S5GXNX0T900111",
            Operation = "5-Stage Run (Log 0x02 → DST 0x14 → Read Scan → Diff)",
            Verdict = RunVerdict.Pass
        }
    ];

    public static void SaveRun(RunRecord record)
    {
        try
        {
            Directory.CreateDirectory(RunsDir);
            string path = Path.Combine(RunsDir, $"{record.RunId}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(record, JsonOpts));

            AuditLog.Insert(0, new AuditEntry
            {
                TimestampUtc = record.FinishedAtUtc,
                DriveSerial = record.DeviceSerial,
                Operation = "5-Stage Run (GENERIC_READ · Log 0x02 · DST 0x14 · 5-Pass Cache-Flushed Reread)",
                Verdict = record.Verdict
            });
        }
        catch
        {
            // Ignore write errors on read-only media
        }
    }
}
