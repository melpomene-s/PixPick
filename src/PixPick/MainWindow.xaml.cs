using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using PixPick.Modules.Export;
using PixPick.Modules.FileScan;
using PixPick.Modules.Histogram;
using PixPick.Modules.Imaging;
using PixPick.Modules.Interaction;
using PixPick.Modules.Marking;
using PixPick.Modules.Pipeline;
using PixPick.Modules.Progress;

namespace PixPick;

public partial class MainWindow : Window
{
    private enum UiLanguage
    {
        ZhCn = 0,
        EnUs = 1
    }

    private readonly FileScanner _fileScanner = new();
    private readonly MarkingService _markingService = new();
    private readonly ExportService _exportService = new();
    private readonly HistogramEngine _histogramEngine = new(new LibRawApiHistogramSource());
    private readonly IJpegDecoder _jpegDecoder = new WicJpegDecoder();
    private readonly DispatcherTimer _histogramIdleTimer = new();
    private readonly DispatcherTimer _progressSaveTimer = new();
    private readonly ReviewProgressStore _reviewProgressStore = new();

    private StreamingImagePipeline? _pipeline;
    private ZoomPanEngine? _zoomPan;
    private readonly List<PhotoIndexEntry> _entries = [];

    private BitmapSource? _currentBitmap;
    private CancellationTokenSource? _exportCts;

    private int _currentIndex = -1;
    private DateTime _lastNavigateUtc = DateTime.UtcNow;
    private long _generation;
    private ImageQuality _displayedQuality = ImageQuality.Low;
    private string? _currentFolderPath;
    private bool _progressDirty;
    private bool _isUpdatingProgressBar;
    private UiLanguage _uiLanguage = UiLanguage.ZhCn;

    public MainWindow()
    {
        InitializeComponent();
        TryApplyWindowIcon();

        _histogramEngine.HistogramReady += OnHistogramReady;

        _histogramIdleTimer.Interval = TimeSpan.FromMilliseconds(50);
        _histogramIdleTimer.Tick += HistogramIdleTimerOnTick;
        _progressSaveTimer.Interval = TimeSpan.FromMilliseconds(400);
        _progressSaveTimer.Tick += ProgressSaveTimerOnTick;

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void TryApplyWindowIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "assets", "icon.png");
            if (!File.Exists(iconPath))
            {
                return;
            }

