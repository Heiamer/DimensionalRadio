using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DimensionalRadio.App.ViewModels;
using DimensionalRadio.Plugins;
using DimensionalRadio.Plugins.Shared;

namespace DimensionalRadio.App.Views;

public partial class NowPlayingView : UserControl
{
    private static readonly IEasingFunction EaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };
    private static readonly IEasingFunction EaseIn = new CubicEase { EasingMode = EasingMode.EaseIn };
    private static readonly SpectrumVisualTheme AreaTheme = new(
        UseMasks: true,
        ShowPeakMarkers: false,
        BarBaseOpacity: 0.72,
        DotOpacity: 0.9,
        UnlitPixelOpacity: 0);

    private const double SpectrumHeightDip = 112;
    private const int SpectrumSensitivityPercent = 100;

    private NowPlayingViewModel? _boundVm;
    private ILyricsShowPanel? _embeddedLyrics;
    private int _viewTransitionSerial;
    private bool _isLyricsVisual;
    private readonly DispatcherTimer _spectrumTimer;
    private SpectrumVisualSet? _visuals;
    private SpectrumBandFollower[] _followers = [];
    private float[] _rawLevels = [];
    private float[] _mirroredLevels = [];
    private float[] _renderLevels = [];
    private double _lastSpectrumWidth;
    private int _rawBandCount;
    private DateTimeOffset _lastTickAt;
    private string _lastHdHintKey = string.Empty;
    private string _lastAnimatedCoverTrackKey = string.Empty;
    private bool _progressSeeking;
    private double _progressFloorFraction;
    private double _progressDragFraction;
    private double _progressDurationSeconds;
    private double _progressFraction;

    public NowPlayingView()
    {
        InitializeComponent();

        _spectrumTimer = new DispatcherTimer { Interval = SpectrumMotion.FrameInterval };
        _spectrumTimer.Tick += OnSpectrumTick;

        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) =>
        {
            UpdateSpectrumRunning();
            ApplyViewMode(animate: false);
        };
        SpectrumCanvas.SizeChanged += OnSpectrumSizeChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        App.ThemeChanged += ApplySpectrumBrush;
        RebuildSpectrumIfNeeded(force: true);
        UpdateSpectrumRunning();
        ApplyViewMode(animate: false);
        FlashHdCoverHintIfNeeded();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        App.ThemeChanged -= ApplySpectrumBrush;
        _spectrumTimer.Stop();
        _viewTransitionSerial++;
        _lastAnimatedCoverTrackKey = string.Empty;
        DisposeEmbeddedLyrics();
        Unhook();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Unhook();
        _boundVm = e.NewValue as NowPlayingViewModel;
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged += OnVmPropertyChanged;
            _boundVm.PanelFrameUpdated += OnPanelFrameUpdated;
            _boundVm.Progress.PropertyChanged += OnProgressChanged;
        }
        ApplySpectrumBrush();
        UpdateSpectrumRunning();
        ApplyViewMode(animate: false);
        RefreshProgressBar();
    }

    private void Unhook()
    {
        if (_boundVm is null) return;
        _boundVm.PropertyChanged -= OnVmPropertyChanged;
        _boundVm.PanelFrameUpdated -= OnPanelFrameUpdated;
        _boundVm.Progress.PropertyChanged -= OnProgressChanged;
        _boundVm = null;
        _progressSeeking = false;
        if (ProgressHit.IsMouseCaptured) ProgressHit.ReleaseMouseCapture();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NowPlayingViewModel.IsLyricsView))
        {
            ApplyViewMode(animate: true);
            return;
        }

        if (e.PropertyName == nameof(NowPlayingViewModel.CoverEnhanced))
        {
            FlashHdCoverHintIfNeeded();
            return;
        }

        if (e.PropertyName != nameof(NowPlayingViewModel.Cover)) return;

        // 切歌首次换封面时柔和淡入；同首歌的高清封面替换直接无感原位替换。
        if (_boundVm is not null && _boundVm.Cover is not null)
        {
            var trackKey = $"{_boundVm.Title}|{_boundVm.Artist}";
            if (!string.Equals(trackKey, _lastAnimatedCoverTrackKey, StringComparison.Ordinal))
            {
                _lastAnimatedCoverTrackKey = trackKey;
                CoverArt.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = EaseOut });
            }
        }
        ApplySpectrumBrush();
        FlashHdCoverHintIfNeeded();
    }

    private void FlashHdCoverHintIfNeeded()
    {
        if (_boundVm is null || !_boundVm.CoverEnhanced)
        {
            HdCoverFlashHint.BeginAnimation(OpacityProperty, null);
            HdCoverFlashHint.Opacity = 0;
            return;
        }

        if (!IsVisible) return;

        var key = $"{_boundVm.Title}|{_boundVm.Artist}";
        if (string.Equals(key, _lastHdHintKey, StringComparison.Ordinal)) return;
        _lastHdHintKey = key;

        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220))) { EasingFunction = EaseOut });
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2400))));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2850))) { EasingFunction = EaseIn });
        HdCoverFlashHint.BeginAnimation(OpacityProperty, anim);
    }

    private void ApplyViewMode(bool animate)
    {
        if (!IsVisible || _boundVm is null)
        {
            _viewTransitionSerial++;
            DisposeEmbeddedLyrics();
            return;
        }

        var toLyrics = _boundVm.IsLyricsView;
        if (toLyrics) EnsureEmbeddedLyrics();

        if (!animate || toLyrics == _isLyricsVisual)
        {
            _viewTransitionSerial++;
            _isLyricsVisual = toLyrics;

            WorkbenchLayer.BeginAnimation(OpacityProperty, null);
            LyricsLayer.BeginAnimation(OpacityProperty, null);
            WorkbenchSlide.BeginAnimation(TranslateTransform.YProperty, null);
            LyricsSlide.BeginAnimation(TranslateTransform.YProperty, null);

            WorkbenchLayer.Visibility = toLyrics ? Visibility.Collapsed : Visibility.Visible;
            WorkbenchLayer.IsHitTestVisible = !toLyrics;
            WorkbenchLayer.Opacity = toLyrics ? 0 : 1;
            WorkbenchSlide.Y = 0;

            LyricsLayer.Visibility = toLyrics ? Visibility.Visible : Visibility.Collapsed;
            LyricsLayer.IsHitTestVisible = toLyrics;
            LyricsLayer.Opacity = toLyrics ? 1 : 0;
            LyricsSlide.Y = 0;

            if (!toLyrics) DisposeEmbeddedLyrics();
            return;
        }

        _isLyricsVisual = toLyrics;
        var serial = ++_viewTransitionSerial;

        var outLayer = toLyrics ? (UIElement)WorkbenchLayer : LyricsLayer;
        var outSlide = toLyrics ? WorkbenchSlide : LyricsSlide;
        var inLayer = toLyrics ? (UIElement)LyricsLayer : WorkbenchLayer;
        var inSlide = toLyrics ? LyricsSlide : WorkbenchSlide;

        outLayer.IsHitTestVisible = false;
        inLayer.Visibility = Visibility.Visible;
        inLayer.IsHitTestVisible = true;

        var exitDuration = TimeSpan.FromMilliseconds(170);
        var enterDuration = TimeSpan.FromMilliseconds(240);

        var outFade = new DoubleAnimation(outLayer.Opacity, 0, exitDuration) { EasingFunction = EaseIn };
        outFade.Completed += (_, _) =>
        {
            if (serial != _viewTransitionSerial) return;
            outLayer.Visibility = Visibility.Collapsed;
            if (!toLyrics) DisposeEmbeddedLyrics();
        };
        outLayer.BeginAnimation(OpacityProperty, outFade);
        outSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(outSlide.Y, toLyrics ? -10 : 10, exitDuration) { EasingFunction = EaseIn });

        inLayer.BeginAnimation(OpacityProperty,
            new DoubleAnimation(inLayer.Opacity, 1, enterDuration) { EasingFunction = EaseOut });
        inSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(toLyrics ? 14 : -14, 0, enterDuration) { EasingFunction = EaseOut });
    }

    private void EnsureEmbeddedLyrics()
    {
        if (_boundVm is null) return;

        if (_embeddedLyrics is null)
        {
            _embeddedLyrics = _boundVm.CreateLyricsPanel();
            if (_embeddedLyrics?.Content is UIElement content)
                FullLyricsHost.Child = content;
            FullLyricsMissing.Visibility = _embeddedLyrics is null ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_embeddedLyrics is not null && _boundVm.CurrentPanelFrame is { } frame)
            OnPanelFrameUpdated(frame);
    }

    private void DisposeEmbeddedLyrics()
    {
        FullLyricsHost.Child = null;
        if (_embeddedLyrics is null) return;
        try { _embeddedLyrics.Dispose(); } catch { }
        _embeddedLyrics = null;
    }

    private void OnPanelFrameUpdated(LyricsPanelFrame? frame)
    {
        if (_embeddedLyrics is null || frame is null) return;
        try { _embeddedLyrics.Render(frame); } catch { }
    }

    private void OnCoverBadgeClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (Window.GetWindow(this) is not MainWindow main) return;

        // 开发者选项开着就改说封面参数，点一次也落一条日志，方便回头核对
        if (_boundVm?.BuildCoverReport() is { } report)
        {
            Core.RadioLog.Info($"封面参数：{report}");
            main.ShowToast(report);
            return;
        }

        main.ShowToast("当前显示的是自动匹配的高清封面。如果配图不对，在设置里关闭「高清封面增强」即可。");
    }

    private void OnSpectrumSizeChanged(object sender, SizeChangedEventArgs e) =>
        RebuildSpectrumIfNeeded(force: false);

    private void OnProgressChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_progressSeeking) return;
        RefreshProgressBar();
    }

    /// <summary>按当前进度和播放器报的跳转能力刷新进度条：不支持回跳的只让往前走。</summary>
    private void RefreshProgressBar()
    {
        if (_boundVm is null) return;
        var progress = _boundVm.Progress;
        _progressFraction = Math.Clamp(progress.Fraction, 0, 1);
        _progressDurationSeconds = progress.DurationSeconds;

        var canSeek = progress.CanSeek && progress.DurationSeconds > 0;
        var canBackward = canSeek && progress.CanSeekBackward;
        ProgressHit.Cursor = canSeek ? Cursors.Hand : Cursors.Arrow;
        ProgressThumb.Visibility = canSeek ? Visibility.Visible : Visibility.Collapsed;
        ProgressFill.Opacity = canSeek ? 1 : 0.55;
        ProgressHit.ToolTip = !canSeek
            ? "当前播放器不支持拖动进度"
            : canBackward ? "点击跳转播放进度" : "点击向前跳转播放进度（当前播放器不支持回跳）";
        ApplyProgressVisual(_progressFraction);
    }

    private void ApplyProgressVisual(double fraction)
    {
        var width = ProgressHit.ActualWidth;
        if (width <= 0) return;
        ProgressFill.Width = width * fraction;
        ProgressThumb.Margin = new Thickness(width * fraction - 5, 0, 0, 0);
    }

    private double FractionAtProgress(double x) => Math.Clamp(
        ProgressHit.ActualWidth > 0 ? x / ProgressHit.ActualWidth : 0,
        _progressSeeking ? _progressFloorFraction : 0.0, 1.0);

    private void OnProgressSeekDown(object sender, MouseButtonEventArgs e)
    {
        if (_boundVm is null || _progressSeeking) return;
        var progress = _boundVm.Progress;
        if (!progress.CanSeek || progress.DurationSeconds <= 0) return;

        _progressSeeking = true;
        _progressDurationSeconds = progress.DurationSeconds;
        // 不支持回跳的播放器，往左点或拖都夹在当前进度上，跟通知面板、网页壁纸一个规矩
        _progressFloorFraction = progress.CanSeekBackward ? 0 : Math.Clamp(progress.Fraction, 0, 1);
        ProgressHit.CaptureMouse();
        PreviewProgressSeek(FractionAtProgress(e.GetPosition(ProgressHit).X));
        e.Handled = true;
    }

    private void OnProgressSeekMove(object sender, MouseEventArgs e)
    {
        if (!_progressSeeking) return;
        PreviewProgressSeek(FractionAtProgress(e.GetPosition(ProgressHit).X));
    }

    private void OnProgressSeekUp(object sender, MouseButtonEventArgs e)
    {
        if (!_progressSeeking) return;
        EndProgressSeek(commit: true);
        e.Handled = true;
    }

    private void OnProgressSeekLost(object sender, MouseEventArgs e)
    {
        if (_progressSeeking) EndProgressSeek(commit: true);
    }

    private void OnProgressSeekSizeChanged(object sender, SizeChangedEventArgs e) =>
        ApplyProgressVisual(_progressSeeking ? _progressDragFraction : _progressFraction);

    private void PreviewProgressSeek(double fraction)
    {
        _progressDragFraction = Math.Clamp(fraction, 0, 1);
        ApplyProgressVisual(_progressDragFraction);
    }

    private void EndProgressSeek(bool commit)
    {
        if (!_progressSeeking) return;
        _progressSeeking = false;
        if (ProgressHit.IsMouseCaptured) ProgressHit.ReleaseMouseCapture();
        if (!commit || _boundVm is null || _progressDurationSeconds <= 0) return;
        if (!_boundVm.Progress.CanSeek) return;

        _progressFraction = _progressDragFraction;
        ApplyProgressVisual(_progressFraction);
        _ = _boundVm.SeekToAsync(_progressDragFraction * _progressDurationSeconds);
    }

    private void UpdateSpectrumRunning()
    {
        var shouldRun = IsLoaded && IsVisible && _boundVm is not null;
        if (shouldRun)
        {
            if (!_spectrumTimer.IsEnabled)
            {
                _lastTickAt = DateTimeOffset.Now;
                RebuildSpectrumIfNeeded(force: false);
                _spectrumTimer.Start();
            }
        }
        else if (_spectrumTimer.IsEnabled)
        {
            _spectrumTimer.Stop();
        }
    }

    /// <summary>
    /// 按画布宽度动态调整采样段数（窗口越宽柱数成倍加密，镜像后 32–128 段），
    /// 保证从常规窗口到 4K 全屏都线条细腻不锯齿。
    /// </summary>
    private void RebuildSpectrumIfNeeded(bool force)
    {
        var width = SpectrumCanvas.ActualWidth;
        if (width < 40) return;

        var rawBands = Math.Clamp((int)Math.Round(width / 22.0), 16, 64);
        if (!force && _visuals is not null && rawBands == _rawBandCount && Math.Abs(width - _lastSpectrumWidth) < 4)
            return;

        _lastSpectrumWidth = width;
        _rawBandCount = rawBands;
        var displayBands = rawBands * 2;

        if (_followers.Length != displayBands)
        {
            _followers = new SpectrumBandFollower[displayBands];
            _rawLevels = new float[rawBands];
            _mirroredLevels = new float[displayBands];
            _renderLevels = new float[displayBands];
        }

        // 重建前先把旧频谱从画布摘掉，不然拖动窗口时新旧图形会叠在一起。
        SpectrumCanvas.Children.Clear();

        _visuals = new SpectrumVisualSet(
            SpectrumCanvas,
            SpectrumStyle.Area,
            displayBands,
            SpectrumHeightDip,
            ResolveSpectrumBrush(),
            AreaTheme,
            SpectrumSensitivityPercent,
            showPeakMarkers: false,
            spanWidthDip: width);

        _visuals.ApplyLevels(_renderLevels, animate: false);
    }

    private void ApplySpectrumBrush()
    {
        if (_visuals is null) return;
        _visuals.ApplyForeground(ResolveSpectrumBrush(), AreaTheme);
    }

    private Brush ResolveSpectrumBrush()
    {
        if (_boundVm is { SpectrumFollowsCover: true } && _boundVm.GetCoverAccentColor() is { } accent)
        {
            var brush = new SolidColorBrush(accent);
            brush.Freeze();
            return brush;
        }

        if (TryFindResource("AccentBrush") is Brush themeBrush)
            return themeBrush;

        return Brushes.CornflowerBlue;
    }

    private void OnSpectrumTick(object? sender, EventArgs e)
    {
        if (_boundVm is null) return;
        if (_visuals is null)
        {
            RebuildSpectrumIfNeeded(force: true);
            if (_visuals is null) return;
        }

        var now = DateTimeOffset.Now;
        var elapsed = now - _lastTickAt;
        _lastTickAt = now;
        if (elapsed > SpectrumMotion.MaximumFrameElapsed) elapsed = SpectrumMotion.MaximumFrameElapsed;

        // 仅在真正播放时读取音频频谱；暂停或无音频时平滑回落到 0。
        if (!_boundVm.ReadAudioSpectrum(_rawLevels))
            Array.Clear(_rawLevels);

        // 左右对称镜像展开 + 软压缩：小音量保留起伏，高潮峰值平滑收敛在 88% 以内，避免顶边硬削平。
        var rawCount = _rawLevels.Length;
        for (var i = 0; i < rawCount; i++)
        {
            var level = MathF.Tanh(Math.Max(0f, _rawLevels[i]) * 1.15f) * 0.88f;
            _mirroredLevels[rawCount - 1 - i] = level;
            _mirroredLevels[rawCount + i] = level;
        }

        for (var i = 0; i < _followers.Length; i++)
        {
            _followers[i].Advance(_mirroredLevels[i], elapsed, SpectrumMotion.FastDuration);
            _renderLevels[i] = _followers[i].Level;
        }

        _visuals.ApplyLevels(_renderLevels, animate: false);
    }

    private void OnLyricSourceClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || DataContext is not NowPlayingViewModel vm) return;

        if (!vm.HasLyricSources)
        {
            vm.OpenLyricsSettingsOrStore();
            return;
        }

        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = PlacementMode.Bottom
        };
        vm.PopulateLyricSourceMenu(menu.Items);

        var settingsItem = new MenuItem { Header = "歌词扩展设置…" };
        settingsItem.Click += (_, _) => vm.OpenLyricsSettingsOrStore();
        menu.Items.Add(settingsItem);

        menu.IsOpen = true;
    }

    private async void OnSmtcSourceClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement target || DataContext is not NowPlayingViewModel vm) return;

        var sessions = await vm.GetActiveSmtcSessionsAsync();

        var menu = new ContextMenu
        {
            PlacementTarget = target,
            Placement = PlacementMode.Bottom
        };
        vm.PopulateSmtcSourceMenu(menu.Items, sessions);
        menu.IsOpen = true;
    }
}
