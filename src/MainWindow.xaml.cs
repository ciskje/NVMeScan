using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NVMeScan;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush BrushTextPrimary = new((Color)ColorConverter.ConvertFromString("#EEF0F4"));
    private static readonly SolidColorBrush BrushTextSecondary = new((Color)ColorConverter.ConvertFromString("#8C939E"));
    private static readonly SolidColorBrush BrushTextMuted = new((Color)ColorConverter.ConvertFromString("#5E6570"));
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

    private readonly List<NvmeDeviceInfo> _drives = new();
    private readonly ScanSettings _settings = new();
    private readonly Border[] _blockCells = new Border[SurfaceMapConfig.TotalCells];
    private bool _smartDiffExpanded;
    private bool _applyingLanguage;
    private NvmeDeviceInfo _selectedDrive = new() { Model = "", Serial = "N/A" };
    private RunRecord _currentRun;
    private CancellationTokenSource? _runCts;

    public MainWindow()
    {
        L10n.Init();
        InitializeComponent();

        Title = $"NVMeScan v{AppVersion.Current} — Read-Only NVMe Verify, Badblocks & Self-Test";
        SidebarVersionText.Text = $"v{AppVersion.Current} · .NET 8 Win64";

        LanguageComboBox.ItemsSource = L10n.Names;
        _applyingLanguage = true;
        LanguageComboBox.SelectedIndex = (int)L10n.Current;
        _applyingLanguage = false;

        ReloadDrives();
        _currentRun = ScanPipeline.CreatePendingRun(_selectedDrive!);

        InitBlockMapCells();
        for (int s = 1; s <= 5; s++) SetStageVisual(s, 0, L10n.T("Status.Waiting"));
        ApplyLanguage();
        SwitchToView("dashboard");
    }

    /// <summary>Re-enumerates PhysicalDrives, preserving the current selection when still present.</summary>
    private void ReloadDrives()
    {
        _drives.Clear();
        _drives.AddRange(NvmeInterop.EnumerateDrives());
        var keep = _drives.FirstOrDefault(d => d.DevicePath == _selectedDrive?.DevicePath);
        _selectedDrive = keep ?? _drives.FirstOrDefault()
            ?? new NvmeDeviceInfo
            {
                DriveNumber = -1,
                DevicePath = "",
                Model = L10n.T("Dash.NoDrive"),
                Serial = "N/A",
                LastSummary = L10n.T("Dash.NoDriveSub")
            };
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
                CellHoverInfoText.Text = $"{L10n.T("Hover.Block")} #{idx} · LBA {lbaStart:N0} ({gb:0.0} GB) — UNRECOVERED READ ERROR (SCT 0x02/SC 0x81)";
                CellHoverInfoText.Foreground = BrushRedText;
                break;
            case BlockCellState.SlowLeakageRetry:
                CellHoverInfoText.Text = $"{L10n.T("Hover.Block")} #{idx} · LBA {lbaStart:N0} ({gb:0.0} GB) — 84–188 ms (5-Pass NAND Charge Leakage / Read-Retry)";
                CellHoverInfoText.Foreground = BrushAmberText;
                break;
            case BlockCellState.Unscanned:
                CellHoverInfoText.Text = $"{L10n.T("Hover.Block")} #{idx} · LBA {lbaStart:N0} ({gb:0.0} GB) — {L10n.T("Hover.Waiting")}";
                CellHoverInfoText.Foreground = BrushTextSecondary;
                break;
            default:
                CellHoverInfoText.Text = $"{L10n.T("Hover.Block")} #{idx} · LBA {lbaStart:N0} ({gb:0.0} GB) — 0.22 ms (0 ECC retries)";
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
        SurfaceRangeMetaText.Text = L10n.T("Map.Meta", covPct,
            scannedGb.ToString("0.0", CultureInfo.InvariantCulture),
            targetGb.ToString("0.0", CultureInfo.InvariantCulture),
            targetLba.ToString("N0", CultureInfo.InvariantCulture),
            speedGbs.ToString("0.00", CultureInfo.InvariantCulture));
        LegendFastText.Text = L10n.T("Legend.Fast", run.FastBlocksCount.ToString("N0"));
        LegendNormText.Text = L10n.T("Legend.Norm", run.NormalBlocksCount.ToString("N0"));
        LegendSlowText.Text = L10n.T("Legend.Slow", run.SlowLeakageBlocksCount.ToString("N0"));
        LegendBadText.Text = L10n.T("Legend.Bad", run.BadUreBlocksCount.ToString("N0"));
        PeakTempText.Text = run.LiveTemperatureC > 0
            ? L10n.T("Temp.LivePeak", run.LiveTemperatureC, run.PeakTemperatureC)
            : L10n.T("Temp.PeakOnly", run.PeakTemperatureC);

        RenderSpeedChart(run);
        RenderTempChart(run);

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
        if (_drives.Count == 0)
        {
            DashboardDrivesListPanel.Children.Add(new TextBlock
            {
                Text = L10n.T("Dash.Empty"),
                Foreground = BrushTextSecondary,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13,
                Margin = new Thickness(4, 16, 4, 16)
            });
            return;
        }
        foreach (var drive in _drives)
        {
            var d = drive;
            // Grid star+Auto: la colonna destra (Inspect) ha sempre il suo spazio,
            // il sottotitolo a sinistra viene troncato con ellipsis invece di sovrapporsi.
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel();
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            titleRow.Children.Add(new TextBlock
            {
                Text = d.Model,
                FontSize = 16,
                FontWeight = FontWeights.Medium,
                Foreground = BrushTextPrimary,
                Margin = new Thickness(0, 0, 10, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var pill = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(9, 2, 9, 2), VerticalAlignment = VerticalAlignment.Center };
            var pillTxt = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.Medium };
            ApplyVerdictBadge(pill, pillTxt, d.LastVerdict);
            pill.Child = pillTxt;
            titleRow.Children.Add(pill);

            left.Children.Add(titleRow);
            var subtitle = CreateMonoText($"{d.DevicePath} · {d.SubtitleText} · {d.LastSummary}", BrushTextSecondary, 12.5);
            subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
            left.Children.Add(subtitle);
            Grid.SetColumn(left, 0);

            var inspectTxt = new TextBlock
            {
                Text = L10n.T("Dash.Inspect"),
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#58A6FF")),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(16, 0, 0, 0)
            };
            Grid.SetColumn(inspectTxt, 1);

            grid.Children.Add(left);
            grid.Children.Add(inspectTxt);

            var itemBorder = new Border
            {
                BorderBrush = BrushBorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(4, 16, 4, 16),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = grid
            };

            itemBorder.MouseLeftButtonUp += (_, _) =>
            {
                _selectedDrive = d;
                RenderDetailView(ScanPipeline.CreatePendingRun(d));
                for (int s = 1; s <= 5; s++) SetStageVisual(s, 0, L10n.T("Status.Waiting"));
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
        // L'app gira gia' come Amministratore (manifest requireAdministrator): se il raw read
        // fallisce il disco e' occupato/bloccato — offri solo la simulazione, niente altro UAC.
        if (_settings.SurfaceScanPercent > 0 && !_selectedDrive.IsDemoDevice && !ScanPipeline.CanOpenPhysicalDriveRaw(_selectedDrive.DevicePath))
        {
            var res = MessageBox.Show(
                this,
                L10n.T("Msg.RawText", _selectedDrive.DevicePath),
                L10n.T("Msg.RawTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (res != MessageBoxResult.Yes)
                return;

            forceSim = true;
        }

        _runCts = new CancellationTokenSource();
        ElevatePriority();
        RefreshRunButton();

        SetStageVisual(1, 0, L10n.T("Status.Waiting"));
        SetStageVisual(2, 0, L10n.T("Status.Waiting"));
        SetStageVisual(3, 0, L10n.T("Status.Waiting"));
        SetStageVisual(4, 0, L10n.T("Status.Waiting"));
        SetStageVisual(5, 0, L10n.T("Status.Waiting"));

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
            MessageBox.Show(this, ex.Message, L10n.T("Msg.ScanError"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _runCts.Dispose();
            _runCts = null;
            RestorePriority();
            RefreshRunButton();
        }
    }

    private void PriorityCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        _settings.HighPriority = PriorityCheckBox.IsChecked == true;
        PriorityCheckBox.Content = L10n.T("Set.PrioOn");
    }

    private ProcessPriorityClass _previousPriority = ProcessPriorityClass.Normal;

    /// <summary>Boosts to High (never RealTime: it can starve drivers/input on the OS drive).</summary>
    private void ElevatePriority()
    {
        if (!_settings.HighPriority)
            return;
        try
        {
            using var p = Process.GetCurrentProcess();
            _previousPriority = p.PriorityClass;
            if (_previousPriority != ProcessPriorityClass.High)
                p.PriorityClass = ProcessPriorityClass.High;
        }
        catch { /* best-effort: priority boost is optional */ }
    }

    private void RestorePriority()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            if (p.PriorityClass == ProcessPriorityClass.High && _previousPriority != ProcessPriorityClass.High)
                p.PriorityClass = _previousPriority;
        }
        catch { /* best-effort */ }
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
        // Il colore segue l'avanzamento, non il testo (lo stage 3 riporta "Done (...)" / "45% (...)").
        badge.Background = pct >= 100 ? BrushGreen : (pct > 0 ? BrushAmber : BrushUnscanned);
    }

    private static void ApplyVerdictBadge(Border border, TextBlock text, RunVerdict verdict)
    {
        text.Text = L10n.VerdictLabel(verdict);
        switch (verdict)
        {
            case RunVerdict.Fail:
                border.Background = BrushRedPillBg;
                text.Foreground = BrushRedText;
                break;
            case RunVerdict.Warn:
                border.Background = BrushAmberPillBg;
                text.Foreground = BrushAmberText;
                break;
            case RunVerdict.Running:
                border.Background = BrushBluePillBg;
                text.Foreground = BrushBlueText;
                break;
            default:
                border.Background = BrushGreenPillBg;
                text.Foreground = BrushGreenText;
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

    private void SpeedChart_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_currentRun != null)
            RenderSpeedChart(_currentRun);
    }

    private void TempChart_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_currentRun != null)
            RenderTempChart(_currentRun);
    }

    private static double NiceCeiling(double v)
    {
        if (v <= 0) return 1000;
        double exp = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (double s in new[] { 1.0, 2.0, 2.5, 5.0, 10.0 })
            if (s * exp >= v) return s * exp;
        return 10 * exp;
    }

    /// <summary>Speed ratio (0..1) to color: red → amber → green.</summary>
    private static Color SpeedGradientColor(double ratio)
    {
        ratio = Math.Clamp(ratio, 0, 1);
        double r, g, b;
        if (ratio < 0.5)
        {
            double t = ratio / 0.5;
            r = 0xEF + (0xF5 - 0xEF) * t;
            g = 0x44 + (0x9E - 0x44) * t;
            b = 0x44 + (0x0B - 0x44) * t;
        }
        else
        {
            double t = (ratio - 0.5) / 0.5;
            r = 0xF5 + (0x34 - 0xF5) * t;
            g = 0x9E + (0xD3 - 0x9E) * t;
            b = 0x0B + (0x99 - 0x0B) * t;
        }
        return Color.FromRgb((byte)r, (byte)g, (byte)b);
    }

    private void RenderSpeedChart(RunRecord run)
    {
        SpeedChartCanvas.Children.Clear();
        double w = SpeedChartCanvas.ActualWidth;
        double h = SpeedChartCanvas.ActualHeight;
        if (w < 40 || h < 30) return;

        const double padTop = 14, padBottom = 10;
        double Y(double mbps, double ceil) => (h - padBottom) - (Math.Max(0, mbps) / ceil) * ((h - padBottom) - padTop);

        var hist = run.SpeedHistory;
        double peak = hist.Count > 0 ? hist.Max(s => s.Mbps) : 0;
        peak = Math.Max(peak, Math.Max(run.AvgSpeedMbps, run.LiveSpeedMbps));
        double ceil = NiceCeiling(peak);

        // Gridlines + Y labels (GB/s)
        for (int g = 0; g <= 4; g++)
        {
            double y = (h - padBottom) - ((h - padBottom) - padTop) * g / 4.0;
            SpeedChartCanvas.Children.Add(new Line
            {
                X1 = 0, X2 = w, Y1 = y, Y2 = y,
                Stroke = BrushBorderSubtle, StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 4, 4 }
            });
            var lbl = CreateMonoText($"{ceil * g / 4.0 / 1000.0:0.0}", BrushTextMuted, 10);
            SpeedChartCanvas.Children.Add(lbl);
            Canvas.SetLeft(lbl, 4);
            Canvas.SetTop(lbl, Math.Clamp(y - 14, 0, h - 14));
        }

        if (hist.Count == 0)
        {
            var empty = CreateMonoText(L10n.T("Hero.Waiting"), BrushTextMuted, 12);
            SpeedChartCanvas.Children.Add(empty);
            Canvas.SetLeft(empty, Math.Max(0, w / 2 - 105));
            Canvas.SetTop(empty, h / 2 - 9);
        }
        else
        {
            int n = hist.Count;
            int stride = Math.Max(1, n / Math.Max(1, (int)w));
            var pts = new PointCollection();
            var vals = new List<double>();
            for (int i = 0; i < n; i += stride)
            {
                pts.Add(new Point(n > 1 ? (double)i / (n - 1) * w : w, Y(hist[i].Mbps, ceil)));
                vals.Add(hist[i].Mbps);
            }
            if (n > 1 && (n - 1) % stride != 0)
            {
                pts.Add(new Point(w, Y(hist[n - 1].Mbps, ceil)));
                vals.Add(hist[n - 1].Mbps);
            }

            var area = new Polygon
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x14, 0x10, 0xB9, 0x81)),
                Points = new PointCollection { new Point(0, h - padBottom) }
            };
            foreach (var p in pts) area.Points.Add(p);
            area.Points.Add(new Point(w, h - padBottom));
            SpeedChartCanvas.Children.Add(area);

            // Speed-graded line: green near the peak, amber mid, red on collapses.
            double refMax = Math.Max(vals.Count > 0 ? vals.Max() : 0, run.PeakSpeedMbps);
            if (refMax <= 0) refMax = 1;
            for (int i = 1; i < pts.Count; i++)
            {
                SpeedChartCanvas.Children.Add(new Line
                {
                    X1 = pts[i - 1].X, Y1 = pts[i - 1].Y,
                    X2 = pts[i].X, Y2 = pts[i].Y,
                    Stroke = new SolidColorBrush(SpeedGradientColor(vals[i] / refMax)),
                    StrokeThickness = 2.5,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
            }

            // Event markers: amber = slow/leakage dip, red = URE collapse
            foreach (var m in run.SpeedEventMarks)
            {
                if (m.SampleIndex < 0 || m.SampleIndex >= n) continue;
                double x = n > 1 ? (double)m.SampleIndex / (n - 1) * w : w;
                SpeedChartCanvas.Children.Add(new Line
                {
                    X1 = x, X2 = x, Y1 = padTop, Y2 = h - padBottom,
                    Stroke = m.IsBad ? BrushRed : BrushAmber,
                    StrokeThickness = 1.5, Opacity = 0.9
                });
            }

            var last = pts[^1];
            var dot = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(SpeedGradientColor(vals[^1] / refMax)) };
            SpeedChartCanvas.Children.Add(dot);
            Canvas.SetLeft(dot, Math.Clamp(last.X - 3.5, 0, w - 7));
            Canvas.SetTop(dot, Math.Clamp(last.Y - 3.5, 0, h - 7));
        }

        // Hero numbers: average big, instantaneous small
        if (run.AvgSpeedMbps > 0)
            SpeedHeroValueText.Text = (run.AvgSpeedMbps / 1000.0).ToString("0.00", CultureInfo.InvariantCulture);
        else if (hist.Count > 0)
            SpeedHeroValueText.Text = (hist[^1].Mbps / 1000.0).ToString("0.00", CultureInfo.InvariantCulture);
        else if (run.LiveSpeedMbps > 0)
            SpeedHeroValueText.Text = (run.LiveSpeedMbps / 1000.0).ToString("0.00", CultureInfo.InvariantCulture);
        else
            SpeedHeroValueText.Text = "—";
        SpeedLiveUnitText.Text = L10n.T("Hero.AvgUnit");
        double liveMbps = hist.Count > 0 ? hist[^1].Mbps : run.LiveSpeedMbps;
        SpeedHeroAvgText.Text = liveMbps > 0
            ? L10n.T("Hero.Live", (liveMbps / 1000.0).ToString("0.00", CultureInfo.InvariantCulture), hist.Count)
            : L10n.T("Hero.LiveEmpty");
        if (hist.Count > 0)
        {
            double min = hist.Min(s => s.Mbps), max = hist.Max(s => s.Mbps);
            double peakMbps = run.PeakSpeedMbps > 0 ? run.PeakSpeedMbps : max;
            SpeedHeroMinMaxText.Text = L10n.T("Hero.MinMax",
                (min / 1000.0).ToString("0.00", CultureInfo.InvariantCulture),
                (max / 1000.0).ToString("0.00", CultureInfo.InvariantCulture),
                (peakMbps / 1000.0).ToString("0.00", CultureInfo.InvariantCulture));
        }
        else
            SpeedHeroMinMaxText.Text = L10n.T("Hero.MinMaxEmpty");
    }

    private void RenderTempChart(RunRecord run)
    {
        TempChartCanvas.Children.Clear();
        double w = TempChartCanvas.ActualWidth;
        double h = TempChartCanvas.ActualHeight;
        if (w < 40 || h < 30) return;

        const double padTop = 12, padBottom = 10;
        var hist = run.TempHistory;
        int liveC = run.LiveTemperatureC > 0
            ? run.LiveTemperatureC
            : (hist.Count > 0 ? hist[^1].Celsius : run.PeakTemperatureC);

        double lo = hist.Count > 0 ? hist.Min(s => (double)s.Celsius) : liveC;
        double hi = hist.Count > 0 ? hist.Max(s => (double)s.Celsius) : liveC;
        lo = Math.Min(lo, Math.Min(liveC, run.PeakTemperatureC)) - 2;
        hi = Math.Max(hi, Math.Max(liveC, run.PeakTemperatureC)) + 2;
        // Keep the 72 °C pause threshold visible so cool-downs are readable.
        hi = Math.Max(hi, 74);
        lo = Math.Min(lo, 30);
        if (hi - lo < 10) hi = lo + 10;
        double Y(double c) => (h - padBottom) - ((c - lo) / (hi - lo)) * ((h - padBottom) - padTop);

        // Gridlines + Y labels (°C)
        for (int g = 0; g <= 3; g++)
        {
            double c = lo + (hi - lo) * g / 3.0;
            double y = Y(c);
            TempChartCanvas.Children.Add(new Line
            {
                X1 = 0, X2 = w, Y1 = y, Y2 = y,
                Stroke = BrushBorderSubtle, StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 4, 4 }
            });
            var lbl = CreateMonoText($"{c:0}°", BrushTextMuted, 10);
            TempChartCanvas.Children.Add(lbl);
            Canvas.SetLeft(lbl, 4);
            Canvas.SetTop(lbl, Math.Clamp(y - 14, 0, h - 14));
        }

        if (hist.Count == 0)
        {
            var empty = CreateMonoText(L10n.T("Hero.Waiting"), BrushTextMuted, 12);
            TempChartCanvas.Children.Add(empty);
            Canvas.SetLeft(empty, Math.Max(0, w / 2 - 105));
            Canvas.SetTop(empty, h / 2 - 9);
        }
        else
        {
            // Threshold: pause ≥ 72 °C (red dashed), resume ≤ 58 °C (amber dashed).
            if (72 >= lo && 72 <= hi)
            {
                double y72 = Y(72);
                TempChartCanvas.Children.Add(new Line
                {
                    X1 = 0, X2 = w, Y1 = y72, Y2 = y72,
                    Stroke = BrushRed, StrokeThickness = 1.2, Opacity = 0.85,
                    StrokeDashArray = new DoubleCollection { 6, 4 }
                });
                var t72 = CreateMonoText("72° pause", BrushRedText, 10);
                TempChartCanvas.Children.Add(t72);
                Canvas.SetLeft(t72, Math.Max(0, w - 62));
                Canvas.SetTop(t72, Math.Clamp(y72 - 14, 0, h - 14));
            }
            if (58 >= lo && 58 <= hi)
            {
                double y58 = Y(58);
                TempChartCanvas.Children.Add(new Line
                {
                    X1 = 0, X2 = w, Y1 = y58, Y2 = y58,
                    Stroke = BrushAmber, StrokeThickness = 1, Opacity = 0.6,
                    StrokeDashArray = new DoubleCollection { 4, 4 }
                });
            }

            int n = hist.Count;
            int stride = Math.Max(1, n / Math.Max(1, (int)w));
            var pts = new PointCollection();
            for (int i = 0; i < n; i += stride)
                pts.Add(new Point(n > 1 ? (double)i / (n - 1) * w : w, Y(hist[i].Celsius)));
            if (n > 1 && (n - 1) % stride != 0)
                pts.Add(new Point(w, Y(hist[n - 1].Celsius)));

            var area = new Polygon
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x14, 0xF5, 0x9E, 0x0B)),
                Points = new PointCollection { new Point(0, h - padBottom) }
            };
            foreach (var p in pts) area.Points.Add(p);
            area.Points.Add(new Point(w, h - padBottom));
            TempChartCanvas.Children.Add(area);

            TempChartCanvas.Children.Add(new Polyline
            {
                Points = pts,
                Stroke = BrushAmberText,
                StrokeThickness = 2,
                StrokeLineJoin = PenLineJoin.Round
            });

            var last = pts[^1];
            var dot = new Ellipse { Width = 7, Height = 7, Fill = BrushAmberText };
            TempChartCanvas.Children.Add(dot);
            Canvas.SetLeft(dot, Math.Clamp(last.X - 3.5, 0, w - 7));
            Canvas.SetTop(dot, Math.Clamp(last.Y - 3.5, 0, h - 7));
        }

        // Hero numbers
        TempHeroValueText.Text = liveC > 0 ? $"{liveC}" : "—";
        TempHeroPeakText.Text = run.PeakTemperatureC > 0
            ? L10n.T("Hero.TempPeak", run.PeakTemperatureC, hist.Count)
            : L10n.T("Hero.TempPeakEmpty");
        if (hist.Count > 0)
        {
            int min = hist.Min(s => s.Celsius), max = hist.Max(s => s.Celsius);
            TempHeroMinMaxText.Text = L10n.T("Hero.TempMinMax", min, max);
        }
        else
            TempHeroMinMaxText.Text = L10n.T("Hero.MinMaxEmpty");
    }

    private void UpdateSmartDiffSummary(RunRecord run)
    {
        var changes = run.SmartDiff.Where(r => r.Delta != 0).ToList();
        if (changes.Count == 0)
        {
            SmartDiffSummaryText.Text = L10n.T("Smart.NoChanges");
            return;
        }

        var top = changes
            .OrderByDescending(r => Math.Abs(r.Delta))
            .Take(2)
            .Select(r => $"{r.Metric.Split('/')[0].Trim()} {r.DeltaFormatted}");
        SmartDiffSummaryText.Text = changes.Count == 1
            ? L10n.T("Smart.Changes1", string.Join(", ", top))
            : L10n.T("Smart.ChangesN", changes.Count, string.Join(", ", top));
    }

    private void ToggleSmartDiff_Click(object sender, RoutedEventArgs e)
    {
        _smartDiffExpanded = !_smartDiffExpanded;
        SmartDiffFullContainer.Visibility = _smartDiffExpanded ? Visibility.Visible : Visibility.Collapsed;
        SmartDiffToggleBtn.Content = L10n.T(_smartDiffExpanded ? "Detail.Hide" : "Detail.Show");
    }

    private void ToggleSurface_Click(object sender, RoutedEventArgs e)
    {
        bool visible = SurfaceDetailBox.Visibility == Visibility.Visible;
        SurfaceDetailBox.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        ToggleSurfaceBtn.Content = L10n.T(visible ? "Run.ShowMap" : "Run.HideMap");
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

        RefreshSurfaceButtons();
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

    // ===================== Language =====================

    private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingLanguage || LanguageComboBox.SelectedIndex < 0)
            return;
        L10n.SetLanguage((AppLanguage)LanguageComboBox.SelectedIndex);
        ApplyLanguage();
    }

    private void RefreshRunButton()
    {
        bool running = _runCts != null;
        RunCheckBtn.Content = L10n.T(running ? "Run.Stop" : "Run.Go");
        var style = (Style)FindResource(running ? "DangerRedButton" : "PrimaryGreenButton");
        if (!ReferenceEquals(RunCheckBtn.Style, style))
            RunCheckBtn.Style = style;
    }

    private static string LocalizeStatus(string text)
    {
        var key = L10n.StatusKeyFromText(text);
        return key != null ? L10n.T(key) : text;
    }

    private void ApplyLanguage()
    {
        _applyingLanguage = true;
        LanguageComboBox.SelectedIndex = (int)L10n.Current;
        _applyingLanguage = false;

        // Sidebar + topbar
        NavDashboardBtn.Content = L10n.T("Menu.GoDashboard");
        NavDetailBtn.Content = L10n.T("Menu.GoDetail");
        NavSettingsBtn.Content = L10n.T("Menu.GoSettings");
        NavAuditBtn.Content = L10n.T("Menu.GoAudit");
        SideEnforcedText.Text = L10n.T("Side.Enforced");
        TopReadOnlyText.Text = L10n.T("Top.ReadOnly");

        // Menu
        MenuFileItem.Header = L10n.T("Menu.File");
        MenuExportJsonItem.Header = L10n.T("Menu.ExportJson");
        MenuExportCsvItem.Header = L10n.T("Menu.ExportCsv");
        MenuExportTxtItem.Header = L10n.T("Menu.ExportTxt");
        MenuOpenRunsItem.Header = L10n.T("Menu.OpenRuns");
        MenuExitItem.Header = L10n.T("Menu.Exit");
        MenuViewItem.Header = L10n.T("Menu.View");
        MenuGoDashboardItem.Header = L10n.T("Menu.GoDashboard");
        MenuGoDetailItem.Header = L10n.T("Menu.GoDetail");
        MenuGoSettingsItem.Header = L10n.T("Menu.GoSettings");
        MenuGoAuditItem.Header = L10n.T("Menu.GoAudit");
        MenuRescanItem.Header = L10n.T("Menu.Rescan");
        MenuToggleMapItem.Header = L10n.T("Menu.ToggleMap");
        MenuToggleSmartItem.Header = L10n.T("Menu.ToggleSmart");
        MenuRunItem.Header = L10n.T("Menu.Run");
        MenuRunCheckItem.Header = L10n.T("Menu.RunCheck");
        MenuStopItem.Header = L10n.T("Menu.Stop");
        MenuSurfaceItem.Header = L10n.T("Menu.Surface");
        MenuOptionsItem.Header = L10n.T("Menu.Options");
        MenuChunkItem.Header = L10n.T("Menu.Chunk");
        MenuThermalItem.Header = L10n.T("Menu.Thermal");
        MenuLanguageItem.Header = L10n.T("Menu.Language");
        MenuHelpItem.Header = L10n.T("Menu.Help");
        MenuAboutItem.Header = L10n.T("Menu.About");
        MenuGuaranteesItem.Header = L10n.T("Menu.Guarantees");
        MenuRequirementsItem.Header = L10n.T("Menu.Requirements");

        // Detail statics
        BackToDashboardText.Text = L10n.T("Detail.Back");
        LatestRunTitleText.Text = L10n.T("Detail.Latest");
        SmartDiffToggleBtn.Content = L10n.T(_smartDiffExpanded ? "Detail.Hide" : "Detail.Show");
        LogPageTitleText.Text = L10n.T("Detail.LogPage");
        SmartColMetricText.Text = L10n.T("Detail.Metric");
        SmartColBeforeText.Text = L10n.T("Detail.Before");
        SmartColAfterText.Text = L10n.T("Detail.After");
        StageTimelineTitleText.Text = L10n.T("Detail.Timeline");
        St1TitleText.Text = L10n.T("Stage.S1");
        St2TitleText.Text = L10n.T("Stage.S2");
        St2SubText.Text = _selectedDrive.Kind == DriveKind.Ata ? L10n.T("Stage.S2subAta") : L10n.T("Stage.S2sub");
        St3TitleText.Text = L10n.T("Stage.S3");
        St3SubText.Text = L10n.T("Stage.S3sub");
        St4TitleText.Text = L10n.T("Stage.S4");
        St5TitleText.Text = L10n.T("Stage.S5");
        SpeedNoteText.Text = L10n.T("Hero.SpeedNote");
        TempNoteText.Text = L10n.T("Hero.TempNote", _settings.ThermalPauseCelsius, _settings.ThermalResumeCelsius);
        SurfaceMapTitleText.Text = L10n.T("Map.Title");
        CellHoverInfoText.Text = L10n.T("Map.Hover");
        ForTitleText.Text = L10n.T("For.Title");
        ForSubText.Text = L10n.T("For.Sub");
        ForLbaText.Text = L10n.T("For.Lba");
        ForScanText.Text = L10n.T("For.Scan");
        ForPassesText.Text = L10n.T("For.Passes");
        ForEccText.Text = L10n.T("For.Ecc");
        ForAgeText.Text = L10n.T("For.Age");
        ForDiagText.Text = L10n.T("For.Diag");
        RunHistoryTitleText.Text = L10n.T("Detail.History");

        // Buttons (state-dependent)
        RefreshRunButton();
        ToggleSurfaceBtn.Content = L10n.T(SurfaceDetailBox.Visibility == Visibility.Visible ? "Run.HideMap" : "Run.ShowMap");
        RefreshSurfaceButtons();

        // Dashboard / settings / audit statics
        DashTitleText.Text = L10n.T("Dash.Title");
        DashSubText.Text = L10n.T("Dash.Sub");
        SetTitleText.Text = L10n.T("Set.Title");
        SetSubText.Text = L10n.T("Set.Sub");
        SetLockTitleText.Text = L10n.T("Set.LockT");
        SetLockDescText.Text = L10n.T("Set.LockD");
        SetLockBadgeText.Text = L10n.T("Set.LockBadge");
        SetDstTitleText.Text = L10n.T("Set.DstT");
        SetDstDescText.Text = L10n.T("Set.DstD");
        SetDstValueText.Text = L10n.T("Set.DstV");
        SetCovTitleText.Text = L10n.T("Set.CovT");
        SetCovDescText.Text = L10n.T("Set.CovD");
        SetForTitleText.Text = L10n.T("Set.ForT");
        SetForDescText.Text = L10n.T("Set.ForD");
        SetForValueText.Text = L10n.T("Set.ForV");
        SetLangTitleText.Text = L10n.T("Set.LangT");
        SetLangDescText.Text = L10n.T("Set.LangD");
        SetThermalTitleText.Text = L10n.T("Set.ThermalT");
        SetThermalDescText.Text = L10n.T("Set.ThermalD", _settings.ThermalPauseCelsius);
        SetThermalValueText.Text = L10n.T("Set.ThermalV", _settings.ThermalPauseCelsius, _settings.ThermalResumeCelsius);
        SetPrioTitleText.Text = L10n.T("Set.PrioT");
        SetPrioDescText.Text = L10n.T("Set.PrioD");
        PriorityCheckBox.Content = L10n.T("Set.PrioOn");
        PriorityCheckBox.IsChecked = _settings.HighPriority;
        AuditTitleText.Text = L10n.T("Audit.Title");
        AuditSubText.Text = L10n.T("Audit.Sub");
        AuditTimeText.Text = L10n.T("Audit.Time");
        AuditSerialText.Text = L10n.T("Audit.Serial");
        AuditOpText.Text = L10n.T("Audit.Op");
        AuditVerdictText.Text = L10n.T("Audit.Verdict");

        // Stage status labels (keep live progress text untouched)
        St1StatusText.Text = LocalizeStatus(St1StatusText.Text);
        St2StatusText.Text = LocalizeStatus(St2StatusText.Text);
        St3StatusText.Text = LocalizeStatus(St3StatusText.Text);
        St4StatusText.Text = LocalizeStatus(St4StatusText.Text);
        St5StatusText.Text = LocalizeStatus(St5StatusText.Text);

        UpdateMenuChecks();
        RenderDashboard();
        RenderDetailView(_currentRun);
        RenderAuditView();
    }

    private void UpdateMenuChecks()
    {
        MenuSurface25Item.IsChecked = _settings.SurfaceScanPercent == 25;
        MenuSurface50Item.IsChecked = _settings.SurfaceScanPercent == 50;
        MenuSurface75Item.IsChecked = _settings.SurfaceScanPercent == 75;
        MenuSurface100Item.IsChecked = _settings.SurfaceScanPercent == 100;
        MenuChunk1MItem.IsChecked = _settings.ChunkSizeKb == 1024;
        MenuChunk4MItem.IsChecked = _settings.ChunkSizeKb == 4096;
        MenuThermal65Item.IsChecked = _settings.ThermalPauseCelsius == 65;
        MenuThermal72Item.IsChecked = _settings.ThermalPauseCelsius == 72;
        MenuThermal80Item.IsChecked = _settings.ThermalPauseCelsius == 80;
        MenuLangEnItem.IsChecked = L10n.Current == AppLanguage.English;
        MenuLangFrItem.IsChecked = L10n.Current == AppLanguage.French;
        MenuLangItItem.IsChecked = L10n.Current == AppLanguage.Italian;
        MenuLangDeItem.IsChecked = L10n.Current == AppLanguage.German;
        MenuLangEsItem.IsChecked = L10n.Current == AppLanguage.Spanish;
    }

    private void RefreshSurfaceButtons()
    {
        ScanPercentBtn.Content = L10n.T("Set.SurfaceBtn", _settings.SurfaceScanPercent);
        SettingsScanPercentBtn.Content = _settings.SurfaceScanPercent == 100
            ? L10n.T("Set.CovFull")
            : L10n.T("Set.CovPartial", _settings.SurfaceScanPercent);
        if (_currentRun != null)
            _currentRun.SurfaceScanPercent = _settings.SurfaceScanPercent;
    }

    // ===================== Menu actions =====================

    private void MenuGoDashboard_Click(object sender, RoutedEventArgs e) => SwitchToView("dashboard");
    private void MenuGoDetail_Click(object sender, RoutedEventArgs e) => SwitchToView("detail");
    private void MenuGoSettings_Click(object sender, RoutedEventArgs e) => SwitchToView("settings");
    private void MenuGoAudit_Click(object sender, RoutedEventArgs e) => SwitchToView("audit");

    private void MenuRescan_Click(object sender, RoutedEventArgs e) => RescanDrives();
    private void MenuToggleMap_Click(object sender, RoutedEventArgs e) => ToggleSurface_Click(sender, e);
    private void MenuToggleSmart_Click(object sender, RoutedEventArgs e) => ToggleSmartDiff_Click(sender, e);

    private void MenuRunCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_runCts == null)
            RunCheck_Click(sender, e);
    }

    private void MenuStop_Click(object sender, RoutedEventArgs e) => _runCts?.Cancel();

    private void MenuSurface_Click(object sender, RoutedEventArgs e)
    {
        if (sender == MenuSurface25Item) _settings.SurfaceScanPercent = 25;
        else if (sender == MenuSurface50Item) _settings.SurfaceScanPercent = 50;
        else if (sender == MenuSurface75Item) _settings.SurfaceScanPercent = 75;
        else _settings.SurfaceScanPercent = 100;
        RefreshSurfaceButtons();
        UpdateMenuChecks();
        RenderDetailView(_currentRun);
    }

    private void MenuChunk_Click(object sender, RoutedEventArgs e)
    {
        _settings.ChunkSizeKb = sender == MenuChunk4MItem ? 4096 : 1024;
        UpdateMenuChecks();
    }

    private void MenuThermal_Click(object sender, RoutedEventArgs e)
    {
        if (sender == MenuThermal65Item) (_settings.ThermalPauseCelsius, _settings.ThermalResumeCelsius) = (65, 50);
        else if (sender == MenuThermal80Item) (_settings.ThermalPauseCelsius, _settings.ThermalResumeCelsius) = (80, 65);
        else (_settings.ThermalPauseCelsius, _settings.ThermalResumeCelsius) = (72, 58);
        SetThermalDescText.Text = L10n.T("Set.ThermalD", _settings.ThermalPauseCelsius);
        SetThermalValueText.Text = L10n.T("Set.ThermalV", _settings.ThermalPauseCelsius, _settings.ThermalResumeCelsius);
        TempNoteText.Text = L10n.T("Hero.TempNote", _settings.ThermalPauseCelsius, _settings.ThermalResumeCelsius);
        UpdateMenuChecks();
    }

    private void MenuLanguage_Click(object sender, RoutedEventArgs e)
    {
        AppLanguage lang = sender switch
        {
            var mi when mi == MenuLangFrItem => AppLanguage.French,
            var mi when mi == MenuLangItItem => AppLanguage.Italian,
            var mi when mi == MenuLangDeItem => AppLanguage.German,
            var mi when mi == MenuLangEsItem => AppLanguage.Spanish,
            _ => AppLanguage.English,
        };
        if (lang != L10n.Current)
        {
            L10n.SetLanguage(lang);
            ApplyLanguage();
        }
    }

    private void MenuExit_Click(object sender, RoutedEventArgs e) => Close();

    private void MenuOpenRuns_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start("explorer.exe", RunRepository.RunsFolder); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, L10n.T("Msg.ScanError"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private static readonly JsonSerializerOptions ExportJsonOpts = new() { WriteIndented = true };

    private void MenuExportJson_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json",
            FileName = $"{_currentRun.RunId}.json"
        };
        if (dlg.ShowDialog(this) == true)
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_currentRun, ExportJsonOpts));
    }

    private void MenuExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"{_currentRun.RunId}_forensics.csv"
        };
        if (dlg.ShowDialog(this) != true)
            return;
        var sb = new StringBuilder();
        sb.AppendLine("LBA;OffsetGb;InitialMs;Pass1;Pass2;Pass3;Pass4;Pass5;VerifyMs;RetryMode;WriteAgeDays;Diagnosis");
        foreach (var f in _currentRun.Forensics)
        {
            string passes = string.Join(";", f.CacheFlushedPassesMs.Select(p => p.ToString("0.00", CultureInfo.InvariantCulture)));
            sb.AppendLine(string.Join(";",
                f.Lba,
                f.OffsetGb.ToString("0.00", CultureInfo.InvariantCulture),
                f.IsReadError ? "ERR" : f.InitialScanMs.ToString("0.0", CultureInfo.InvariantCulture),
                passes,
                f.Verify0x0CMs.ToString("0.0", CultureInfo.InvariantCulture),
                $"\"{f.EstimatedRetryMode}\"",
                f.FileLastWriteDays,
                $"\"{f.DiagnosisLabel}\""));
        }
        File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
    }

    private void MenuExportTxt_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "TXT (*.txt)|*.txt",
            FileName = $"{_currentRun.RunId}_report.txt"
        };
        if (dlg.ShowDialog(this) != true)
            return;
        var sb = new StringBuilder();
        sb.AppendLine($"NVMeScan v{AppVersion.Current} — {_currentRun.RunId}");
        sb.AppendLine($"{_currentRun.DeviceModel} · {_selectedDrive.SubtitleText}");
        sb.AppendLine($"Verdict: {_currentRun.Verdict} — {_currentRun.VerdictReason}");
        sb.AppendLine($"Scanned: {_currentRun.ScannedBytes / 1_000_000_000.0:0.0} GB · Avg: {_currentRun.AvgSpeedMbps} MB/s · Max burst: {_currentRun.PeakSpeedMbps} MB/s · Peak temp: {_currentRun.PeakTemperatureC} °C");
        sb.AppendLine();
        sb.AppendLine("SMART diff (Before | After | Delta):");
        foreach (var row in _currentRun.SmartDiff)
            sb.AppendLine($"  {row.Metric}: {row.Before} | {row.After} | {row.DeltaFormatted}");
        sb.AppendLine();
        sb.AppendLine("Forensics (LBA | Initial | 5-pass ms | Retry | Age days | Diagnosis):");
        foreach (var f in _currentRun.Forensics)
            sb.AppendLine($"  {f.Lba} | {(f.IsReadError ? "ERR" : f.InitialScanMs.ToString("0.0"))} | {string.Join("/", f.CacheFlushedPassesMs.Select(p => p.ToString("0.0")))} | {f.EstimatedRetryMode} | {f.FileLastWriteDays} | {f.DiagnosisLabel}");
        if (!string.IsNullOrWhiteSpace(_currentRun.OsDiskEventSummary))
            sb.AppendLine($"\nWindows disk events: {_currentRun.OsDiskEventSummary}");
        File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
    }

    private void MenuAbout_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, L10n.T("Msg.About", AppVersion.Current), L10n.T("Menu.About"), MessageBoxButton.OK, MessageBoxImage.Information);

    private void MenuGuarantees_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, L10n.T("Msg.Guarantees"), L10n.T("Menu.Guarantees"), MessageBoxButton.OK, MessageBoxImage.Information);

    private void MenuRequirements_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, L10n.T("Msg.Requirements"), L10n.T("Menu.Requirements"), MessageBoxButton.OK, MessageBoxImage.Information);

    private void RescanDrives()
    {
        if (_runCts != null)
            return;
        ReloadDrives();
        _currentRun = ScanPipeline.CreatePendingRun(_selectedDrive!);
        for (int s = 1; s <= 5; s++) SetStageVisual(s, 0, L10n.T("Status.Waiting"));
        RenderDashboard();
        RenderDetailView(_currentRun);
        RenderAuditView();
        SwitchToView("dashboard");
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            RescanDrives();
            e.Handled = true;
        }
        else if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control)
        {
            RunCheck_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            MenuExportJson_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _runCts != null)
        {
            _runCts.Cancel();
            e.Handled = true;
        }
    }
}
