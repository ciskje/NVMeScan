using System.Diagnostics;
using System.IO;
using System.Windows;

namespace NVMeScan;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--self-test"))
        {
            RunAutomatedSelfTest();
            Shutdown(0);
            return;
        }

        var win = new MainWindow();
        MainWindow = win;
        win.Show();
    }

    private static void RunAutomatedSelfTest()
    {
        // 1. Verify ReadOnlyGuard blocks write access and non-whitelisted opcodes
        ReadOnlyGuard.AssertReadOnlyAccess(ReadOnlyGuard.GENERIC_READ);
        bool writeBlocked = false;
        try
        {
            ReadOnlyGuard.AssertReadOnlyAccess(ReadOnlyGuard.GENERIC_WRITE);
        }
        catch (InvalidOperationException)
        {
            writeBlocked = true;
        }
        if (!writeBlocked)
            throw new Exception("Self-test failed: ReadOnlyGuard did not block GENERIC_WRITE.");

        bool formatBlocked = false;
        try
        {
            // NVMe Admin Format NVM opcode = 0x80 (must be blocked!)
            ReadOnlyGuard.AssertSafeIoctl(ReadOnlyGuard.IOCTL_STORAGE_PROTOCOL_COMMAND, 0x80);
        }
        catch (InvalidOperationException)
        {
            formatBlocked = true;
        }
        if (!formatBlocked)
            throw new Exception("Self-test failed: ReadOnlyGuard did not block NVMe Format opcode 0x80.");

        // 2. Verify all 5 Slow-Block Forensic Signatures (Charge Leakage vs Oxide Wear vs FTL Scrub vs Jitter vs URE)
        var sLeak = ScanPipeline.ClassifySlowBlockForensics(540_112_000, 512, 84, false, [81, 85, 79, 83, 82], @"C:\Archive\photos.zip", 580);
        if (sLeak.Diagnosis != ForensicDiagnosisType.ChargeLeakageRetention)
            throw new Exception($"Expected ChargeLeakageRetention, got {sLeak.Diagnosis}");

        var sWear = ScanPipeline.ClassifySlowBlockForensics(612_440_128, 512, 132, false, [128, 149, 162, 171, 188], @"C:\Work\db.wal", 4);
        if (sWear.Diagnosis != ForensicDiagnosisType.OxideCellWear)
            throw new Exception($"Expected OxideCellWear, got {sWear.Diagnosis}");

        var sScrub = ScanPipeline.ClassifySlowBlockForensics(804_119_040, 512, 176, false, [169, 0.2, 0.2, 0.2, 0.2], @"C:\Windows\mrt.exe", 670);
        if (sScrub.Diagnosis != ForensicDiagnosisType.AutoRefreshedByFtl)
            throw new Exception($"Expected AutoRefreshedByFtl, got {sScrub.Diagnosis}");

        var sJitter = ScanPipeline.ClassifySlowBlockForensics(219_004_928, 512, 44, false, [0.2, 0.2, 0.2, 0.2, 0.2], @"C:\Temp\cache.bin", 60);
        if (sJitter.Diagnosis != ForensicDiagnosisType.TransientJitterIgnored)
            throw new Exception($"Expected TransientJitterIgnored, got {sJitter.Diagnosis}");

        var sUre = ScanPipeline.ClassifySlowBlockForensics(412_890_112, 512, 0, true, [0, 0, 0, 0, 0], @"C:\VM\node.vhdx", 420);
        if (sUre.Diagnosis != ForensicDiagnosisType.UnrecoverableUre)
            throw new Exception($"Expected UnrecoverableUre, got {sUre.Diagnosis}");

        // 3. Verify real drive enumeration + SMART diff generation
        var drives = NvmeInterop.EnumerateDrives();
        if (drives.Count == 0)
            throw new Exception("Self-test failed: No drives enumerated.");

        var demoRun = ScanPipeline.CreateReferenceDemoRun(drives.Last());
        if (demoRun.SmartDiff.Count != 16 || demoRun.Verdict != RunVerdict.Fail)
            throw new Exception("Self-test failed: Reference SMART diff or verdict mismatch.");

        // 4. Windows disk-event probe must never throw (best-effort, read-only)
        var probeResult = WindowsDiskEvents.QuerySince(0, DateTime.UtcNow.AddMinutes(-1));
        if (probeResult is null)
            throw new Exception("Self-test failed: WindowsDiskEvents returned null.");

        // 5. Speed history: synthetic demo data present, marks in range, trim cap holds
        if (demoRun.SpeedHistory.Count == 0)
            throw new Exception("Self-test failed: demo run has no SpeedHistory.");
        if (demoRun.SpeedEventMarks.Any(m => m.SampleIndex < 0 || m.SampleIndex >= demoRun.SpeedHistory.Count))
            throw new Exception("Self-test failed: SpeedEventMark out of range.");
        var trimRun = new RunRecord { LiveSpeedMbps = 3000 };
        for (int i = 0; i < ScanPipeline.MaxSpeedSamples + 500; i++)
        {
            trimRun.LiveSpeedMbps = 3000 + (i % 100);
            ScanPipeline.AppendSpeedSample(trimRun, i * 120L);
            if (i % 300 == 0) trimRun.SpeedEventMarks.Add(new SpeedEventMark { SampleIndex = trimRun.SpeedHistory.Count - 1, IsBad = false });
        }
        if (trimRun.SpeedHistory.Count > ScanPipeline.MaxSpeedSamples)
            throw new Exception("Self-test failed: SpeedHistory exceeded cap.");
        if (trimRun.SpeedEventMarks.Any(m => m.SampleIndex < 0 || m.SampleIndex >= trimRun.SpeedHistory.Count))
            throw new Exception("Self-test failed: trimmed SpeedEventMark out of range.");

        string reportPath = Path.Combine(AppContext.BaseDirectory, "self-test-ok.txt");
        File.WriteAllText(reportPath,
            $"SELF-TEST PASSED v{AppVersion.Current} ({DateTime.UtcNow:O})\n" +
            $"Enumerated drives: {drives.Count} ({string.Join(", ", drives.Select(d => d.Model))})\n" +
            $"ReadOnlyGuard: OK (GENERIC_WRITE & Format 0x80 blocked)\n" +
            $"Forensic Signatures (5-Pass Cache-Flushed Reread): 5/5 OK\n");
    }
}
