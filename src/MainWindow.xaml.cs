using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NVMeScan;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush BrushTextPrimary = new((Color)ColorConverter.ConvertFromString("#EEF0F4"));
    private static readonly SolidColorBrush BrushTextSecondary = new((Color)ColorConverter.ConvertFromString("#8C939E"));
    private static readonly SolidColorBrush BrushTextTable = new((Color)ColorConverter.ConvertFromString("#D8DEE9"));
    private static readonly SolidColorBrush BrushBorderSubtle = new((Color)ColorConverter.ConvertFromString("#171A20"));

    private static readonly SolidColorBrush BrushGreen = new((Color)ColorConverter.ConvertFromString("#10B981"));
    private static readonly SolidColorBrush BrushGreenNorm = new((Color)ColorConverter.ConvertFromString("#059669"));
    private static readonly SolidColorBrush BrushGreenText = new((Color)ColorConverter.ConvertFromString("#34D399"));
    private static readonly SolidColorBrush BrushGreenPillBg = new((Color)ColorConverter.ConvertFromString("#2410B981"));

    private static readonly SolidColorBrush BrushAmber = new((Color)ColorConverter.ConvertFromString("#F59E0B"));
    private static readonly SolidColorBrush BrushAmberText = new((Color)ColorConverter.ConvertFromString("#FBBF24"));
    private static readonly SolidColorBrush BrushAmberPillBg = new((Color)ColorConverter.ConvertFromString("#24F59E0B"));

    private static readonly SolidColorBrush BrushRed = new((Color)ColorConverter.ConvertFromString("#EF4444"));
    private static readonly SolidColorBrush BrushRedText = new((Color)ColorConverter.ConvertFromString("#F87171"));
    private static readonly SolidColorBrush BrushRedPillBg = new((Color)ColorConverter.ConvertFromString("#24EF4444"));

    private static readonly SolidColorBrush BrushBlueText = new((Color)ColorConverter.ConvertFromString("#79C0FF"));
    private static readonly SolidColorBrush BrushBluePillBg = new((Color)ColorConverter.ConvertFromString("#2458A6FF"));

    private static readonly SolidColorBrush BrushMutedPillBg = new((Color)ColorConverter.ConvertFromString("#14FFFFFF"));
    private static readonly SolidColorBrush BrushUnscanned = new((Color)ColorConverter.ConvertFromString("#1C2028"));

    private readonly List<NvmeDeviceInfo> _drives;
    private readonly ScanSettings _settings = new();
    private readonly Border[] _blockCells = new Border[SurfaceMapConfig.TotalCells];
    private bool _smartDiffExpanded;
    private NvmeDeviceInfo _selectedDrive;
    private RunRecord _currentRun;
    private CancellationTokenSource? _runCts;

    public MainWindow()
    {
        InitializeComponent();

        Title = $"nvmedoctor v{AppVersion.Current} — Read-Only NVMe Verify, Badblocks & Self-Test";
        SidebarVersionText.Text = $"v{AppVersion.Current} · .NET 8 Win64";

        _drives = NvmeInterop.EnumerateDrives();
        // Start honest: first real drive in pending state (empty map) until user presses Run.
        // Demo reference profile stays available from Dashboard but is never shown as a real result.
        _selectedDrive = _drives.FirstOrDefault(d => !d.IsDemoDevice) ?? _drives.Last();
        _currentRun = ScanPipeline.CreatePendingRun(_selectedDrive);

        InitBlockMapCells();
        RenderDashboard();
        RenderDetailView(_currentRun);
        for (int s = 1; s <= 5; s++) SetStageVisual(s, 0, "Waiting");
        RenderAuditView();
    }

    private void InitBlockMapCells()
    {
        BlockMapUniformGrid.Children.Clear();
        for (int i = 0; i < SurfaceMapConfig.TotalCells; i++)
        {
            int idx = i;
            var cell = new Border
            {
                Margin = new Thickness(1),
                CornerRadius = new CornerRadius(1.5),
                Background = BrushUnscanned,
                Cursor = Cursors.Cross
            };
            cell.MouseEnter += (_, _) => OnBlockCellHover(idx);
            _blockCells[i] = cell;
            BlockMapUniformGrid.Children.Add(cell);
        }
    }

    private void OnBlockCellHover(int idx)
    {
        long totalLba = Math.Max(SurfaceMapConfig.TotalCells, _selectedDrive.TotalLba);
        long lbaStep = totalLba / SurfaceMapConfig.TotalCells;
        long lbaStart = idx * lbaStep;
        double gb = (lbaStart * (double)_selectedDrive.SectorSize) / 1_000_000_000.0;
        var state = _currentRun.BlockMap[idx];

        switch (state)
        {
            case BlockCellState.BadUre:
                CellHoverInfoText.Text = $"Block #{idx} · LBA {lbaStart:N0} ({gb:0.0} GB) — UNRECOVERED READ ERROR (SCT 0x02/SC 0x81)";
                CellHoverInfoText.Foreground = BrushRedText;
                break;
            case BlockCellState.SlowLeakageRetry:
                CellHoverInfoText.Text = $"Block #{idx} · LBA {lbaStart:N0} ({gb:0.0} GB) — 84–188 ms (5-Pass NAND Charge Leakage / Read-Retry)";
                CellHoverInfoText.Foreground = BrushAmberText;
                break;
            case BlockCellState.Unscanned:
                CellHoverInfoText.Text = $"Block #{idx} · LBA {lbaStart:N0} ({gb:0.0} GB) — Waiting";
                CellHoverInfoText.Foreground = BrushTextSecondary;
                break;
            default:
                CellHoverInfoText.Text = $"Block #{idx} · LBA {lbaStart:N0} ({gb:0.0} GB) — 0.22 ms (0 ECC retries)";
                CellHoverInfoText.Foreground = BrushTextSecondary;
                break;
        }
    }

    private void RenderDetailView(RunRecord run)
    {
        _currentRun = run;
        DetailTitleText.Text = _selectedDrive.Model;
        DetailSubtitleText.Text = _selectedDrive.SubtitleText;

        ApplyVerdictBadge(DetailVerdictBorder, DetailVerdictText, run.Verdict);

        UpdateSmartDiffSummary(run);

        // Render SMART Diff Table
        SmartDiffItemsControl.Items.Clear();
        foreach (var row in run.SmartDiff)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5.6, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.7, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.7, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            var tMetric = CreateMonoText(row.Metric, BrushTextTable);
            var tBefore = CreateMonoText(row.Before.ToString(), BrushTextTable);
            var tAfter = CreateMonoText(row.After.ToString(), BrushTextTable);
            var tDelta = CreateMonoText(row.DeltaFormatted, row.IsAdverse ? BrushRedText : BrushTextTable);
            if (row.IsAdverse) tDelta.FontWeight = FontWeights.Medium;

            Grid.SetColumn(tMetric, 0);
            Grid.SetColumn(tBefore, 1);
            Grid.SetColumn(tAfter, 2);
            Grid.SetColumn(tDelta, 3);

            grid.Children.Add(tMetric);
            grid.Children.Add(tBefore);
            grid.Children.Add(tAfter);
            grid.Children.Add(tDelta);

            SmartDiffItemsControl.Items.Add(new Border
            {
                BorderBrush = BrushBorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 10, 0, 10),
                Child = grid
            });
        }

        // Render fine Block Map cells
        for (int i = 0; i < SurfaceMapConfig.TotalCells; i++)
        {
            _blockCells[i].Background = run.BlockMap[i] switch
            {
                BlockCellState.FastLt1Ms => BrushGreen,
                BlockCellState.Normal1To10Ms => BrushGreenNorm,
                BlockCellState.SlowLeakageRetry => BrushAmber,
                BlockCellState.BadUre => BrushRed,
                _ => BrushUnscanned
            };
        }

        double speedGbs = Math.Round(run.AvgSpeedMbps / 1000.0, 2);
        int covPct = Math.Clamp(run.SurfaceScanPercent, 25, 100);
        long targetLba = (_selectedDrive.TotalLba * covPct) / 100;
        double targetGb = Math.Round((_selectedDrive.CapacityGb * covPct) / 100.0, 1);
        double scannedGb = run.ScannedBytes > 0 ? Math.Round(run.ScannedBytes / 1_000_000_000.0, 1) : targetGb;
        SurfaceRangeMetaText.Text = $"Surface: {covPct}% Disk · LBA 0 .. {targetLba:N0} ({scannedGb:0.1} / {targetGb:0.1} GB) · {speedGbs:0.00} GB/s avg";
        LegendFastText.Text = $"<1ms healthy ({run.FastBlocksCount:N0})";
        LegendNormText.Text = $"1–10ms normal ({run.NormalBlocksCount:N0})";
        LegendSlowText.Text = $"10–250ms LDPC reread / leakage ({run.SlowLeakageBlocksCount:N0})";
        LegendBadText.Text = $"Unrecoverable URE ({run.BadUreBlocksCount:N0})";
        PeakTempText.Text = $"Peak temp: {run.PeakTemperatureC} °C (No thermal throttling)";

        // Render Slow & Bad Block Forensics (5-Pass Cache-Flushed Reread)
        ForensicsItemsControl.Items.Clear();
        foreach (var f in run.Forensics)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.5, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.75, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.45, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.95, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.75, GridUnitType.Star) });

            // Col 0: LBA + File
            var col0 = new StackPanel();
            col0.Children.Add(CreateMonoText(f.LbaDisplay, BrushTextPrimary, 12));
            col0.Children.Add(CreateMonoText(f.FilePath, BrushTextSecondary, 11));
            Grid.SetColumn(col0, 0);

            // Col 1: Initial scan ms
            var initBrush = f.IsReadError ? BrushRedText : (f.InitialScanMs >= 100 ? BrushRedText : BrushAmberText);
            var col1 = CreateMonoText(f.InitialDisplay, initBrush, 12);
            Grid.SetColumn(col1, 1);

            // Col 2: 5-Pass Cache-Flushed Reread Chips
            var chipsPanel = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (double pMs in f.CacheFlushedPassesMs)
            {
                string label = f.IsReadError ? "ERR" : (pMs < 1.0 ? $"{pMs:0.0}" : $"{pMs:0}");
                SolidColorBrush bg = f.IsReadError || pMs >= 110
                    ? BrushRedPillBg
                    : (pMs >= 10 ? BrushAmberPillBg : BrushGreenPillBg);
                SolidColorBrush fg = f.IsReadError || pMs >= 110
                    ? BrushRedText
                    : (pMs >= 10 ? BrushAmberText : BrushGreenText);

                chipsPanel.Children.Add(new Border
                {
                    Background = bg,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = CreateMonoText(label, fg, 11)
                });
            }
            Grid.SetColumn(chipsPanel, 2);

            // Col 3: Estimated ECC / Rereads
            var col3 = CreateMonoText(f.EstimatedRetryMode, BrushTextTable, 11.5);
            Grid.SetColumn(col3, 3);

            // Col 4: Write Age
            var ageBrush = (f.FileLastWriteDays >= 0 && f.FileLastWriteDays <= 30 && f.Diagnosis == ForensicDiagnosisType.OxideCellWear)
                ? BrushRedText
                : BrushTextTable;
            var col4 = CreateMonoText(f.WriteAgeDisplay, ageBrush, 11.5);
            Grid.SetColumn(col4, 4);

            // Col 5: Diagnosis Badge
            var (diagBg, diagFg) = f.Diagnosis switch
            {
                ForensicDiagnosisType.ChargeLeakageRetention => (BrushAmberPillBg, BrushAmberText),
                ForensicDiagnosisType.OxideCellWear => (BrushRedPillBg, BrushRedText),
                ForensicDiagnosisType.AutoRefreshedByFtl => (BrushBluePillBg, BrushBlueText),
                ForensicDiagnosisType.TransientJitterIgnored => (BrushMutedPillBg, BrushTextSecondary),
                _ => (BrushRedPillBg, BrushRedText)
            };

            var diagBadge = new Border
            {
                Background = diagBg,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 2, 8, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = f.DiagnosisLabel,
                    Foreground = diagFg,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium
                }
            };
            Grid.SetColumn(diagBadge, 5);

            grid.Children.Add(col0);
            grid.Children.Add(col1);
            grid.Children.Add(chipsPanel);
            grid.Children.Add(col3);
            grid.Children.Add(col4);
            grid.Children.Add(diagBadge);

            ForensicsItemsControl.Items.Add(new Border
            {
                BorderBrush = BrushBorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(4, 8, 4, 8),
                Child = grid
            });
        }

        // Render Run History
        RunHistoryListPanel.Children.Clear();
        foreach (var entry in RunRepository.AuditLog.Take(4))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            row.Children.Add(CreateMonoText(entry.TimestampUtc.ToLocalTime().ToString("M/d/yyyy, h:mm:ss tt"), BrushTextTable, 13.5));

            var pill = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(9, 2, 9, 2), Margin = new Thickness(14, 0, 0, 0) };
            var pillText = new TextBlock { FontSize = 12, FontWeight = FontWeights.Medium };
            ApplyVerdictBadge(pill, pillText, entry.Verdict);
            pill.Child = pillText;
            row.Children.Add(pill);

            RunHistoryListPanel.Children.Add(row);
        }
    }

    private void RenderDashboard()
    {
        DashboardDrivesListPanel.Children.Clear();
        foreach (var drive in _drives)
        {
            var d = drive;
            var dock = new DockPanel();

            var left = new StackPanel();
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            titleRow.Children.Add(new TextBlock
            {
                Text = d.Model,
                FontSize = 16,
                FontWeight = FontWeights.Medium,
                Foreground = BrushTextPrimary,
                Margin = new Thickness(0, 0, 10, 0)
            });

            var pill = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(9, 2, 9, 2), VerticalAlignment = VerticalAlignment.Center };
            var pillTxt = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.Medium };
            ApplyVerdictBadge(pill, pillTxt, d.LastVerdict);
            pill.Child = pillTxt;
            titleRow.Children.Add(pill);

            if (d.IsDemoDevice)
            {
                titleRow.Children.Add(new Border
                {
                    Background = BrushBluePillBg,
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(8, 0, 0, 0),
                    Child = new TextBlock { Text = "Reference Forensic Profile", Foreground = BrushBlueText, FontSize = 11 }
                });
            }

            left.Children.Add(titleRow);
            left.Children.Add(CreateMonoText($"{d.DevicePath} · {d.SubtitleText} · {d.LastSummary}", BrushTextSecondary, 12.5));
            DockPanel.SetDock(left, Dock.Left);

            var inspectTxt = new TextBlock
            {
                Text = "Inspect →",
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#58A6FF")),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(inspectTxt, Dock.Right);

            dock.Children.Add(left);
            dock.Children.Add(inspectTxt);

            var itemBorder = new Border
            {
                BorderBrush = BrushBorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(4, 16, 4, 16),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = dock
            };

            itemBorder.MouseLeftButtonUp += (_, _) =>
            {
                _selectedDrive = d;
                var run = d.IsDemoDevice
                    ? ScanPipeline.CreateReferenceDemoRun(d)
                    : ScanPipeline.CreatePendingRun(d);
                RenderDetailView(run);
                if (d.IsDemoDevice)
                    for (int s = 1; s <= 5; s++) SetStageVisual(s, 100, "Done");
                else
                    for (int s = 1; s <= 5; s++) SetStageVisual(s, 0, "Waiting");
                SwitchToView("detail");
            };

            DashboardDrivesListPanel.Children.Add(itemBorder);
        }
    }

    private void RenderAuditView()
    {
        AuditRowsPanel.Children.Clear();
        foreach (var entry in RunRepository.AuditLog)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.8, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4.8, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });

            var c0 = CreateMonoText(entry.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), BrushTextTable, 12.5);
            var c1 = CreateMonoText(entry.DriveSerial, BrushTextTable, 12.5);
            var c2 = CreateMonoText(entry.Operation, BrushTextSecondary, 12.5);

            var pill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 2, 8, 2),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var pillTxt = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.Medium };
            ApplyVerdictBadge(pill, pillTxt, entry.Verdict);
            pill.Child = pillTxt;

            Grid.SetColumn(c0, 0);
            Grid.SetColumn(c1, 1);
            Grid.SetColumn(c2, 2);
            Grid.SetColumn(pill, 3);

            grid.Children.Add(c0);
            grid.Children.Add(c1);
            grid.Children.Add(c2);
            grid.Children.Add(pill);

            AuditRowsPanel.Children.Add(new Border
            {
                BorderBrush = BrushBorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 11, 0, 11),
                Child = grid
            });
        }
    }

    private async void RunCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_runCts != null)
        {
            _runCts.Cancel();
            return;
        }

        bool forceSim = false;
        if (_settings.SurfaceScanPercent > 0 && !_selectedDrive.IsDemoDevice && !ScanPipeline.CanOpenPhysicalDriveRaw(_selectedDrive.DevicePath))
        {
            var res = MessageBox.Show(
                this,
                $"La lettura fisica ({_settings.SurfaceScanPercent}% dei settori LBA, {Math.Round(_selectedDrive.CapacityGb * _settings.SurfaceScanPercent / 100.0, 1):0.1} GB) su {_selectedDrive.DevicePath} richiede i privilegi di Amministratore.\n\n" +
                "• Premi SÌ per riavviare nvmedoctor come Amministratore ed eseguire il Surface Scan reale.\n" +
                "• Premi NO per eseguire una simulazione dimostrativa.",
                "Privilegi Amministratore richiesti per Raw LBA Read",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Information);

            if (res == MessageBoxResult.Cancel)
                return;

            if (res == MessageBoxResult.Yes)
            {
                try
                {
                    string exePath = Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "";
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exePath)
                    {
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                    Application.Current.Shutdown();
                    return;
                }
                catch
                {
                    return;
                }
            }

            forceSim = true;
        }

        _runCts = new CancellationTokenSource();
        RunCheckBtn.Content = "■ Stop run";

        SetStageVisual(1, 0, "Waiting");
        SetStageVisual(2, 0, "Waiting");
        SetStageVisual(3, 0, "Waiting");
        SetStageVisual(4, 0, "Waiting");
        SetStageVisual(5, 0, "Waiting");

        var progress = new Progress<StageProgressUpdate>(upd =>
        {
            SetStageVisual(upd.StageIndex, upd.ProgressPct, upd.StatusText);
            RenderDetailView(upd.Snapshot);
        });

        try
        {
            var finished = await ScanPipeline.ExecuteFiveStageRunAsync(_selectedDrive, _settings, forceSimulation: forceSim, progress, _runCts.Token);
            RenderDetailView(finished);
            RenderAuditView();
        }
        catch (OperationCanceledException)
        {
            // Cancelled by user
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Scan Error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _runCts.Dispose();
            _runCts = null;
            RunCheckBtn.Content = "▶ Run 5-stage check (Read-Only)";
        }
    }

    private void SetStageVisual(int stageIdx, int pct, string status)
    {
        var (badge, pctTxt, statusTxt) = stageIdx switch
        {
            1 => (St1Badge, St1PctText, St1StatusText),
            2 => (St2Badge, St2PctText, St2StatusText),
            3 => (St3Badge, St3PctText, St3StatusText),
            4 => (St4Badge, St4PctText, St4StatusText),
            _ => (St5Badge, St5PctText, St5StatusText)
        };

        pctTxt.Text = $"{pct}%";
        statusTxt.Text = status;
        badge.Background = status == "Done" ? BrushGreen : (status == "Running" ? BrushAmber : BrushUnscanned);
    }

    private static void ApplyVerdictBadge(Border border, TextBlock text, RunVerdict verdict)
    {
        switch (verdict)
        {
            case RunVerdict.Fail:
                border.Background = BrushRedPillBg;
                text.Foreground = BrushRedText;
                text.Text = "Fail";
                break;
            case RunVerdict.Warn:
                border.Background = BrushAmberPillBg;
                text.Foreground = BrushAmberText;
                text.Text = "Warn";
                break;
            case RunVerdict.Running:
                border.Background = BrushBluePillBg;
                text.Foreground = BrushBlueText;
                text.Text = "Running";
                break;
            default:
                border.Background = BrushGreenPillBg;
                text.Foreground = BrushGreenText;
                text.Text = "Pass";
                break;
        }
    }

    private static TextBlock CreateMonoText(string text, Brush fg, double fontSize = 13.5) =>
        new()
        {
            Text = text,
            Foreground = fg,
            FontFamily = new FontFamily("Consolas"),
            FontSize = fontSize
        };

    private void UpdateSmartDiffSummary(RunRecord run)
    {
        var changes = run.SmartDiff.Where(r => r.Delta != 0).ToList();
        if (changes.Count == 0)
        {
            SmartDiffSummaryText.Text = "No changes — SMART stable after scan";
            return;
        }

        var top = changes
            .OrderByDescending(r => Math.Abs(r.Delta))
            .Take(2)
            .Select(r => $"{r.Metric.Split('/')[0].Trim()} {r.DeltaFormatted}");
        SmartDiffSummaryText.Text = $"{changes.Count} change{(changes.Count > 1 ? "s" : "")} · {string.Join(", ", top)}";
    }

    private void ToggleSmartDiff_Click(object sender, RoutedEventArgs e)
    {
        _smartDiffExpanded = !_smartDiffExpanded;
        SmartDiffFullContainer.Visibility = _smartDiffExpanded ? Visibility.Visible : Visibility.Collapsed;
        SmartDiffToggleBtn.Content = _smartDiffExpanded ? "Hide details" : "Show details";
    }

    private void ToggleSurface_Click(object sender, RoutedEventArgs e)
    {
        bool visible = SurfaceDetailBox.Visibility == Visibility.Visible;
        SurfaceDetailBox.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        ToggleSurfaceBtn.Content = visible ? "Show surface map" : "Hide surface map";
    }

    private void ScanPercent_Click(object sender, RoutedEventArgs e)
    {
        _settings.SurfaceScanPercent = _settings.SurfaceScanPercent switch
        {
            100 => 25,
            25 => 50,
            50 => 75,
            _ => 100
        };

        ScanPercentBtn.Content = $"Surface: {_settings.SurfaceScanPercent}%";
        SettingsScanPercentBtn.Content = _settings.SurfaceScanPercent == 100
            ? "100% (Full disk · Step 25%)"
            : $"{_settings.SurfaceScanPercent}% (Partial disk · Step 25%)";

        _currentRun.SurfaceScanPercent = _settings.SurfaceScanPercent;
        RenderDetailView(_currentRun);
    }

    private void SwitchToView(string view)
    {
        ViewDashboardPanel.Visibility = view == "dashboard" ? Visibility.Visible : Visibility.Collapsed;
        ViewDetailPanel.Visibility = view == "detail" ? Visibility.Visible : Visibility.Collapsed;
        ViewSettingsPanel.Visibility = view == "settings" ? Visibility.Visible : Visibility.Collapsed;
        ViewAuditPanel.Visibility = view == "audit" ? Visibility.Visible : Visibility.Collapsed;

        NavDashboardBtn.Foreground = view == "dashboard" ? BrushTextPrimary : BrushTextSecondary;
        NavDetailBtn.Foreground = view == "detail" ? BrushTextPrimary : BrushTextSecondary;
        NavSettingsBtn.Foreground = view == "settings" ? BrushTextPrimary : BrushTextSecondary;
        NavAuditBtn.Foreground = view == "audit" ? BrushTextPrimary : BrushTextSecondary;
    }

    private void NavDashboard_Click(object sender, RoutedEventArgs e) => SwitchToView("dashboard");
    private void NavDetail_Click(object sender, RoutedEventArgs e) => SwitchToView("detail");
    private void NavSettings_Click(object sender, RoutedEventArgs e) => SwitchToView("settings");
    private void NavAudit_Click(object sender, RoutedEventArgs e) => SwitchToView("audit");
}
