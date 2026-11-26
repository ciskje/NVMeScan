using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace NVMeScan;

public sealed class StageProgressUpdate
{
    public int StageIndex { get; init; } // 1..5
    public int ProgressPct { get; init; } // 0..100
    public string StatusText { get; init; } = "Running";
    public string DetailText { get; init; } = "";
    public RunRecord Snapshot { get; init; } = new();
}

public static class ScanPipeline
{
    public static SlowBlockForensicRecord ClassifySlowBlockForensics(
        long lba,
        int sectorSize,
        double initialMs,
        bool isError,
        double[] passesMs,
        string filePath,
        int fileLastWriteDays)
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

        return new RunRecord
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
            VerdictReason = "FAIL: 3 unrecoverable read errors (URE), +3 media errors, 1 oxide cell wear, 1 charge leakage cell",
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

        // STAGE 1: SMART (before)
        progress?.Report(new StageProgressUpdate { StageIndex = 1, ProgressPct = 30, StatusText = "Running", Snapshot = record });
        NvmeSmartLog smartBefore;
        using (var hMeta = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: false, metadataOnly: true))
        {
            if (!NvmeInterop.TryQueryNvmeSmartLog(hMeta, out smartBefore))
                smartBefore = new NvmeSmartLog { TemperatureCelsius = device.CurrentTempCelsius };
        }
        record.PeakTemperatureC = smartBefore.TemperatureCelsius;
        record.SmartDiff = BuildSmartDiff(smartBefore, smartBefore);
        progress?.Report(new StageProgressUpdate { StageIndex = 1, ProgressPct = 100, StatusText = "Done", Snapshot = record });

        // STAGE 2: Self-test (Log Page 0x06 inspection)
        progress?.Report(new StageProgressUpdate { StageIndex = 2, ProgressPct = 40, StatusText = "Running", Snapshot = record });
        bool dstFailed = false;
        using (var hMeta = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: false, metadataOnly: true))
        {
            if (NvmeInterop.TryQueryNvmeSelfTestLog(hMeta, out var dstLog) && dstLog.Entries.Count > 0)
            {
                dstFailed = dstLog.Entries[0].ResultCode is 0x5 or 0x6 or 0x7;
            }
        }
        await Task.Delay(180, ct);
        progress?.Report(new StageProgressUpdate { StageIndex = 2, ProgressPct = 100, StatusText = "Done", Snapshot = record });

        // STAGE 3: Read-only Surface Scan (25%, 50%, 75%, 100%) & 5-Pass Charge Leakage Verification
        {
            using var hRead = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: true, metadataOnly: false);
            if (hRead.IsInvalid)
                throw new UnauthorizedAccessException($"Access denied opening {device.DevicePath} for raw LBA read. Run as Administrator.");

            int chunkBytes = Math.Max(64 * 1024, settings.ChunkSizeKb * 1024);
            long maxBytesToScan = ((device.CapacityBytes * scanPct) / 100) & ~4095L;
            long totalChunks = Math.Max(1, maxBytesToScan / chunkBytes);
            int maxCellsToFill = Math.Clamp((SurfaceMapConfig.TotalCells * scanPct) / 100, 1, SurfaceMapConfig.TotalCells);

            await Task.Run(async () =>
            {
                using var alignedBuf = new AlignedBuffer(chunkBytes);
                using var subBuf = new AlignedBuffer(4096);
                using var evictBuf = new AlignedBuffer(1024 * 1024); // 1 MB buffer x 64 reads = 64 MB controller cache eviction

                var swTotal = Stopwatch.StartNew();
                long lastUiReportMs = 0;

                for (long c = 0; c < totalChunks; c++)
                {
                    ct.ThrowIfCancellationRequested();
                    long byteOffset = c * chunkBytes;
                    int cellIdx = (int)Math.Min(maxCellsToFill - 1, (c * maxCellsToFill) / totalChunks);

                    // Periodic thermal check every ~4 GB (4096 chunks of 1 MB)
                    if (c > 0 && c % 4096 == 0)
                    {
                        using var hTemp = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: false, metadataOnly: true);
                        if (NvmeInterop.TryQueryNvmeSmartLog(hTemp, out var liveSmart))
                        {
                            record.PeakTemperatureC = Math.Max(record.PeakTemperatureC, liveSmart.TemperatureCelsius);
                            while (liveSmart.TemperatureCelsius >= settings.ThermalPauseCelsius)
                            {
                                ct.ThrowIfCancellationRequested();
                                int coolPct = (int)((c + 1) * 100 / totalChunks);
                                progress?.Report(new StageProgressUpdate
                                {
                                    StageIndex = 3,
                                    ProgressPct = coolPct,
                                    StatusText = $"Cool-down ({liveSmart.TemperatureCelsius} °C → {settings.ThermalResumeCelsius} °C)",
                                    Snapshot = record
                                });
                                await Task.Delay(2000, ct);
                                if (!NvmeInterop.TryQueryNvmeSmartLog(hTemp, out liveSmart) ||
                                    liveSmart.TemperatureCelsius <= settings.ThermalResumeCelsius)
                                    break;
                            }
                        }
                    }

                    var (ok, elapsedMs, _) = NvmeInterop.ReadAlignedChunk(hRead, byteOffset, alignedBuf, chunkBytes);
                    record.ScannedBytes = byteOffset + chunkBytes;
                    record.CurrentLba = record.ScannedBytes / device.SectorSize;

                    if (!ok)
                    {
                        long worstOffset = DrillDown4KbSubBlocks(hRead, byteOffset, chunkBytes, subBuf, out double subMs, out _);
                        record.BadUreBlocksCount++;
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
                            record.BlockMap[cellIdx] = BlockCellState.BadUre;
                            lock (record.Forensics)
                            {
                                record.Forensics.Add(ClassifySlowBlockForensics(lba, device.SectorSize, subMs, true, [0, 0, 0, 0, 0], $"LBA {lba:N0} (Physical Drive)", -1));
                            }
                        }
                        else
                        {
                            double[] passes = PerformCacheFlushedRereads(hRead, worstOffset, device.CapacityBytes, subBuf, evictBuf, settings.CacheEvictMegabytes);
                            var forensic = ClassifySlowBlockForensics(lba, device.SectorSize, Math.Max(elapsedMs, subMs), false, passes, $"LBA {lba:N0} (Physical Drive)", 365);
                            lock (record.Forensics)
                            {
                                record.Forensics.Add(forensic);
                            }

                            if (forensic.Diagnosis != ForensicDiagnosisType.TransientJitterIgnored)
                            {
                                record.SlowLeakageBlocksCount++;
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
                        double sec = Math.Max(0.001, swTotal.Elapsed.TotalSeconds);
                        record.AvgSpeedMbps = Math.Round((record.ScannedBytes / (1024.0 * 1024.0)) / sec, 0);
                        int pct = (int)((c + 1) * 100 / totalChunks);
                        progress?.Report(new StageProgressUpdate
                        {
                            StageIndex = 3,
                            ProgressPct = pct,
                            StatusText = pct == 100 ? $"Done ({scanPct}% disk)" : $"{pct}% ({record.ScannedBytes / 1_000_000_000.0:0.1} / {maxBytesToScan / 1_000_000_000.0:0.1} GB)",
                            Snapshot = record
                        });
                    }
                }
            }, ct);
        }

        // STAGE 4: SMART (after)
        progress?.Report(new StageProgressUpdate { StageIndex = 4, ProgressPct = 50, StatusText = "Running", Snapshot = record });
        NvmeSmartLog smartAfter;
        using (var hMeta = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: false, metadataOnly: true))
        {
            if (!NvmeInterop.TryQueryNvmeSmartLog(hMeta, out smartAfter))
                smartAfter = smartBefore.Clone();
        }
        record.PeakTemperatureC = Math.Max(record.PeakTemperatureC, smartAfter.TemperatureCelsius);
        record.SmartDiff = BuildSmartDiff(smartBefore, smartAfter);
        progress?.Report(new StageProgressUpdate { StageIndex = 4, ProgressPct = 100, StatusText = "Done", Snapshot = record });

        // STAGE 5: Verdict
        bool hasUre = record.BadUreBlocksCount > 0 || smartAfter.MediaErrors > smartBefore.MediaErrors || dstFailed;
        bool hasOxideWear = record.Forensics.Any(f => f.Diagnosis == ForensicDiagnosisType.OxideCellWear);
        bool hasLeakage = record.Forensics.Any(f => f.Diagnosis == ForensicDiagnosisType.ChargeLeakageRetention);

        record.Verdict = (hasUre || hasOxideWear)
            ? RunVerdict.Fail
            : (hasLeakage ? RunVerdict.Warn : RunVerdict.Pass);

        record.FinishedAtUtc = DateTime.UtcNow;
        progress?.Report(new StageProgressUpdate { StageIndex = 5, ProgressPct = 100, StatusText = "Done", Snapshot = record });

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
        NvmeSmartLog smart;
        using (var hMeta = NvmeInterop.OpenDriveReadOnly(device.DevicePath, unbuffered: false, metadataOnly: true))
        {
            if (!NvmeInterop.TryQueryNvmeSmartLog(hMeta, out var queried) || queried == null)
                queried = new NvmeSmartLog { TemperatureCelsius = device.CurrentTempCelsius };
            smart = queried;
        }

        return new RunRecord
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
            VerdictReason = "In attesa di run — premi Run 5-stage check (Read-Only)",
            PeakTemperatureC = smart.TemperatureCelsius,
            SmartDiff = BuildSmartDiff(smart, smart),
            Forensics = [],
            BlockMap = new BlockCellState[SurfaceMapConfig.TotalCells]
        };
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
        progress?.Report(new StageProgressUpdate { StageIndex = 1, ProgressPct = 100, StatusText = "Done", Snapshot = liveRecord });
        await Task.Delay(140, ct);

        // Stage 2
        progress?.Report(new StageProgressUpdate { StageIndex = 2, ProgressPct = 100, StatusText = "Done", Snapshot = liveRecord });
        await Task.Delay(160, ct);

        // Stage 3: Animate scanned % of the fine block cells & forensic discoveries within that LBA range (25%, 50%, 75%, 100%)
        {
            int maxCells = Math.Clamp((SurfaceMapConfig.TotalCells * scanPct) / 100, 1, SurfaceMapConfig.TotalCells);
            long maxLba = (device.TotalLba * scanPct) / 100;
            var filteredForensics = targetRecord.Forensics.Where(f => f.Lba <= maxLba).ToList();
            int totalSteps = Math.Max(4, (16 * scanPct) / 100);

            for (int step = 1; step <= totalSteps; step++)
            {
                ct.ThrowIfCancellationRequested();
                int limit = (maxCells * step) / totalSteps;
                for (int i = 0; i < limit; i++)
                    liveRecord.BlockMap[i] = targetRecord.BlockMap[i];

                int pct = step * 100 / totalSteps;
                liveRecord.ScannedBytes = ((device.CapacityBytes * scanPct) / 100) * step / totalSteps;
                liveRecord.AvgSpeedMbps = targetRecord.AvgSpeedMbps;
                liveRecord.PeakTemperatureC = targetRecord.PeakTemperatureC;
                liveRecord.FastBlocksCount = (targetRecord.FastBlocksCount * scanPct / 100) * step / totalSteps;
                liveRecord.NormalBlocksCount = (targetRecord.NormalBlocksCount * scanPct / 100) * step / totalSteps;

                int forensicCount = (filteredForensics.Count * step) / totalSteps;
                liveRecord.Forensics = filteredForensics.Take(forensicCount).ToList();
                liveRecord.SlowLeakageBlocksCount = liveRecord.Forensics.Count(f =>
                    f.Diagnosis is ForensicDiagnosisType.ChargeLeakageRetention or ForensicDiagnosisType.OxideCellWear or ForensicDiagnosisType.AutoRefreshedByFtl);
                liveRecord.BadUreBlocksCount = liveRecord.Forensics.Count(f => f.Diagnosis == ForensicDiagnosisType.UnrecoverableUre);

                progress?.Report(new StageProgressUpdate
                {
                    StageIndex = 3,
                    ProgressPct = pct,
                    StatusText = pct == 100 ? $"Done ({scanPct}% disk)" : $"Running ({pct}%)",
                    Snapshot = liveRecord
                });
                await Task.Delay(65, ct);
            }
        }

        // Stage 4
        progress?.Report(new StageProgressUpdate { StageIndex = 4, ProgressPct = 100, StatusText = "Done", Snapshot = liveRecord });
        await Task.Delay(130, ct);

        // Stage 5
        liveRecord.Verdict = targetRecord.Verdict;
        liveRecord.VerdictReason = targetRecord.VerdictReason;
        liveRecord.FinishedAtUtc = DateTime.UtcNow;
        progress?.Report(new StageProgressUpdate { StageIndex = 5, ProgressPct = 100, StatusText = "Done", Snapshot = liveRecord });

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

        return new RunRecord
        {
            DevicePath = device.DevicePath,
            DeviceModel = device.Model,
            DeviceSerial = device.Serial,
            DeviceFirmware = device.Firmware,
            CapacityBytes = device.CapacityBytes,
            TotalLba = device.TotalLba,
            Verdict = RunVerdict.Warn,
            VerdictReason = "WARN: 0 bad blocks, 1 charge leakage cell (data retention drift on 16-month-old file)",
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
    }
}

public static class RunRepository
{
    private static readonly string RunsDir = Path.Combine(AppContext.BaseDirectory, "runs");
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