            Icon = new BitmapImage(new Uri(iconPath, UriKind.Absolute));
        }
        catch
        {
            // ignored
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _zoomPan = new ZoomPanEngine(ImageViewport, ViewerImage);
        ApplyUiLanguage();
        ApplyHardwareAcceleration(HardwareAccelCheckBox.IsChecked != false);
        HistogramHintTextBlock.Text = T("停留 50ms 后开始加载", "Histogram starts after 50 ms idle");
        UpdateProgressUi();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _progressSaveTimer.Stop();
        SaveProgressNow();

        _pipeline?.Dispose();
        _histogramEngine.Dispose();
        _markingService.Dispose();

        _exportCts?.Cancel();
        _exportCts?.Dispose();
    }

    private void BrowseSourceButton_OnClick(object sender, RoutedEventArgs e)
    {
        var selected = PickFolder(T("选择包含 JPG + RAW 的目录", "Select source folder (JPG + RAW)"), SourceFolderTextBox.Text);
        if (!string.IsNullOrWhiteSpace(selected))
        {
            SourceFolderTextBox.Text = selected;
            _ = StartScanAsync(selected);
        }
    }

    private void LanguageToggleButton_OnClick(object sender, RoutedEventArgs e)
    {
        _uiLanguage = _uiLanguage == UiLanguage.ZhCn
            ? UiLanguage.EnUs
            : UiLanguage.ZhCn;
        ApplyUiLanguage();
    }

    private async Task StartScanAsync(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            MessageBox.Show(this, T("请选择目录。", "Please select a folder."), T("提示", "Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            ToggleScanUi(false);
            SummaryTextBlock.Text = T("扫描中...", "Scanning...");

            var result = await Task.Run(() => _fileScanner.ScanFolder(folderPath));
            _entries.Clear();
            _entries.AddRange(result.Entries);
            _markingService.ClearStates();
            _currentFolderPath = folderPath;
            _progressDirty = false;

            _pipeline?.Dispose();
            _pipeline = new StreamingImagePipeline(_entries, _jpegDecoder);
            _pipeline.FrameReady += OnPipelineFrameReady;

            SummaryTextBlock.Text = _uiLanguage == UiLanguage.ZhCn
                ? $"扫描完成 | JPG: {result.JpegCount} | RAW: {result.RawCount} | 配对: {result.PairedCount} | 可浏览: {result.Entries.Count}"
                : $"Scan done | JPG: {result.JpegCount} | RAW: {result.RawCount} | Paired: {result.PairedCount} | Browsable: {result.Entries.Count}";

            if (_entries.Count == 0)
            {
                CurrentFileTextBlock.Text = T("未找到 JPG 文件。", "No JPG files found.");
                UpdateProgressUi();
                return;
            }

            var restoredIndex = ApplyProgressSnapshot(_reviewProgressStore.Load(folderPath));
            NavigateTo(restoredIndex, 0);
            UpdateProgressUi();
        }
        catch (Exception ex)
        {
            SummaryTextBlock.Text = T("扫描失败", "Scan failed");
            MessageBox.Show(this, ex.Message, T("错误", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            ToggleScanUi(true);
        }
    }

    private void ToggleScanUi(bool enabled)
    {
        BrowseSourceButton.IsEnabled = enabled;
    }

    private void OnPipelineFrameReady(int index, BitmapSource bitmap, ImageQuality quality)
    {
        if (index != _currentIndex)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (index != _currentIndex)
            {
                return;
            }

            if (quality == ImageQuality.Low)
            {
                if (_displayedQuality == ImageQuality.High)
                {
                    return;
                }

                SetDisplayedBitmap(bitmap, ImageQuality.Low);
            }
            else
            {
                SetDisplayedBitmap(bitmap, ImageQuality.High);
            }

            RequestHistogramAfterIdle();
        }, DispatcherPriority.Render);
    }

    private void SetDisplayedBitmap(BitmapSource bitmap, ImageQuality quality)
    {
        ViewerImage.Source = bitmap;
        _currentBitmap = bitmap;
        _displayedQuality = quality;
        EmptyHintTextBlock.Visibility = Visibility.Collapsed;
    }

    private void NavigateTo(int targetIndex, int direction)
    {
        if (_pipeline is null || _entries.Count == 0)
        {
            return;
        }

        targetIndex = MathCompat.Clamp(targetIndex, 0, _entries.Count - 1);
        var now = DateTime.UtcNow;
        var elapsed = now - _lastNavigateUtc;
        _lastNavigateUtc = now;

        _generation++;
        _currentIndex = targetIndex;
        _currentBitmap = null;
        _displayedQuality = ImageQuality.Low;
        _zoomPan?.Reset();

        var entry = _entries[_currentIndex];
        CurrentFileTextBlock.Text = $"{_currentIndex + 1}/{_entries.Count} | {entry.BaseName}\n{entry.JpegPath}";
        UpdateMarkStateUi();
        UpdateProgressUi();

        ClearHistogramDisplay();
        HistogramHintTextBlock.Text = T("停留 50ms 后开始加载", "Histogram starts after 50 ms idle");

        if (_pipeline.TryGetFrame(_currentIndex, ImageQuality.High, out var frameHigh) && frameHigh is not null)
        {
            SetDisplayedBitmap(frameHigh, ImageQuality.High);
        }
        else if (_pipeline.TryGetFrame(_currentIndex, ImageQuality.Low, out var frameLow) && frameLow is not null)
        {
            SetDisplayedBitmap(frameLow, ImageQuality.Low);
        }
        else
        {
            EmptyHintTextBlock.Visibility = Visibility.Visible;
            EmptyHintTextBlock.Text = T("加载中...", "Loading...");
        }

        _pipeline.NavigateTo(_currentIndex, direction, elapsed);
        RequestHistogramAfterIdle();
        QueueProgressSave();
    }

    private void NavigateRelative(int delta)
    {
        if (_entries.Count == 0)
        {
            return;
        }

        var next = MathCompat.Clamp(_currentIndex + delta, 0, _entries.Count - 1);
        NavigateTo(next, Math.Sign(delta));
    }

    private void ReviewProgressBar_OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_entries.Count == 0 || _isUpdatingProgressBar)
        {
            return;
        }

        var target = MathCompat.Clamp((int)Math.Round(ReviewProgressBar.Value), 1, _entries.Count) - 1;
        if (target == _currentIndex)
        {
            return;
        }

        NavigateTo(target, target >= _currentIndex ? 1 : -1);
    }

    private void SkipCurrentAsRejectAndNext()
    {
        if (_currentIndex < 0 || _currentIndex >= _entries.Count || _entries.Count == 0)
        {
            return;
        }

        var entry = _entries[_currentIndex];
        if (!_markingService.IsReviewed(entry))
        {
            _markingService.SetAutoSkipReject(entry);
            UpdateMarkStateUi();
            UpdateProgressUi();
            QueueProgressSave();
        }

        var next = MathCompat.Clamp(_currentIndex + 1, 0, _entries.Count - 1);
        NavigateTo(next, 1);
    }

    private void NavigateBackAndAdjustProgress()
    {
        if (_entries.Count == 0)
        {
            return;
        }

        var previous = MathCompat.Clamp(_currentIndex - 1, 0, _entries.Count - 1);
        if (previous == _currentIndex)
        {
            return;
        }

        var previousEntry = _entries[previous];
        if (_markingService.UndoAutoSkipReject(previousEntry))
        {
            UpdateProgressUi();
            QueueProgressSave();
        }

        NavigateTo(previous, -1);
    }

    private void PrevButton_OnClick(object sender, RoutedEventArgs e) => NavigateBackAndAdjustProgress();
    private void NextButton_OnClick(object sender, RoutedEventArgs e) => SkipCurrentAsRejectAndNext();

    private void MainWindow_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_entries.Count == 0)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Left: NavigateBackAndAdjustProgress(); e.Handled = true; break;
            case Key.Right: SkipCurrentAsRejectAndNext(); e.Handled = true; break;
            case Key.D1:
            case Key.NumPad1: ApplyRating(1); e.Handled = true; break;
            case Key.D2:
            case Key.NumPad2: ApplyRating(2); e.Handled = true; break;
            case Key.D3:
            case Key.NumPad3: ApplyRating(3); e.Handled = true; break;
            case Key.D4:
            case Key.NumPad4: ApplyRating(4); e.Handled = true; break;
            case Key.D5:
            case Key.NumPad5: ApplyRating(5); e.Handled = true; break;
            case Key.P: ApplyPick(); e.Handled = true; break;
            case Key.X: ApplyReject(); e.Handled = true; break;
        }
    }

    private void Star1Button_OnClick(object sender, RoutedEventArgs e) => ApplyRating(1);
    private void Star2Button_OnClick(object sender, RoutedEventArgs e) => ApplyRating(2);
    private void Star3Button_OnClick(object sender, RoutedEventArgs e) => ApplyRating(3);
    private void Star4Button_OnClick(object sender, RoutedEventArgs e) => ApplyRating(4);
    private void Star5Button_OnClick(object sender, RoutedEventArgs e) => ApplyRating(5);
    private void PickButton_OnClick(object sender, RoutedEventArgs e) => ApplyPick();
    private void RejectButton_OnClick(object sender, RoutedEventArgs e) => ApplyReject();

    private void ApplyRating(int rating)
    {
        if (_currentIndex < 0 || _currentIndex >= _entries.Count) return;
        var entry = _entries[_currentIndex];
        _markingService.SetRating(entry, rating);
        UpdateMarkStateUi();
        UpdateProgressUi();
        QueueProgressSave();
        NavigateRelative(1);
    }

    private void ApplyPick()
    {
        if (_currentIndex < 0 || _currentIndex >= _entries.Count) return;
        var entry = _entries[_currentIndex];
        _markingService.SetPick(entry);
        UpdateMarkStateUi();
        UpdateProgressUi();
        QueueProgressSave();
        NavigateRelative(1);
    }

    private void ApplyReject()
    {
        if (_currentIndex < 0 || _currentIndex >= _entries.Count) return;
        var entry = _entries[_currentIndex];
        _markingService.SetReject(entry);
        UpdateMarkStateUi();
        UpdateProgressUi();
        QueueProgressSave();
        NavigateRelative(1);
    }

    private void UpdateMarkStateUi()
    {
        if (_currentIndex < 0 || _currentIndex >= _entries.Count)
        {
            MarkStateTextBlock.Text = T("当前标记：-", "Current mark: -");
            return;
        }

        var state = _markingService.GetState(_entries[_currentIndex]);
        var rating = state.Rating?.ToString() ?? "-";
        var reject = state.Rejected
            ? T("废片", "Rejected")
            : T("正常", "Normal");
        var pick = state.IsPick
            ? T("选中", "Picked")
            : T("未选中", "Not picked");
        MarkStateTextBlock.Text = _uiLanguage == UiLanguage.ZhCn
            ? $"当前标记：评分={rating} | {pick} | {reject}"
            : $"Current mark: Rating={rating} | {pick} | {reject}";
    }

    private void RequestHistogramAfterIdle()
    {
        _histogramIdleTimer.Stop();
        _histogramIdleTimer.Start();
    }

    private void HistogramIdleTimerOnTick(object? sender, EventArgs e)
    {
        _histogramIdleTimer.Stop();

        if (_currentBitmap is null || _currentIndex < 0 || _currentIndex >= _entries.Count)
        {
            return;
        }

        HistogramPixelBuffer pixels;
        try
        {
            pixels = HistogramComputer.CapturePixels(_currentBitmap);
        }
        catch
        {
            return;
        }

        _histogramEngine.Request(new HistogramRequest
        {
            Index = _currentIndex,
            Generation = _generation,
            Entry = _entries[_currentIndex],
            JpegPixels = pixels
        });
    }

    private void OnHistogramReady(HistogramResult result)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (result.Index != _currentIndex || result.Generation != _generation)
            {
                return;
            }

            DrawHistogram(result.JpegHistogram, JpegPath);

            if (!string.IsNullOrWhiteSpace(_entries[_currentIndex].RawPath))
            {
                switch (result.RawStatus)
                {
                    case RawHistogramStatus.Loading:
                        ClearPath(RawPath);
                        HistogramHintTextBlock.Text = T("JPG 已加载，RAW 直方图加载中...", "JPG ready, RAW histogram loading...");
                        break;
                    case RawHistogramStatus.Ready:
                        if (result.RawHistogram is not null)
                        {
                            DrawHistogram(result.RawHistogram, RawPath);
                            HistogramHintTextBlock.Text = T("JPG + RAW 直方图已加载", "JPG + RAW histograms loaded");
                        }
                        else
                        {
                            ClearPath(RawPath);
                            HistogramHintTextBlock.Text = T("JPG 已加载，RAW 直方图加载异常", "JPG ready, RAW histogram failed");
                        }
                        break;
                    case RawHistogramStatus.Failed:
                        ClearPath(RawPath);
                        HistogramHintTextBlock.Text = T("JPG 已加载，RAW 预览直方图失败", "JPG ready, RAW preview histogram failed");
                        break;
                    default:
                        ClearPath(RawPath);
                        HistogramHintTextBlock.Text = T("JPG 已加载", "JPG loaded");
                        break;
                }
            }
            else
            {
                ClearPath(RawPath);
                HistogramHintTextBlock.Text = T("仅 JPG（当前无 RAW 配对）", "JPG only (no RAW pair)");
            }
        }, DispatcherPriority.Background);
    }

    private static void DrawHistogram(HistogramData histogram, System.Windows.Shapes.Path path)
    {
        path.Data = BuildBarGeometry(histogram.Luma);
    }

    private static Geometry BuildBarGeometry(IReadOnlyList<int> values)
    {
        const double width = 320;
        const double height = 100;
        var step = width / 256.0;
        var barWidth = Math.Max(1.0, step * 0.9);

        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();

        for (var i = 0; i < values.Count; i++)
        {
            var x = i * step;
            var normalized = MathCompat.Clamp(values[i], 0, 100) / 100.0;
            var barHeight = Math.Max(1.0, normalized * height);
            var top = height - barHeight;
            var right = Math.Min(width, x + barWidth);

            ctx.BeginFigure(new Point(x, height), true, true);
            ctx.LineTo(new Point(x, top), true, false);
            ctx.LineTo(new Point(right, top), true, false);
            ctx.LineTo(new Point(right, height), true, false);
        }

        geometry.Freeze();
        return geometry;
    }

    private void ClearHistogramDisplay()
    {
        ClearPath(JpegPath);
        ClearPath(RawPath);
    }

    private static void ClearPath(System.Windows.Shapes.Path path)
    {
        path.Data = Geometry.Empty;
    }

    private void BrowseExportButton_OnClick(object sender, RoutedEventArgs e)
    {
        var selected = PickFolder(T("选择导出目录", "Select export folder"), ExportFolderTextBox.Text);
        if (!string.IsNullOrWhiteSpace(selected))
        {
            ExportFolderTextBox.Text = selected;
        }
    }

    private static string? PickFolder(string description, string? initialPath)
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = description,
            ShowNewFolderButton = true
        };

        if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
        {
            dialog.SelectedPath = initialPath;
        }

        return dialog.ShowDialog() == Forms.DialogResult.OK
            ? dialog.SelectedPath
            : null;
    }

    private async void ExportButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_entries.Count == 0)
        {
            MessageBox.Show(this, T("没有可导出的索引项。", "No entries available for export."), T("提示", "Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var minRatingItem = MinRatingComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem;
        var minRating = int.Parse(minRatingItem?.Content?.ToString() ?? "3");
        var move = MoveModeRadio.IsChecked == true;
        var output = ExportFolderTextBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(output))
        {
            var baseFolder = SourceFolderTextBox.Text.Trim();
            output = Path.Combine(baseFolder, $"Export_{DateTime.Now:yyyyMMdd_HHmmss}");
            ExportFolderTextBox.Text = output;
        }

        try
        {
            ExportButton.IsEnabled = false;
            _exportCts?.Cancel();
            _exportCts?.Dispose();
            _exportCts = new CancellationTokenSource();

            var result = await _exportService.ExportAsync(
                _entries,
                entry => _markingService.GetState(entry),
                minRating,
                move,
                output,
                _exportCts.Token);

            var message = _uiLanguage == UiLanguage.ZhCn
                ? $"导出完成：{result.ExportedCount} 张\n目录：{result.OutputDirectory}"
                : $"Export finished: {result.ExportedCount} photos\nFolder: {result.OutputDirectory}";
            MessageBox.Show(this, message, T("完成", "Done"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, T("导出失败", "Export failed"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            ExportButton.IsEnabled = true;
        }
    }

    private void HardwareAccel_OnChanged(object sender, RoutedEventArgs e)
    {
        ApplyHardwareAcceleration(HardwareAccelCheckBox.IsChecked != false);
    }

    // WPF 的硬件加速是否真正生效，需要同时满足：
    // 1) 进程渲染模式不是强制软件；2) 显卡 Render Tier > 0。
    private void ApplyHardwareAcceleration(bool enabled)
    {
        RenderOptions.ProcessRenderMode = enabled
            ? System.Windows.Interop.RenderMode.Default
            : System.Windows.Interop.RenderMode.SoftwareOnly;
        ViewerImage.CacheMode = null;
        UpdateRenderStatusUi(enabled);
    }

    private void UpdateRenderStatusUi(bool requestedHardware)
    {
        var tier = RenderCapability.Tier >> 16;
        var softwareOnly = RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly;
        var hardwareEffective = requestedHardware && !softwareOnly && tier > 0;
        RenderStatusTextBlock.Text = _uiLanguage == UiLanguage.ZhCn
            ? $"渲染状态：{(hardwareEffective ? "硬件加速有效" : "软件渲染")} | Tier {tier} | 请求={(requestedHardware ? "硬件" : "软件")}"
            : $"Render: {(hardwareEffective ? "Hardware active" : "Software")} | Tier {tier} | Requested={(requestedHardware ? "Hardware" : "Software")}";
    }

    private void ApplyUiLanguage()
    {
        BrowseSourceButton.Content = T("选择目录", "Browse");
        MinRatingTextBlock.Text = T("最低星级", "Min stars");
        CopyModeRadio.Content = T("复制", "Copy");
        MoveModeRadio.Content = T("移动", "Move");
        BrowseExportButton.Content = T("选择", "Browse");
        ExportButton.Content = T("按评分导出", "Export by rating");
        LanguageToggleButton.Content = _uiLanguage == UiLanguage.ZhCn ? "English" : "中文";

        PrevButton.Content = T("上一张", "Prev");
        NextButton.Content = T("下一张", "Next");
        RatingLabelTextBlock.Text = T("评分", "Rating");
        PickButton.Content = T("选中 (P)", "Pick (P)");
        RejectButton.Content = T("废片 (X)", "Reject (X)");

        HardwareAccelCheckBox.Content = T("启用硬件加速（显卡渲染）", "Enable hardware acceleration (GPU)");
        HistogramTitleTextBlock.Text = T("直方图（单通道）", "Histogram (Luma)");
        JpegHistogramTitleTextBlock.Text = "JPG";
        RawHistogramTitleTextBlock.Text = T("RAW 预览", "RAW preview");

        if (_entries.Count == 0)
        {
            SummaryTextBlock.Text = T("等待选择目录", "Waiting for folder");
            EmptyHintTextBlock.Text = T("请选择目录", "Please select a folder");
        }

        UpdateMarkStateUi();
        UpdateProgressUi();
        UpdateRenderStatusUi(HardwareAccelCheckBox.IsChecked != false);
    }

    private string T(string zhCn, string enUs)
    {
        return _uiLanguage == UiLanguage.ZhCn ? zhCn : enUs;
    }

    private int ApplyProgressSnapshot(ReviewProgressSnapshot? snapshot)
    {
        if (snapshot is null || _entries.Count == 0)
        {
            return 0;
        }

        var marksByBaseName = snapshot.Marks
            .Where(item => !string.IsNullOrWhiteSpace(item.BaseName))
            .ToDictionary(item => item.BaseName, StringComparer.OrdinalIgnoreCase);

        foreach (var entry in _entries)
        {
            if (marksByBaseName.TryGetValue(entry.BaseName, out var item))
            {
                _markingService.ApplyLoadedState(entry, item.Rating, item.Rejected, item.AutoRejectedBySkip);
            }
        }

        return MathCompat.Clamp(snapshot.CurrentIndex, 0, _entries.Count - 1);
    }

    private void UpdateProgressUi()
    {
        if (_entries.Count == 0)
        {
            _isUpdatingProgressBar = true;
            ReviewProgressBar.Minimum = 0;
            ReviewProgressBar.Maximum = 1;
            ReviewProgressBar.Value = 0;
            _isUpdatingProgressBar = false;
            ReviewProgressTextBlock.Text = T("筛选进度：0/0", "Review progress: 0/0");
            return;
        }

        var reviewed = 0;
        foreach (var entry in _entries)
        {
            if (_markingService.TryGetState(entry, out var state) &&
                (state.Rejected || state.Rating is not null))
            {
                reviewed++;
            }
        }

        var current = MathCompat.Clamp(_currentIndex + 1, 0, _entries.Count);
        var percent = reviewed * 100.0 / _entries.Count;

        _isUpdatingProgressBar = true;
        ReviewProgressBar.Minimum = 1;
        ReviewProgressBar.Maximum = _entries.Count;
        ReviewProgressBar.Value = MathCompat.Clamp(current, 1, _entries.Count);
        _isUpdatingProgressBar = false;

        ReviewProgressTextBlock.Text = _uiLanguage == UiLanguage.ZhCn
            ? $"筛选进度：{reviewed}/{_entries.Count} ({percent:0.0}%) | 当前位置：{current}/{_entries.Count} | 拖动进度条可跳转"
            : $"Review: {reviewed}/{_entries.Count} ({percent:0.0}%) | Position: {current}/{_entries.Count} | Drag slider to jump";
    }

    private void QueueProgressSave()
    {
        if (string.IsNullOrWhiteSpace(_currentFolderPath) || _entries.Count == 0)
        {
            return;
        }

        _progressDirty = true;
        _progressSaveTimer.Stop();
        _progressSaveTimer.Start();
    }

    private void ProgressSaveTimerOnTick(object? sender, EventArgs e)
    {
        _progressSaveTimer.Stop();
        SaveProgressNow();
    }

    private void SaveProgressNow()
    {
        if (!_progressDirty || string.IsNullOrWhiteSpace(_currentFolderPath) || _entries.Count == 0)
        {
            return;
        }

        _progressDirty = false;
        _reviewProgressStore.Save(
            _currentFolderPath,
            _currentIndex,
            _entries,
            entry => _markingService.TryGetState(entry, out _),
            entry => _markingService.GetState(entry));
    }
}


