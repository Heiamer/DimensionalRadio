using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DimensionalRadio.App.Themes;
using DimensionalRadio.App.Views;
using DimensionalRadio.Core;
using DimensionalRadio.Core.Diagnostics;
using DimensionalRadio.Core.Lighting;
using DimensionalRadio.Core.Media;
using DimensionalRadio.Core.Media.Playback;
using DimensionalRadio.Core.Plugins;
using DimensionalRadio.Core.Storage;
using DimensionalRadio.Core.Themes;
using DimensionalRadio.Core.Wallpaper;
using DimensionalRadio.Plugins;
using Microsoft.Win32;

namespace DimensionalRadio.App.ViewModels;

/// <summary>界面上的一条线路选项；原地更新 Label，避免替换 ItemsSource 导致 ComboBox 丢失选中项。</summary>
public sealed partial class MirrorOption(PluginMirror value, string label) : ObservableObject
{
    public PluginMirror Value { get; } = value;

    [ObservableProperty] private string _label = label;

    public override string ToString() => Label;
}
public sealed record TrackToastHoverModeOption(TrackToastHoverMode Value, string Label)
{
    public override string ToString() => Label;
}
public sealed record ToastDisplayModeOption(ToastDisplayMode Value, string Label)
{
    public override string ToString() => Label;
}
public sealed record TrackToastSeekStyleOption(TrackToastSeekStyle Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record TrackToastClickActionOption(TrackToastClickAction Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record WallpaperScaleModeOption(WallpaperScaleMode Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record WallpaperTransitionOption(WallpaperTransitionStyle Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record WallpaperVideoLoadModeOption(WallpaperVideoLoadMode Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record WallpaperPauseModeOption(WallpaperPauseMode Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record BuiltinLightingModeOption(BuiltinLightingMode Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>设置页多选显示器的单条勾选项（通知、壁纸共用）。</summary>
public partial class MonitorOption(int index, string label, bool isSelected, Action? onChanged = null) : ObservableObject
{
    public int Index { get; } = index;
    public string Label { get; } = label;

    [ObservableProperty] private bool _isSelected = isSelected;

    /// <summary>位置预览当前在编这一块屏（只在"每块屏幕用不同位置"打开时有意义）。</summary>
    [ObservableProperty] private bool _isEditing;

    partial void OnIsSelectedChanged(bool value) => onChanged?.Invoke();
}

/// <summary>设置页全局搜索命中项。</summary>
public sealed record SettingsSearchEntry(
    string Title,
    string Category,
    string Subtitle,
    string Keywords,
    Action Navigate)
{
    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);
}

/// <summary>一套配色、已安装样式包/主题包、在线未安装包，或末尾导入占位卡。</summary>
public sealed partial class ColorSchemeOption : ObservableObject
{
    public ColorSchemeOption(
        string id,
        string label,
        Brush background,
        Brush panel,
        Brush accent,
        Brush text,
        ThemePackage? package = null,
        ImageSource? backgroundPreview = null,
        ThemeCatalogEntry? onlineEntry = null,
        bool updateAvailable = false,
        bool installing = false)
    {
        Id = id;
        Label = label;
        Background = background;
        Panel = panel;
        Accent = accent;
        Text = text;
        Package = package;
        BackgroundPreview = backgroundPreview;
        OnlineEntry = onlineEntry;
        _updateAvailable = updateAvailable;
        _installing = installing;
    }

    public string Id { get; }
    public string Label { get; }
    public Brush Background { get; }
    public Brush Panel { get; }
    public Brush Accent { get; }
    public Brush Text { get; }
    public ThemePackage? Package { get; }
    public ThemeCatalogEntry? OnlineEntry { get; }
    public ImageSource? BackgroundPreview { get; }

    public bool IsImportTile { get; }
    public bool IsThemePackage => Package is not null;
    public bool IsNormalTile => !IsImportTile;
    public bool HasPreview => BackgroundPreview is not null;
    public bool HasBackground => Package?.BackgroundPath is not null;
    public bool HasCustomIcons => Package is { Icons.Count: > 0 };

    public bool IsInstalled => IsNormalTile && (Package is not null || OnlineEntry is null);
    public bool IsOnlineOnly => OnlineEntry is not null && Package is null;
    public bool CanUninstall => Package is not null;
    public bool ShowOnlineBadge => IsOnlineOnly;
    public string OnlineBadgeText => OnlineEntry?.IsRichTheme == true ? "在线主题包" : "在线样式包";
    public bool ShowPackageKindBadge => Package is not null && !UpdateAvailable;
    public string PackageKindBadgeText => Package?.IsRichTheme == true ? "主题包" : "样式包";
    public bool ShowCheckBadge => IsSelected && !UpdateAvailable && !IsOnlineOnly;

    public string OnlineActionText => Installing ? "安装中…" : "安装";

    public string Subtitle
    {
        get
        {
            if (Installing) return "正在安装…";
            if (UpdateAvailable && OnlineEntry is not null)
                return $"{(Package?.Author ?? OnlineEntry.Author)} · 有更新 v{OnlineEntry.Version}";
            if (IsOnlineOnly && OnlineEntry is not null)
                return $"{OnlineEntry.Author} · v{OnlineEntry.Version}";
            return Package is null ? string.Empty : $"{Package.Author} · v{Package.Version}";
        }
    }

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _updateAvailable;
    [ObservableProperty] private bool _installing;

    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(ShowCheckBadge));

    partial void OnUpdateAvailableChanged(bool value)
    {
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(ShowPackageKindBadge));
        OnPropertyChanged(nameof(ShowCheckBadge));
    }

    partial void OnInstallingChanged(bool value)
    {
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(OnlineActionText));
    }

    /// <summary>外观页样式包网格末尾的「+ 导入本地样式包」占位卡。</summary>
    public static ColorSchemeOption CreateImportTile() => new(isImportTile: true);

    private ColorSchemeOption(bool isImportTile)
    {
        IsImportTile = isImportTile;
        Id = string.Empty;
        Label = string.Empty;
        Background = Brushes.Transparent;
        Panel = Brushes.Transparent;
        Accent = Brushes.Transparent;
        Text = Brushes.Transparent;
    }
}

/// <summary>设置页里的一条全局快捷键配置行。</summary>
public sealed partial class HotkeyItemVm : ObservableObject
{
    public HotkeyItemVm(string id, string label, string defaultGesture, string gesture, bool isConflict)
    {
        Id = id;
        Label = label;
        DefaultGesture = defaultGesture;
        _gesture = gesture;
        _isConflict = isConflict;
    }

    public string Id { get; }
    public string Label { get; }
    public string DefaultGesture { get; }

    [ObservableProperty] private string _gesture;
    [ObservableProperty] private bool _isConflict;
    [ObservableProperty] private bool _isRecording;

    public string ButtonText => IsRecording
        ? "请按下快捷键…"
        : string.IsNullOrWhiteSpace(Gesture) ? "未绑定" : Gesture;

    public bool HasGesture => !string.IsNullOrWhiteSpace(Gesture);

    public bool ShowKeycaps => !IsRecording && HasGesture;

    public string[] KeyParts => string.IsNullOrWhiteSpace(Gesture)
        ? []
        : Gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    partial void OnGestureChanged(string value)
    {
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(HasGesture));
        OnPropertyChanged(nameof(ShowKeycaps));
        OnPropertyChanged(nameof(KeyParts));
    }

    partial void OnIsRecordingChanged(bool value)
    {
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(ShowKeycaps));
    }
}

/// <summary>设置页「音源管理」里的单个 SMTC 应用配置行。</summary>
public sealed partial class SmtcSourceItemVm : ObservableObject
{
    private readonly Action _onChanged;
    private bool _suppress;
    private bool? _explicitEnabled;
    private bool? _explicitAllowOnlineLyrics;
    private int? _explicitProgressLeadMs;
    private bool _globalIgnoreBrowser;
    private int _globalProgressLeadMs;

    public SmtcSourceItemVm(
        string sourceKey,
        string displayName,
        bool isActive,
        bool isPlaying,
        bool isLocked,
        SmtcSourceConfig? stored,
        bool globalIgnoreBrowser,
        int globalProgressLeadMs,
        Action onChanged)
    {
        SourceKey = sourceKey;
        DisplayName = string.IsNullOrWhiteSpace(displayName)
            ? PlaybackSourceCatalog.Resolve(sourceKey).DisplayName
            : displayName;
        IsActive = isActive;
        IsPlaying = isPlaying;
        IsLocked = isLocked;
        _explicitEnabled = stored?.Enabled;
        _explicitAllowOnlineLyrics = stored?.AllowOnlineLyrics;
        _explicitProgressLeadMs = stored?.ProgressLeadMs;
        _globalIgnoreBrowser = globalIgnoreBrowser;
        _globalProgressLeadMs = globalProgressLeadMs;
        _onChanged = onChanged;

        _suppress = true;
        _enabled = ComputeEffectiveEnabled();
        _allowOnlineLyrics = ComputeEffectiveAllowOnlineLyrics(_enabled);
        _progressLeadMs = _explicitProgressLeadMs ?? _globalProgressLeadMs;
        _suppress = false;
    }

    public string SourceKey { get; }
    public string DisplayName { get; }
    public bool IsActive { get; }
    public bool IsPlaying { get; }
    public bool IsLocked { get; }

    public string StatusText => IsLocked ? "已锁定" : IsPlaying ? "播放中" : IsActive ? "活跃" : string.Empty;
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);
    public bool HasCustomProgressLead => _explicitProgressLeadMs.HasValue;
    public string ProgressLeadText => _explicitProgressLeadMs is { } ms
        ? $"{ms:+0;-0;0} ms"
        : $"跟随全局 ({_globalProgressLeadMs:+0;-0;0} ms)";

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _allowOnlineLyrics;
    [ObservableProperty] private double _progressLeadMs;

    partial void OnEnabledChanged(bool value)
    {
        if (_suppress) return;
        _explicitEnabled = value;
        if (!_explicitAllowOnlineLyrics.HasValue)
        {
            _suppress = true;
            AllowOnlineLyrics = ComputeEffectiveAllowOnlineLyrics(value);
            _suppress = false;
        }
        _onChanged();
    }

    partial void OnAllowOnlineLyricsChanged(bool value)
    {
        if (_suppress) return;
        _explicitAllowOnlineLyrics = value;
        _onChanged();
    }

    partial void OnProgressLeadMsChanged(double value)
    {
        if (_suppress) return;
        _explicitProgressLeadMs = (int)Math.Round(value);
        OnPropertyChanged(nameof(HasCustomProgressLead));
        OnPropertyChanged(nameof(ProgressLeadText));
        _onChanged();
    }

    [RelayCommand]
    private void ResetProgressLead()
    {
        if (!_explicitProgressLeadMs.HasValue) return;
        _explicitProgressLeadMs = null;
        _suppress = true;
        ProgressLeadMs = _globalProgressLeadMs;
        _suppress = false;
        OnPropertyChanged(nameof(HasCustomProgressLead));
        OnPropertyChanged(nameof(ProgressLeadText));
        _onChanged();
    }

    public void SyncGlobalDefaults(bool ignoreBrowser, int globalProgressLeadMs)
    {
        _globalIgnoreBrowser = ignoreBrowser;
        _globalProgressLeadMs = globalProgressLeadMs;

        _suppress = true;
        if (!_explicitEnabled.HasValue)
            Enabled = ComputeEffectiveEnabled();
        if (!_explicitAllowOnlineLyrics.HasValue)
            AllowOnlineLyrics = ComputeEffectiveAllowOnlineLyrics(Enabled);
        if (!_explicitProgressLeadMs.HasValue)
            ProgressLeadMs = globalProgressLeadMs;
        _suppress = false;

        OnPropertyChanged(nameof(ProgressLeadText));
    }

    public SmtcSourceConfig ToConfig() => new()
    {
        DisplayName = DisplayName,
        Enabled = _explicitEnabled,
        ProgressLeadMs = _explicitProgressLeadMs,
        AllowOnlineLyrics = _explicitAllowOnlineLyrics
    };

    private bool ComputeEffectiveEnabled() =>
        _explicitEnabled ?? (!_globalIgnoreBrowser || !PlaybackSourceCatalog.IsBrowserSource(SourceKey));

    private bool ComputeEffectiveAllowOnlineLyrics(bool effectiveEnabled)
    {
        if (_explicitAllowOnlineLyrics is { } explicitAllow) return explicitAllow;
        if (PlaybackSourceCatalog.IsVideoAppSource(SourceKey)) return false;
        if (PlaybackSourceCatalog.IsBrowserSource(SourceKey)) return effectiveEnabled;
        return true;
    }
}

/// <summary>
/// 设置：能改的东西一定会生效。做不了的（开机启动、托盘）就不放上来占位。
/// </summary>
public partial class SettingsViewModel : ObservableObject, IRefreshable
{
    private readonly RadioRuntime _runtime;

    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };

    // Refresh 往控件里灌值时会触发属性变化，这时候不能反向保存。
    private bool _suppress;

    private readonly PluginHost _host;
    private readonly DownloadCenter _downloads;
    private readonly Dictionary<string, string> _pluginValues = new(StringComparer.OrdinalIgnoreCase);

    public SettingsViewModel(RadioRuntime runtime, PluginHost host, DownloadCenter downloads)
    {
        _runtime = runtime;
        _host = host;
        _downloads = downloads;
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            Persist();
        };

        // 样式包装卸后同步刷新已装配色卡片和在线样式包状态。
        _host.Changed += OnPluginHostChanged;

        // 插件自己写了设置（频谱上点锁定、右键开关背景框），把控件同步成实际状态。
        _host.SettingChanged += OnExternalPluginSettingChanged;

        // 切歌或停播导致封面主色变化时，实时刷新外观页的接管状态与色点预览。
        App.ThemeChanged += OnAppThemeChanged;
    }

    private void OnAppThemeChanged() =>
        Application.Current?.Dispatcher.BeginInvoke(NotifyCoverAccentStatusChanged);

    public void Detach()
    {
        _saveTimer.Stop();
        _host.Changed -= OnPluginHostChanged;
        _host.SettingChanged -= OnExternalPluginSettingChanged;
        App.ThemeChanged -= OnAppThemeChanged;
    }

    public string DataFolder => AppPaths.Root;
    public string LogFolder => AppPaths.LogDirectory;
    public string DatabasePath => AppPaths.DatabasePath;

    [ObservableProperty] private bool _enableVsr;
    [ObservableProperty] private bool _enableIntelVsr;
    [ObservableProperty] private bool _enableFsr;
    [ObservableProperty] private bool _enableAnime4K;
    [ObservableProperty] private bool _enableRtxHdr;
    [ObservableProperty] private bool _enableNis;
    [ObservableProperty] private bool _enableDeband;
    [ObservableProperty] private bool _enableIccColorManagement;

    public bool SupportsNvidiaVsr => GpuCapabilities.Current.SupportsNvidiaVsr;
    public bool SupportsNvidiaRtxHdr => GpuCapabilities.Current.SupportsNvidiaRtxHdr;
    public bool SupportsIntelVsr => GpuCapabilities.Current.SupportsIntelVsr;
    [ObservableProperty] private ObservableCollection<MonitorOption> _wallpaperMonitorOptions = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWallpaperScaleFill))]
    [NotifyPropertyChangedFor(nameof(IsWallpaperScaleFit))]
    [NotifyPropertyChangedFor(nameof(IsWallpaperScaleStretch))]
    [NotifyPropertyChangedFor(nameof(IsWallpaperScaleCenter))]
    private WallpaperScaleModeOption _selectedWallpaperScaleMode = new(WallpaperScaleMode.Fill, "填充");

    public bool IsWallpaperScaleFill => SelectedWallpaperScaleMode?.Value == WallpaperScaleMode.Fill;
    public bool IsWallpaperScaleFit => SelectedWallpaperScaleMode?.Value == WallpaperScaleMode.Fit;
    public bool IsWallpaperScaleStretch => SelectedWallpaperScaleMode?.Value == WallpaperScaleMode.Stretch;
    public bool IsWallpaperScaleCenter => SelectedWallpaperScaleMode?.Value == WallpaperScaleMode.Center;

    [RelayCommand]
    private void SelectWallpaperScaleMode(WallpaperScaleMode value)
    {
        if (WallpaperScaleModes.FirstOrDefault(m => m.Value == value) is { } match)
            SelectedWallpaperScaleMode = match;
    }

    public IReadOnlyList<WallpaperScaleModeOption> WallpaperScaleModes { get; } =
    [
        new(WallpaperScaleMode.Fill, "填充"),
        new(WallpaperScaleMode.Fit, "适应"),
        new(WallpaperScaleMode.Stretch, "拉伸"),
        new(WallpaperScaleMode.Center, "居中")
    ];

    public IReadOnlyList<WallpaperTransitionOption> WallpaperTransitions { get; } =
    [
        new(WallpaperTransitionStyle.None, "无"),
        new(WallpaperTransitionStyle.Fade, "淡入淡出"),
        new(WallpaperTransitionStyle.SlideLeft, "左滑覆盖"),
        new(WallpaperTransitionStyle.SlideUp, "上滑覆盖"),
        new(WallpaperTransitionStyle.ZoomFade, "缩放淡出"),
        new(WallpaperTransitionStyle.WipeRight, "横向擦除"),
        new(WallpaperTransitionStyle.Random, "随机")
    ];

    [ObservableProperty] private WallpaperTransitionOption _selectedWallpaperTransition = new(WallpaperTransitionStyle.Fade, "淡入淡出");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWallpaperVideoLoadMemory))]
    [NotifyPropertyChangedFor(nameof(IsWallpaperVideoLoadDisk))]
    private WallpaperVideoLoadModeOption _selectedWallpaperVideoLoadMode = new(WallpaperVideoLoadMode.MemoryCache, "按需缓存（最多 128 MiB）");

    public bool IsWallpaperVideoLoadMemory => SelectedWallpaperVideoLoadMode?.Value == WallpaperVideoLoadMode.MemoryCache;
    public bool IsWallpaperVideoLoadDisk => SelectedWallpaperVideoLoadMode?.Value == WallpaperVideoLoadMode.Disk;

    [RelayCommand]
    private void SelectWallpaperVideoLoadMode(WallpaperVideoLoadMode value)
    {
        if (WallpaperVideoLoadModes.FirstOrDefault(m => m.Value == value) is { } match)
            SelectedWallpaperVideoLoadMode = match;
    }
    [ObservableProperty] private bool _wallpaperDisableWindowsTransition;
    [ObservableProperty] private bool _wallpaperOverrideDesktop;
    [ObservableProperty] private bool _wallpaperOverrideLockScreen;

    public sealed record CloseBehaviorOption(WindowCloseBehavior Value, string Label)
    {
        public override string ToString() => Label;
    }

    public IReadOnlyList<CloseBehaviorOption> CloseBehaviorOptions { get; } =
    [
        new(WindowCloseBehavior.Ask, "每次询问"),
        new(WindowCloseBehavior.MinimizeToTray, "收进托盘"),
        new(WindowCloseBehavior.Exit, "直接退出")
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCloseBehaviorAsk))]
    [NotifyPropertyChangedFor(nameof(IsCloseBehaviorMinimizeToTray))]
    [NotifyPropertyChangedFor(nameof(IsCloseBehaviorExit))]
    private CloseBehaviorOption _selectedCloseBehavior = new(WindowCloseBehavior.Ask, "每次询问");

    public bool IsCloseBehaviorAsk => SelectedCloseBehavior?.Value == WindowCloseBehavior.Ask;
    public bool IsCloseBehaviorMinimizeToTray => SelectedCloseBehavior?.Value == WindowCloseBehavior.MinimizeToTray;
    public bool IsCloseBehaviorExit => SelectedCloseBehavior?.Value == WindowCloseBehavior.Exit;

    [RelayCommand]
    private void SelectCloseBehavior(WindowCloseBehavior value)
    {
        if (CloseBehaviorOptions.FirstOrDefault(m => m.Value == value) is { } match)
            SelectedCloseBehavior = match;
    }

    public IReadOnlyList<WallpaperVideoLoadModeOption> WallpaperVideoLoadModes { get; } =
    [
        new(WallpaperVideoLoadMode.MemoryCache, "按需缓存（最多 128 MiB）"),
        new(WallpaperVideoLoadMode.Disk, "直接读磁盘")
    ];
    [ObservableProperty] private bool _autoSwitch = true;
    [ObservableProperty] private double _threshold = 0.7;
    [ObservableProperty] private int _cooldown = 20;
    [ObservableProperty] private bool _monitorOnStartup = true;
    [ObservableProperty] private bool _usePlaybackSupplement = true;
    [ObservableProperty] private bool _enhanceCoverArtwork = true;

    /// <summary>播放器上报位置和实际出声的差，单位毫秒，拖动当场生效。</summary>
    [ObservableProperty] private double _progressLeadMs;
    [ObservableProperty] private string _progressLeadText = "0 ms";
    [ObservableProperty] private ObservableCollection<SmtcSourceItemVm> _smtcSourceItems = [];
    public bool HasSmtcSourceItems => SmtcSourceItems.Count > 0;
    public bool HasNoSmtcSourceItems => SmtcSourceItems.Count == 0;
    [ObservableProperty] private PluginMirror _mirror = PluginMirror.GitHub;

    /// <summary>接在这台机器上的显示器，0 是主屏。插拔显示器后 Refresh 会重建。</summary>
    [ObservableProperty] private IReadOnlyList<MonitorBounds> _wallpaperMonitors = Monitors.All();

    /// <summary>下载目录。空着就用数据目录下的 videos，界面上照实显示。</summary>
    [ObservableProperty] private string _downloadDirectory = string.Empty;

    [ObservableProperty] private bool _cleanUnusedVideos = true;
    [ObservableProperty] private bool _cleanUnusedWebWallpapers;
    [ObservableProperty] private bool _cleanOldLogs = true;

    /// <summary>任务栏缩略图显示正在播的封面。</summary>
    [ObservableProperty] private bool _taskbarCover = true;

    /// <summary>桌面歌词：窗口归主程序画，歌词由各歌词插件供。</summary>
    [ObservableProperty] private bool _desktopLyrics;

    /// <summary>桌面歌词的副行与逐字开关。</summary>
    [ObservableProperty] private bool _desktopLyricsTranslation = true;
    [ObservableProperty] private bool _desktopLyricsRomanization = true;
    [ObservableProperty] private bool _desktopLyricsScan = true;
    [ObservableProperty] private bool _desktopLyricsAutoInverse = true;

    /// <summary>任务栏控制器：贴合任务栏空白区的常驻迷你控制条。</summary>
    [ObservableProperty] private bool _taskbarControllerEnabled;
    [ObservableProperty] private bool _taskbarControllerShowLyrics = true;
    [ObservableProperty] private bool _taskbarControllerLocked;
    [ObservableProperty] private TaskbarControllerPosition _taskbarControllerPosition = TaskbarControllerPosition.Auto;
    [ObservableProperty] private TaskbarCoverProgressStyle _taskbarControllerCoverProgress = TaskbarCoverProgressStyle.Line;
    [ObservableProperty] private TaskbarCoverHoverMode _taskbarControllerCoverHover = TaskbarCoverHoverMode.Slight;
    [ObservableProperty] private TrackToastClickAction _taskbarControllerCoverClickAction = TrackToastClickAction.OpenNowPlaying;

    public bool IsTaskbarPositionAuto => TaskbarControllerPosition == TaskbarControllerPosition.Auto;
    public bool IsTaskbarPositionRight => TaskbarControllerPosition == TaskbarControllerPosition.Right;
    public bool IsTaskbarPositionLeft => TaskbarControllerPosition == TaskbarControllerPosition.Left;
    public bool IsTaskbarCoverProgressOff => TaskbarControllerCoverProgress == TaskbarCoverProgressStyle.Off;
    public bool IsTaskbarCoverProgressLine => TaskbarControllerCoverProgress == TaskbarCoverProgressStyle.Line;
    public bool IsTaskbarCoverProgressFill => TaskbarControllerCoverProgress == TaskbarCoverProgressStyle.Fill;
    public bool IsTaskbarCoverHoverSlight => TaskbarControllerCoverHover == TaskbarCoverHoverMode.Slight;
    public bool IsTaskbarCoverHoverZoom => TaskbarControllerCoverHover == TaskbarCoverHoverMode.Zoom;
    public bool IsTaskbarCoverHoverPreview => TaskbarControllerCoverHover == TaskbarCoverHoverMode.Preview;
    public bool IsTaskbarCoverHoverNone => TaskbarControllerCoverHover == TaskbarCoverHoverMode.None;
    public bool IsTaskbarCoverClickNowPlaying => TaskbarControllerCoverClickAction != TrackToastClickAction.OpenPlayer;
    public bool IsTaskbarCoverClickPlayer => TaskbarControllerCoverClickAction == TrackToastClickAction.OpenPlayer;

    private bool _resetTaskbarOffsetPending;

    /// <summary>触发自动节能条件（全屏/最大化/失焦）。</summary>
    public IReadOnlyList<WallpaperPauseModeOption> WallpaperPauseModes { get; } =
    [
        new(WallpaperPauseMode.Off, "关闭"),
        new(WallpaperPauseMode.Fullscreen, "全屏应用时"),
        new(WallpaperPauseMode.Maximized, "最大化或全屏时"),
        new(WallpaperPauseMode.FocusLost, "其他应用获焦点时")
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAutoPauseRule))]
    private WallpaperPauseModeOption? _selectedWallpaperPauseMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAutoPauseRule))]
    private bool _pauseOnBattery;

    public bool HasAutoPauseRule =>
        PauseOnBattery || (SelectedWallpaperPauseMode?.Value ?? WallpaperPauseMode.Off) != WallpaperPauseMode.Off;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWallpaperPauseActionPause))]
    [NotifyPropertyChangedFor(nameof(IsWallpaperPauseActionStop))]
    private WallpaperPauseAction _wallpaperPauseAction = WallpaperPauseAction.Pause;

    public bool IsWallpaperPauseActionPause => WallpaperPauseAction == WallpaperPauseAction.Pause;
    public bool IsWallpaperPauseActionStop => WallpaperPauseAction == WallpaperPauseAction.StopAndFreeMemory;

    [RelayCommand]
    private void SelectWallpaperPauseAction(WallpaperPauseAction value) => WallpaperPauseAction = value;
    [ObservableProperty] private string _lightingStatusText = "点击刷新查看当前设备状态";

    /// <summary>总开关：允许次元电台接管 RGB 设备。</summary>
    [ObservableProperty] private bool _lightingTakeoverEnabled = true;

    /// <summary>允许壁纸把灯效帧交给已启用的 RGB 提供方。</summary>
    [ObservableProperty] private bool _wallpaperLightingEnabled = true;

    /// <summary>没有壁纸灯效帧或开着演出时，次元电台自己按封面主色和音量驱动灯效。</summary>
    [ObservableProperty] private BuiltinLightingModeOption _selectedBuiltinLightingMode =
        new(BuiltinLightingMode.AccentPulse, "封面律动");

    public IReadOnlyList<BuiltinLightingModeOption> BuiltinLightingModes { get; } =
    [
        new(BuiltinLightingMode.Off, "关闭"),
        new(BuiltinLightingMode.AccentPulse, "封面律动"),
        new(BuiltinLightingMode.AccentFlow, "封面流光"),
        new(BuiltinLightingMode.AccentSpectrum, "封面频谱"),
        new(BuiltinLightingMode.RainbowFlow, "彩虹流光")
    ];

    public IReadOnlyList<string> ColorfulSupportedModels => ColorfulLightingBackend.SupportedModels;

    public string ColorfulSupportSummary =>
        $"仅支持 {ColorfulSupportedModels.Count} 款型号，悬停查看；需退出 iGame Center";

    public IReadOnlyList<string> KeyboardSupportedModels => KeyboardLightingBackend.SupportedModels;

    public string KeyboardSupportSummary =>
        $"内置 {KeyboardSupportedModels.Count} 款型号，悬停查看";

    /// <summary>RGB 提供方：Corsair iCUE。</summary>
    [ObservableProperty] private bool _wallpaperLightingIcue = true;

    /// <summary>RGB 提供方：Razer Chroma。</summary>
    [ObservableProperty] private bool _wallpaperLightingChroma = true;

    /// <summary>RGB 提供方：ASUS Aura。</summary>
    [ObservableProperty] private bool _wallpaperLightingAsus = true;

    /// <summary>RGB 提供方：Maxsun Sync。</summary>
    [ObservableProperty] private bool _wallpaperLightingMaxsun = true;

    /// <summary>RGB 提供方：七彩虹主板。</summary>
    [ObservableProperty] private bool _wallpaperLightingColorful = true;

    /// <summary>RGB 提供方：精粤主板。</summary>
    [ObservableProperty] private bool _wallpaperLightingJginyue = true;

    /// <summary>RGB 提供方：机械键盘。</summary>
    [ObservableProperty] private bool _wallpaperLightingKeyboard = true;
    [ObservableProperty] private bool _wallpaperLightingClevo = true;
    [ObservableProperty] private bool _wallpaperLightingAutoOff = true;

    /// <summary>RGB 提供方：Windows 动态光效（HID LampArray）。</summary>
    [ObservableProperty] private bool _wallpaperLightingWindows = true;

    /// <summary>壁纸自带的声音要不要放出来。</summary>
    [ObservableProperty] private bool _wallpaperAudioEnabled;

    /// <summary>壁纸音量，0-100。</summary>
    [ObservableProperty] private double _wallpaperVolume = 70;

    /// <summary>桌面默认场景的路径和显示名，设置页直接管理当前这一份。</summary>
    [ObservableProperty] private string _defaultScenePath = string.Empty;
    [ObservableProperty] private string _defaultSceneTitle = string.Empty;
    [ObservableProperty] private string _defaultSceneNotice = string.Empty;

    public bool HasDefaultScene => !string.IsNullOrWhiteSpace(DefaultScenePath);

    public string DefaultSceneText
    {
        get
        {
            if (!HasDefaultScene) return "未设置";
            var title = string.IsNullOrWhiteSpace(DefaultSceneTitle)
                ? Path.GetFileNameWithoutExtension(DefaultScenePath)
                : DefaultSceneTitle;
            return File.Exists(DefaultScenePath) ? title : $"{title}（文件不存在）";
        }
    }

    public string DefaultSceneActionText => HasDefaultScene ? "更换" : "选择";
    public bool HasDefaultSceneNotice => !string.IsNullOrWhiteSpace(DefaultSceneNotice);

    partial void OnDefaultScenePathChanged(string value) => NotifyDefaultScene();
    partial void OnDefaultSceneTitleChanged(string value) => NotifyDefaultScene();
    partial void OnDefaultSceneNoticeChanged(string value) => OnPropertyChanged(nameof(HasDefaultSceneNotice));

    private void NotifyDefaultScene()
    {
        OnPropertyChanged(nameof(HasDefaultScene));
        OnPropertyChanged(nameof(DefaultSceneText));
        OnPropertyChanged(nameof(DefaultSceneActionText));
    }

    /// <summary>通知开关、形态、位置、悬停行为、停留时长、多屏与全屏显示。</summary>
    [ObservableProperty] private bool _trackToastEnabled = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrackToastDurationLabel))]
    [NotifyPropertyChangedFor(nameof(IsTrackToastDisplayOnChange))]
    [NotifyPropertyChangedFor(nameof(IsTrackToastDisplayPersistent))]
    private ToastDisplayModeOption _selectedTrackToastDisplayMode = new(ToastDisplayMode.OnTrackChange, "仅在切歌时显示");

    public bool IsTrackToastDisplayOnChange => SelectedTrackToastDisplayMode?.Value == ToastDisplayMode.OnTrackChange;
    public bool IsTrackToastDisplayPersistent => SelectedTrackToastDisplayMode?.Value == ToastDisplayMode.PersistentLyrics;

    [RelayCommand]
    private void SelectTrackToastDisplayMode(ToastDisplayMode value)
    {
        if (TrackToastDisplayModes.FirstOrDefault(m => m.Value == value) is { } match)
            SelectedTrackToastDisplayMode = match;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTrackToastClickNowPlaying))]
    [NotifyPropertyChangedFor(nameof(IsTrackToastClickPlayer))]
    [NotifyPropertyChangedFor(nameof(IsTrackToastClickNothing))]
    private TrackToastClickActionOption _selectedTrackToastClickAction = new(TrackToastClickAction.OpenNowPlaying, "打开次元电台");

    public bool IsTrackToastClickNowPlaying => SelectedTrackToastClickAction?.Value == TrackToastClickAction.OpenNowPlaying;
    public bool IsTrackToastClickPlayer => SelectedTrackToastClickAction?.Value == TrackToastClickAction.OpenPlayer;
    public bool IsTrackToastClickNothing => SelectedTrackToastClickAction?.Value == TrackToastClickAction.DoNothing;

    [RelayCommand]
    private void SelectTrackToastClickAction(TrackToastClickAction value)
    {
        if (TrackToastClickActions.FirstOrDefault(m => m.Value == value) is { } match)
            SelectedTrackToastClickAction = match;
    }
    [ObservableProperty] private double _trackToastDurationSeconds = 4.0;
    [ObservableProperty] private TrackToastPosition _trackToastPosition = TrackToastPosition.TopCenter;

    /// <summary>每块屏幕单独设位置；关掉就是所有屏幕共用 <see cref="TrackToastPosition"/>。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToastEditingPosition))]
    [NotifyPropertyChangedFor(nameof(ToastEditingTargetLabel))]
    [NotifyPropertyChangedFor(nameof(IsToastPerMonitorEditing))]
    [NotifyPropertyChangedFor(nameof(IsToastHijackedByDesktopLyrics))]
    private bool _trackToastPerMonitorPosition;

    /// <summary>单独模式下，位置预览当前在编哪一块屏。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToastEditingPosition))]
    [NotifyPropertyChangedFor(nameof(ToastEditingTargetLabel))]
    [NotifyPropertyChangedFor(nameof(IsToastHijackedByDesktopLyrics))]
    private MonitorOption? _toastEditingMonitor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTrackToastHoverControls))]
    [NotifyPropertyChangedFor(nameof(IsTrackToastHoverFullPanel))]
    [NotifyPropertyChangedFor(nameof(IsTrackToastHoverInfo))]
    [NotifyPropertyChangedFor(nameof(IsTrackToastHoverPauseOnly))]
    private TrackToastHoverModeOption _selectedTrackToastHoverMode = new(TrackToastHoverMode.ShowControls, "展开播控按钮");

    public bool IsTrackToastHoverControls => SelectedTrackToastHoverMode?.Value == TrackToastHoverMode.ShowControls;
    public bool IsTrackToastHoverFullPanel => SelectedTrackToastHoverMode?.Value == TrackToastHoverMode.ShowFullPanel;
    public bool IsTrackToastHoverInfo => SelectedTrackToastHoverMode?.Value == TrackToastHoverMode.ShowInfo;
    public bool IsTrackToastHoverPauseOnly => SelectedTrackToastHoverMode?.Value == TrackToastHoverMode.PauseOnly;

    [RelayCommand]
    private void SelectTrackToastHoverMode(TrackToastHoverMode value)
    {
        if (TrackToastHoverModes.FirstOrDefault(m => m.Value == value) is { } match)
            SelectedTrackToastHoverMode = match;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTrackToastSeekBar))]
    [NotifyPropertyChangedFor(nameof(IsTrackToastSeekWave))]
    private TrackToastSeekStyleOption _selectedTrackToastSeekStyle = new(TrackToastSeekStyle.Bar, "普通进度条");

    public bool IsTrackToastSeekBar => SelectedTrackToastSeekStyle?.Value == TrackToastSeekStyle.Bar;
    public bool IsTrackToastSeekWave => SelectedTrackToastSeekStyle?.Value == TrackToastSeekStyle.Wave;

    [RelayCommand]
    private void SelectTrackToastSeekStyle(TrackToastSeekStyle value)
    {
        if (TrackToastSeekStyles.FirstOrDefault(m => m.Value == value) is { } match)
            SelectedTrackToastSeekStyle = match;
    }
    [ObservableProperty] private bool _trackToastShowInFullscreen;
    [ObservableProperty] private ObservableCollection<MonitorOption> _toastMonitors = [];
    [ObservableProperty] private bool _ignoreBrowserSmtc = true;
    [ObservableProperty] private bool _telemetryEnabled = true;

    public IReadOnlyList<double> TrackToastDurations { get; } = [2, 3, 4, 5, 6, 8];

    // 排列按常用在前；存盘用枚举数字，跟这里的顺序无关
    public IReadOnlyList<TrackToastHoverModeOption> TrackToastHoverModes { get; } =
    [
        new(TrackToastHoverMode.ShowControls, "展开播控按钮"),
        new(TrackToastHoverMode.ShowFullPanel, "展开完整面板"),
        new(TrackToastHoverMode.ShowInfo, "展开歌曲信息"),
        new(TrackToastHoverMode.PauseOnly, "不展开")
    ];

    public IReadOnlyList<ToastDisplayModeOption> TrackToastDisplayModes { get; } =
    [
        new(ToastDisplayMode.OnTrackChange, "仅在切歌时显示"),
        new(ToastDisplayMode.PersistentLyrics, "常驻显示歌词")
    ];

    // 下拉里的顺序：常用在前，"什么都不做"垫底。存盘走枚举数值，跟这里的排列无关，改顺序不动枚举。
    public IReadOnlyList<TrackToastSeekStyleOption> TrackToastSeekStyles { get; } =
    [
        new(TrackToastSeekStyle.Bar, "普通进度条"),
        new(TrackToastSeekStyle.Wave, "波浪线进度条")
    ];

    public IReadOnlyList<TrackToastClickActionOption> TrackToastClickActions { get; } =
    [
        new(TrackToastClickAction.OpenNowPlaying, "打开次元电台"),
        new(TrackToastClickAction.OpenPlayer, "打开播放器"),
        new(TrackToastClickAction.DoNothing, "什么都不做")
    ];

    /// <summary>各屏单独设过的位置，索引即显示器编号；没记的屏跟着共用值走。</summary>
    private readonly Dictionary<int, TrackToastPosition> _toastMonitorPositions = [];

    /// <summary>
    /// 位置预览实际在编的值：单独模式读写当前那块屏，共用模式读写全局值。
    /// 六个定位点、可拖的小胶囊和右上角标签都只认它，免得两套编辑路径各写一半。
    /// </summary>
    public TrackToastPosition ToastEditingPosition
    {
        get => TrackToastPerMonitorPosition && ToastEditingMonitor is { } monitor
            ? _toastMonitorPositions.TryGetValue(monitor.Index, out var stored) ? stored : TrackToastPosition
            : TrackToastPosition;
        set
        {
            if (TrackToastPerMonitorPosition && ToastEditingMonitor is { } monitor)
            {
                if (_toastMonitorPositions.TryGetValue(monitor.Index, out var current) && current == value) return;
                _toastMonitorPositions[monitor.Index] = value;
            }
            else
            {
                TrackToastPosition = value;
                return; // TrackToastPosition 自己会广播 ToastEditingPosition
            }

            RaiseToastEditingChanged();
            ScheduleSave();
        }
    }

    /// <summary>预览画布中间那行提示：单独模式报当前在编哪块屏。</summary>
    public string ToastEditingTargetLabel => ToastEditingMonitor?.Label ?? "主屏";

    public bool IsToastPerMonitorEditing => TrackToastPerMonitorPosition;

    /// <summary>常驻模式下这个时长是卡片走多久缩成歌词条，不是通知能活多久，标题分开写。</summary>
    public string TrackToastDurationLabel =>
        SelectedTrackToastDisplayMode.Value == ToastDisplayMode.PersistentLyrics ? "切歌卡片停留时长" : "通知停留时长";

    /// <summary>正在编的是主屏、桌面歌词开着、又选了底部居中 —— 实际会从顶部弹出，得跟用户说清楚。</summary>
    public bool IsToastHijackedByDesktopLyrics =>
        DesktopLyrics && (!TrackToastPerMonitorPosition || ToastEditingMonitor?.Index == 0)
        && ToastEditingPosition == TrackToastPosition.BottomCenter;

    public string TrackToastPositionLabel => ToastEditingPosition switch
    {
        TrackToastPosition.TopLeft => "左上角",
        TrackToastPosition.TopCenter => "顶部居中",
        TrackToastPosition.TopRight => "右上角",
        TrackToastPosition.BottomLeft => "左下角",
        TrackToastPosition.BottomCenter => "底部居中",
        TrackToastPosition.BottomRight => "右下角",
        _ => "顶部居中"
    };

    public bool IsToastTopLeft => ToastEditingPosition == TrackToastPosition.TopLeft;
    public bool IsToastTopCenter => ToastEditingPosition == TrackToastPosition.TopCenter;
    public bool IsToastTopRight => ToastEditingPosition == TrackToastPosition.TopRight;
    public bool IsToastBottomLeft => ToastEditingPosition == TrackToastPosition.BottomLeft;
    public bool IsToastBottomCenter => ToastEditingPosition == TrackToastPosition.BottomCenter;
    public bool IsToastBottomRight => ToastEditingPosition == TrackToastPosition.BottomRight;

    private void RaiseToastEditingChanged()
    {
        OnPropertyChanged(nameof(ToastEditingPosition));
        OnPropertyChanged(nameof(TrackToastPositionLabel));
        OnPropertyChanged(nameof(IsToastHijackedByDesktopLyrics));
        OnPropertyChanged(nameof(IsToastTopLeft));
        OnPropertyChanged(nameof(IsToastTopCenter));
        OnPropertyChanged(nameof(IsToastTopRight));
        OnPropertyChanged(nameof(IsToastBottomLeft));
        OnPropertyChanged(nameof(IsToastBottomCenter));
        OnPropertyChanged(nameof(IsToastBottomRight));
    }

    /// <summary>在显示器列表里点一块屏 = 位置预览切到那块屏去编。</summary>
    [RelayCommand]
    private void SelectToastEditingMonitor(MonitorOption option)
    {
        foreach (var item in ToastMonitors) item.IsEditing = ReferenceEquals(item, option);
        ToastEditingMonitor = option;
    }

    [RelayCommand]
    private void SelectToastPosition(TrackToastPosition position) => ToastEditingPosition = position;

    [RelayCommand]
    private void PreviewTrackToast()
    {
        // 立刻把当前页面上的通知配置落盘，再按最新设置弹出真实预览。
        Persist();
        (Application.Current?.MainWindow?.DataContext as MainViewModel)?.PreviewTrackToast();
    }

    /// <summary>全局快捷键总开关。</summary>
    [ObservableProperty] private bool _hotkeysEnabled = true;

    /// <summary>全局快捷键列表。</summary>
    [ObservableProperty] private IReadOnlyList<HotkeyItemVm> _hotkeyItems = [];

    /// <summary>
    /// 开机自启动。真值在注册表里，不跟着 settings.json 走 ——
    /// 外面改过注册表，这里读到的就是最新的。
    /// </summary>
    public bool LaunchOnStartup
    {
        get => StartupRegistration.IsEnabled();
        set
        {
            if (value == StartupRegistration.IsEnabled()) return;

            StartupRegistration.Set(value);
            OnPropertyChanged();
        }
    }

    /// <summary>插件自带的设置项。没有插件或者插件不声明设置时就是空的。</summary>
    [ObservableProperty] private IReadOnlyList<PluginSettingsGroup> _pluginGroups = [];

    [ObservableProperty] private PluginSettingsGroup? _selectedPluginGroup;

    [ObservableProperty] private bool _hasPluginSettings;

    /// <summary>关于页显示的版本号，跟着 csproj 的 Version 走。</summary>
    public string AppVersion { get; } = ResolveVersion();

    public string AppTitle => "次元电台 Dimensional Radio";

    public string AppVersionText => $"v{AppVersion}";

    [ObservableProperty] private bool _isCheckingUpdate;

    [ObservableProperty] private bool _hasAvailableUpdate;

    private AppUpdateResult? _availableUpdate;
    private DateTime _lastSilentUpdateCheckUtc;
    private bool _isSilentCheckingUpdate;

    public string CheckUpdateButtonText => IsCheckingUpdate ? "正在检查…" : "检查更新";

    partial void OnIsCheckingUpdateChanged(bool value) => OnPropertyChanged(nameof(CheckUpdateButtonText));

    [ObservableProperty] private string _loadedPluginCountText = "0 个插件";

    /// <summary>
    /// 开发者选项：跳过插件来源校验。开启要过两道高危确认，
    /// 改完立即重载插件；关掉不用确认，直接恢复严格校验。
    /// </summary>
    public bool AllowUnverifiedPlugins
    {
        get => _runtime.Settings.AllowUnverifiedPlugins;
        set
        {
            if (value == _runtime.Settings.AllowUnverifiedPlugins) return;

            if (value)
            {
                // 确认框的 owner 是当前的开发者窗口，弹出来就在最上面，不会被主窗口压住。
                Window? owner = Application.Current.Windows.OfType<Views.DeveloperWindow>().FirstOrDefault()
                    ?? Application.Current.MainWindow;

                var warned = Views.ConfirmWindow.Show(owner, "不校验插件来源",
                    "此为高危选择：开启后插件目录里的任何 DLL 都会被直接加载，不再校验来源和文件哈希。\n请仅导入您信任的DLL，否则可能有安全风险。",
                    "仍然开启");
                if (!warned)
                {
                    OnPropertyChanged();
                    return;
                }

                var again = Views.ConfirmWindow.Show(owner, "再次确认",
                    "插件来源校验关闭后，放进目录的任何 DLL 都会被执行。确定要继续吗？",
                    "确定开启");
                if (!again)
                {
                    OnPropertyChanged();
                    return;
                }

                RadioLog.Warn("开发者选项：插件来源校验已关闭");
            }
            else
            {
                RadioLog.Info("开发者选项：插件来源校验已恢复");
            }

            var settings = _runtime.Settings.Clone();
            settings.AllowUnverifiedPlugins = value;
            _runtime.UpdateSettings(settings);
            OnPropertyChanged();

            // 立即重载，不用重启程序。
            _host.Reload();
        }
    }

    /// <summary>开发者选项：点「高清」角标时把封面参数顶到 toast 并写日志。</summary>
    public bool CoverDebugToast
    {
        get => _runtime.Settings.CoverDebugToast;
        set
        {
            if (value == _runtime.Settings.CoverDebugToast) return;

            var settings = _runtime.Settings.Clone();
            settings.CoverDebugToast = value;
            _runtime.UpdateSettings(settings);
            OnPropertyChanged();
        }
    }

    /// <summary>开发者选项：GPU 异常占用检测开关（默认开启，关闭时弹确认提示）。</summary>
    public bool GpuOverloadGuardEnabled
    {
        get => _runtime.Settings.GpuOverloadGuardEnabled;
        set
        {
            if (value == _runtime.Settings.GpuOverloadGuardEnabled) return;

            if (!value)
            {
                Window? owner = Application.Current.Windows.OfType<Views.DeveloperWindow>().FirstOrDefault()
                    ?? Application.Current.MainWindow;

                var confirmed = Views.ConfirmWindow.Show(owner, "关闭 GPU 异常占用检测",
                    "此项用于检测次元电台持续异常占用 GPU 并自动暂停壁纸与演出。关闭后将不再触发保护提示，确定关闭吗？",
                    "确定关闭");
                if (!confirmed)
                {
                    OnPropertyChanged();
                    return;
                }

                RadioLog.Warn("开发者选项：GPU 异常占用检测已关闭");
            }
            else
            {
                RadioLog.Info("开发者选项：GPU 异常占用检测已开启");
            }

            var settings = _runtime.Settings.Clone();
            settings.GpuOverloadGuardEnabled = value;
            _runtime.UpdateSettings(settings);
            OnPropertyChanged();
        }
    }

    /// <summary>开发者选项：跨卡渲染检测开关（默认开启，关闭时弹确认提示）。</summary>
    public bool GpuTopologyCheckEnabled
    {
        get => _runtime.Settings.GpuTopologyCheckEnabled;
        set
        {
            if (value == _runtime.Settings.GpuTopologyCheckEnabled) return;

            if (!value)
            {
                Window? owner = Application.Current.Windows.OfType<Views.DeveloperWindow>().FirstOrDefault()
                    ?? Application.Current.MainWindow;

                var confirmed = Views.ConfirmWindow.Show(owner, "关闭跨卡渲染检测",
                    "此项用于检测渲染卡和壁纸 / 演出所在显示器的输出卡不一致，并在台式机或笔记本跨卡时提示一次。关闭后将不再检测和提示，确定关闭吗？",
                    "确定关闭");
                if (!confirmed)
                {
                    OnPropertyChanged();
                    return;
                }

                RadioLog.Warn("开发者选项：跨卡渲染检测已关闭");
            }
            else
            {
                RadioLog.Info("开发者选项：跨卡渲染检测已开启");
            }

            var settings = _runtime.Settings.Clone();
            settings.GpuTopologyCheckEnabled = value;
            _runtime.UpdateSettings(settings);
            OnPropertyChanged();

            // 重新打开后不用等下次启动。开发者选项还开着就先记下来，等它关掉再查，
            // 免得跨卡提示叠在开发者小窗上。
            if (!value)
            {
                _gpuTopologyCheckPending = false;
            }
            else if (Application.Current.Windows.OfType<Views.DeveloperWindow>().Any())
            {
                _gpuTopologyCheckPending = true;
            }
            else if (Application.Current is App app)
            {
                app.CheckGpuTopologyNow();
            }
        }
    }

    /// <summary>
    /// 开发者小窗里各插件贡献的项：插件声明 Category=Developer 的设置项。
    /// 每次开窗现收——插件卸载或重载后跟着变，插件不在项就不在。
    /// </summary>
    public IReadOnlyList<PluginSettingVm> DeveloperEntries { get; private set; } = [];

    private void ReloadDeveloperEntries()
    {
        var entries = new List<PluginSettingVm>();
        foreach (var plugin in _host.Loaded)
        {
            foreach (var setting in plugin.Settings.Where(s => s.Category == PluginSettingCategory.Developer))
            {
                var value = _runtime.Settings.GetPluginValue(plugin.Id, setting.Key, setting.DefaultValue);
                entries.Add(new PluginSettingVm(setting, plugin.Id, value,
                    v => ApplyDeveloperSetting(plugin.Id, setting.Key, v)));
            }
        }

        DeveloperEntries = entries;
    }

    /// <summary>开发者小窗改值：走设置页同一条落盘链，桌面面板改完当场重摆。</summary>
    private void ApplyDeveloperSetting(string pluginId, string key, string value)
    {
        // 快照同步：Persist 是拿 _pluginValues 整表覆盖落盘的，不进快照下一笔保存就冲回旧值。
        _pluginValues[$"{pluginId}.{key}"] = value;
        _runtime.Settings.SetPluginValue(pluginId, key, value);
        ScheduleSave();

        foreach (var panel in _host.DesktopPanels.Where(panel => panel.Id == pluginId))
        {
            try
            {
                panel.RefreshPanel();
            }
            catch (Exception exception)
            {
                _host.ReportPluginException(panel, exception, "重置面板");
            }
        }
    }

    /// <summary>开发者工具：打开放插件 DLL 的目录。</summary>
    [RelayCommand]
    private void OpenPluginDirectory()
    {
        Directory.CreateDirectory(AppPaths.PluginDirectory);
        OpenInExplorer(AppPaths.PluginDirectory);
    }

    /// <summary>开发者工具：不等目录监听，立刻重新扫描插件目录。</summary>
    [RelayCommand]
    private void ReloadPlugins()
    {
        _host.Reload();
        ShowCornerToast("扩展已重载");
    }

    /// <summary>关于页连点五次开发者名字进开发者选项，不写在界面上。</summary>
    public void TapDeveloper()
    {
        if (++_developerTaps < 5) return;

        _developerTaps = 0;

        ReloadDeveloperEntries();
        var window = new DeveloperWindow { DataContext = this };
        if (Application.Current.MainWindow is { } owner) window.Owner = owner;
        window.ShowDialog();

        if (_gpuTopologyCheckPending)
        {
            _gpuTopologyCheckPending = false;
            if (Application.Current is App app) app.CheckGpuTopologyNow();
        }
    }

    private int _developerTaps;

    /// <summary>开发者选项里重新打开了跨卡检测，等小窗关掉后再跑，避免提示叠在设置窗上。</summary>
    private bool _gpuTopologyCheckPending;

    private static readonly ColorSchemeOption ImportThemeTile = ColorSchemeOption.CreateImportTile();

    [ObservableProperty] private IReadOnlyList<ColorSchemeOption> _colorSchemes = BuiltInSchemes;
    [ObservableProperty] private IReadOnlyList<ColorSchemeOption> _builtInColorSchemes = BuiltInSchemes;
    [ObservableProperty] private IReadOnlyList<ColorSchemeOption> _themePackages = [];
    [ObservableProperty] private string _appearanceNotice = string.Empty;

    /// <summary>外观页样式包网格数据源：所有已安装样式包 + 永远排在最后的「+ 导入本地样式包」卡片。</summary>
    public IReadOnlyList<ColorSchemeOption> ThemePackageTiles => [.. ThemePackages, ImportThemeTile];

    public bool HasAppearanceNotice => !string.IsNullOrWhiteSpace(AppearanceNotice);
    partial void OnAppearanceNoticeChanged(string value) => OnPropertyChanged(nameof(HasAppearanceNotice));

    partial void OnThemePackagesChanged(IReadOnlyList<ColorSchemeOption> value) =>
        OnPropertyChanged(nameof(ThemePackageTiles));

    /// <summary>内置配色全部来自 Assets/palettes 目录，这里转成外观页的配色预览卡。</summary>
    private static readonly ColorSchemeOption[] BuiltInSchemes = PaletteCatalog.All
        .Select(palette => new ColorSchemeOption(
            palette.Id,
            palette.Label,
            PaletteCatalog.BrushOf(palette, "BgBrush"),
            PaletteCatalog.BrushOf(palette, "PanelBrush"),
            PaletteCatalog.BrushOf(palette, "AccentBrush"),
            PaletteCatalog.BrushOf(palette, "TextBrush")))
        .ToArray();

    [ObservableProperty] private string _colorScheme = "Dark";
    [ObservableProperty] private bool _followCoverAccent;
    [ObservableProperty] private bool _nowPlayingSpectrumFollowCover = true;
    [ObservableProperty] private bool _nowPlayingShowHotComments = true;

    public bool ShowCoverAccentStatus => FollowCoverAccent;
    public bool HasActiveCoverAccent => FollowCoverAccent && !string.IsNullOrWhiteSpace(App.ActiveCoverAccentHex);
    public string CoverAccentStatusText => HasActiveCoverAccent ? "强调色已由封面接管" : "未播放 · 使用所选方案";

    public Brush? ActiveCoverAccentBrush
    {
        get
        {
            var hex = App.ActiveCoverAccentHex;
            if (!FollowCoverAccent || string.IsNullOrWhiteSpace(hex)) return null;
            if (ColorConverter.ConvertFromString(hex) is not Color color) return null;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    private void NotifyCoverAccentStatusChanged()
    {
        OnPropertyChanged(nameof(ShowCoverAccentStatus));
        OnPropertyChanged(nameof(HasActiveCoverAccent));
        OnPropertyChanged(nameof(CoverAccentStatusText));
        OnPropertyChanged(nameof(ActiveCoverAccentBrush));
    }

    [RelayCommand]
    private async Task SelectColorSchemeAsync(ColorSchemeOption? option)
    {
        if (option is null || option.IsImportTile) return;
        if (option.IsOnlineOnly)
        {
            await InstallOrUpdateOnlineThemeAsync(option);
            return;
        }
        if (string.Equals(ColorScheme, option.Id, StringComparison.OrdinalIgnoreCase)) return;
        ColorScheme = option.Id;
    }

    [RelayCommand]
    private async Task UpdateThemePackageAsync(ColorSchemeOption? option)
    {
        if (option is not { OnlineEntry: not null, UpdateAvailable: true }) return;
        await InstallOrUpdateOnlineThemeAsync(option);
    }

    [RelayCommand]
    private void UninstallThemePackage(ColorSchemeOption? option)
    {
        if (option?.Package is not { } pkg) return;
        if (!_busyThemeIds.Add(pkg.Id)) return;

        try
        {
            var entry = option.OnlineEntry?.ToPluginEntry()
                        ?? new PluginEntry(pkg.Id, pkg.Name, string.Empty, pkg.Author, pkg.Version, "theme", string.Empty);
            var clean = _host.Uninstall(entry);
            if (!clean)
            {
                ConfirmWindow.Alert(Application.Current.MainWindow, $"「{pkg.Name}」卸载",
                    "卸载将在重启程序后生效。");
            }
            else
            {
                AppearanceNotice = $"已卸载「{pkg.Name}」";
            }
        }
        finally
        {
            _busyThemeIds.Remove(pkg.Id);
        }
    }

    private IReadOnlyList<ThemeCatalogEntry> _onlineThemes = [];
    private readonly HashSet<string> _busyThemeIds = new(StringComparer.OrdinalIgnoreCase);
    private PluginMirror? _loadedThemesMirror;

    [ObservableProperty] private bool _isLoadingOnlineThemes;
    [ObservableProperty] private string _onlineThemesStatus = string.Empty;

    public bool HasOnlineThemesStatus => !string.IsNullOrWhiteSpace(OnlineThemesStatus);

    partial void OnOnlineThemesStatusChanged(string value) =>
        OnPropertyChanged(nameof(HasOnlineThemesStatus));

    private void EnsureOnlineThemesLoaded()
    {
        var mirror = _runtime.Settings.PluginMirror;
        if (_loadedThemesMirror == mirror && _onlineThemes.Count > 0) return;

        _loadedThemesMirror = mirror;
        _ = LoadOnlineThemesAsync(mirror);
    }

    [RelayCommand]
    private async Task ReloadOnlineThemesAsync()
    {
        _loadedThemesMirror = _runtime.Settings.PluginMirror;
        await LoadOnlineThemesAsync(_runtime.Settings.PluginMirror);
    }

    private async Task LoadOnlineThemesAsync(PluginMirror mirror)
    {
        if (IsLoadingOnlineThemes) return;

        IsLoadingOnlineThemes = true;
        OnlineThemesStatus = "正在同步在线样式包…";

        try
        {
            _onlineThemes = await new ThemeCatalog(mirror).FetchAsync();
            ReloadColorSchemes();

            OnlineThemesStatus = _onlineThemes.Count > 0
                ? $"在线 {_onlineThemes.Count} 个"
                : string.Empty;
        }
        catch (ThemePackageException exception)
        {
            OnlineThemesStatus = $"在线同步失败（{exception.Message}）";
            RadioLog.Warn($"读取在线样式包失败：{exception.Message}");
        }
        finally
        {
            IsLoadingOnlineThemes = false;
        }
    }

    private async Task InstallOrUpdateOnlineThemeAsync(ColorSchemeOption option)
    {
        var themeEntry = option.OnlineEntry;
        if (themeEntry is null || option.Installing || !_busyThemeIds.Add(themeEntry.Id)) return;

        var entry = themeEntry.ToPluginEntry();
        if (!entry.CanDownload)
        {
            _busyThemeIds.Remove(themeEntry.Id);
            if (!string.IsNullOrWhiteSpace(entry.Homepage)) Shell.OpenUrl(entry.Homepage);
            return;
        }

        if (option.IsOnlineOnly && entry.HasLegalNotice)
        {
            var sections = new List<string>();
            if (!string.IsNullOrWhiteSpace(entry.TermsOfUse))
                sections.Add($"## 使用协议\n\n{entry.TermsOfUse.Trim()}");
            if (!string.IsNullOrWhiteSpace(entry.PrivacyPolicy))
                sections.Add($"## 隐私政策\n\n{entry.PrivacyPolicy.Trim()}");

            var content = $"# 安装「{entry.Name}」前请阅读以下条款\n\n" + string.Join("\n\n---\n\n", sections);
            var agreed = TextContentWindow.ShowConsent(
                Application.Current.MainWindow,
                $"「{entry.Name}」使用协议与隐私政策",
                content,
                "同意并安装");
            if (!agreed)
            {
                _busyThemeIds.Remove(themeEntry.Id);
                return;
            }
        }

        option.Installing = true;
        var task = _downloads.Begin($"{(option.UpdateAvailable ? "更新" : "安装")}样式包「{entry.Name}」");
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (!task.IsFinished && !task.Token.IsCancellationRequested) task.Progress = value;
            });
            await _host.InstallAsync(entry, progress, task.Token);
            _downloads.Finish(task, "完成");

            ReloadColorSchemes();
            ColorScheme = $"theme:{entry.Id}";
            AppearanceNotice = option.UpdateAvailable
                ? $"已更新并应用「{entry.Name}」"
                : $"已安装并应用「{entry.Name}」";
        }
        catch (OperationCanceledException) when (task.Token.IsCancellationRequested)
        {
            _downloads.Finish(task, "已取消", cancelled: true);
        }
        catch (PluginInstallException exception)
        {
            RadioLog.Warn($"样式包安装失败：{entry.Name} — {exception.Message}");
            _downloads.Finish(task, "失败", failed: true);
            ConfirmWindow.Alert(Application.Current.MainWindow, $"「{entry.Name}」没有装成", exception.Message);
        }
        catch (UnauthorizedAccessException)
        {
            _downloads.Finish(task, "失败", failed: true);
            ConfirmWindow.Alert(Application.Current.MainWindow, $"「{entry.Name}」没有装成",
                "文件被占用，退出程序后再试。");
        }
        catch (Exception exception)
        {
            RadioLog.Warn($"样式包安装失败：{entry.Name}", exception);
            _downloads.Finish(task, "失败", failed: true);
        }
        finally
        {
            _busyThemeIds.Remove(themeEntry.Id);
            option.Installing = false;
            ReloadColorSchemes();
        }
    }

    [RelayCommand]
    private void OpenThemeGuide() =>
        Shell.OpenUrl("https://github.com/DimensionalRadio/DimensionalRadio-Themes/blob/main/README.md");

    [RelayCommand]
    private void ImportLocalThemePackage()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择本地样式包",
            Filter = "样式包 (*.zip)|*.zip"
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var id = Path.GetFileNameWithoutExtension(dialog.FileName);
            var installed = new ThemePackageStore().Install(dialog.FileName, id);
            ReloadColorSchemes();
            ColorScheme = $"theme:{installed.Id}";
            AppearanceNotice = $"已导入并应用「{installed.Name}」";
        }
        catch (ThemePackageException exception)
        {
            AppearanceNotice = exception.Message;
        }
    }

    public IReadOnlyList<MirrorOption> Mirrors { get; } =
        PluginCatalog.AllMirrors
            .Select(m => new MirrorOption(m, PluginCatalog.GetDisplayName(m)))
            .ToArray();

    [ObservableProperty] private bool _isProbingMirrors;
    [ObservableProperty] private string _mirrorProbeStatus = string.Empty;

    public bool CanProbeMirrors => !IsProbingMirrors;
    public bool HasMirrorProbeStatus => !string.IsNullOrWhiteSpace(MirrorProbeStatus);
    public string ProbeMirrorsButtonText => IsProbingMirrors ? "测速中…" : "测速";

    partial void OnIsProbingMirrorsChanged(bool value)
    {
        OnPropertyChanged(nameof(CanProbeMirrors));
        OnPropertyChanged(nameof(ProbeMirrorsButtonText));
    }

    partial void OnMirrorProbeStatusChanged(string value) => OnPropertyChanged(nameof(HasMirrorProbeStatus));

    [RelayCommand]
    private async Task ProbeMirrorsAsync()
    {
        if (IsProbingMirrors) return;
        IsProbingMirrors = true;
        MirrorProbeStatus = "正在测速仓库线路…";

        try
        {
            var results = await PluginCatalog.ProbeAllMirrorsAsync();
            var current = Mirror;
            var fastest = results
                .Where(r => r.Reachable)
                .OrderBy(r => r.LatencyMs)
                .FirstOrDefault();

            foreach (var option in Mirrors)
            {
                var baseName = PluginCatalog.GetDisplayName(option.Value);
                var probe = results.FirstOrDefault(r => r.Mirror == option.Value);
                option.Label = probe is null
                    ? baseName
                    : probe.Reachable ? $"{baseName} · {probe.LatencyMs} ms" : $"{baseName} · 超时";
            }

            if (fastest is not null)
            {
                Mirror = fastest.Mirror;
                var name = PluginCatalog.GetDisplayName(fastest.Mirror);
                MirrorProbeStatus = fastest.Mirror == current
                    ? $"当前已是最佳线路（{name} · {fastest.LatencyMs} ms）"
                    : $"已切换至最快线路（{name} · {fastest.LatencyMs} ms）";
            }
            else
            {
                MirrorProbeStatus = "线路测速超时，可稍后重试或手动切换";
            }
        }
        finally
        {
            IsProbingMirrors = false;
        }
    }

    [ObservableProperty] private string _thresholdText = "70%";
    [ObservableProperty] private bool _canStartMonitoring;

    // 设置页顶部分区导航：常规 / 壁纸 / 灯光 / 外观 / 通知 / 插件 / 快捷键 / 空间 / 关于
    [ObservableProperty] private bool _showGeneralTab = true;
    [ObservableProperty] private bool _showWallpaperTab;
    [ObservableProperty] private bool _showLightingTab;
    [ObservableProperty] private bool _showAppearanceTab;
    [ObservableProperty] private bool _showNotificationTab;
    [ObservableProperty] private bool _showPluginsTab;
    [ObservableProperty] private bool _showHotkeysTab;
    [ObservableProperty] private bool _showStorageTab;
    [ObservableProperty] private bool _showAboutTab;

    public event EventHandler? OpenPluginCenterRequested;

    // 空间占用统计与清理状态
    [ObservableProperty] private string _storageTotalText = "—";
    [ObservableProperty] private string _storageCleanableText = "暂无可清理项";
    [ObservableProperty] private bool _hasCleanableStorage;
    [ObservableProperty] private bool _isScanningStorage;
    [ObservableProperty] private string _storageActionNotice = string.Empty;
    public bool HasStorageActionNotice => !string.IsNullOrWhiteSpace(StorageActionNotice);
    partial void OnStorageActionNoticeChanged(string value) => OnPropertyChanged(nameof(HasStorageActionNotice));
    [ObservableProperty] private IReadOnlyList<StorageCategoryVm> _storageCategories = [];
    [ObservableProperty] private IReadOnlyList<StorageRingSegment> _storageRingSegments = [];

    [RelayCommand]
    private void SelectGeneral()
    {
        ShowGeneralTab = true;
        ShowWallpaperTab = false;
        ShowLightingTab = false;
        ShowAppearanceTab = false;
        ShowNotificationTab = false;
        ShowPluginsTab = false;
        ShowHotkeysTab = false;
        ShowStorageTab = false;
        ShowAboutTab = false;
    }

    [RelayCommand]
    private void SelectWallpaper()
    {
        ShowGeneralTab = false;
        ShowWallpaperTab = true;
        ShowLightingTab = false;
        ShowAppearanceTab = false;
        ShowNotificationTab = false;
        ShowPluginsTab = false;
        ShowHotkeysTab = false;
        ShowStorageTab = false;
        ShowAboutTab = false;
    }

    [RelayCommand]
    private void SelectLighting()
    {
        ShowGeneralTab = false;
        ShowWallpaperTab = false;
        ShowLightingTab = true;
        ShowAppearanceTab = false;
        ShowNotificationTab = false;
        ShowPluginsTab = false;
        ShowHotkeysTab = false;
        ShowStorageTab = false;
        ShowAboutTab = false;
    }

    private Views.QualityCompareWindow? _qualityCompareWindow;

    [RelayCommand]
    private async Task OpenQualityCompareAsync()
    {
        if (_qualityCompareWindow is { IsLoaded: true })
        {
            if (_qualityCompareWindow.WindowState == WindowState.Minimized)
                _qualityCompareWindow.WindowState = WindowState.Normal;
            _qualityCompareWindow.Activate();
            return;
        }

        // 等上一扇对比窗的 libmpv 在销毁句柄前彻底释放完毕，避免重开时撞上未退出的 D3D11 实例。
        await Views.QualityCompareWindow.WaitPendingCleanupAsync();

        var window = new Views.QualityCompareWindow(_runtime, ApplyQualityFromCompare)
        {
            Owner = Application.Current.MainWindow
        };
        window.Closed += (_, _) => _qualityCompareWindow = null;
        _qualityCompareWindow = window;
        window.Show();
    }

    private void ApplyQualityFromCompare(MpvQualityOptions quality)
    {
        _suppress = true;
        EnableVsr = quality.EnableVsr;
        EnableIntelVsr = quality.EnableIntelVsr;
        EnableFsr = quality.EnableFsr;
        EnableAnime4K = quality.EnableAnime4K;
        EnableRtxHdr = quality.EnableRtxHdr;
        EnableNis = quality.EnableNis;
        EnableDeband = quality.EnableDeband;
        EnableIccColorManagement = quality.EnableIccColorManagement;
        _suppress = false;
        ScheduleSave();
    }

    [RelayCommand]
    private void SelectAppearance()
    {
        ShowGeneralTab = false;
        ShowWallpaperTab = false;
        ShowLightingTab = false;
        ShowAppearanceTab = true;
        ShowNotificationTab = false;
        ShowPluginsTab = false;
        ShowHotkeysTab = false;
        ShowStorageTab = false;
        ShowAboutTab = false;
        EnsureOnlineThemesLoaded();
    }

    [RelayCommand]
    private void SelectNotification()
    {
        ShowGeneralTab = false;
        ShowWallpaperTab = false;
        ShowLightingTab = false;
        ShowAppearanceTab = false;
        ShowNotificationTab = true;
        ShowPluginsTab = false;
        ShowHotkeysTab = false;
        ShowStorageTab = false;
        ShowAboutTab = false;
    }

    [RelayCommand]
    private void SelectPlugins()
    {
        ShowGeneralTab = false;
        ShowWallpaperTab = false;
        ShowLightingTab = false;
        ShowAppearanceTab = false;
        ShowNotificationTab = false;
        ShowPluginsTab = true;
        ShowHotkeysTab = false;
        ShowStorageTab = false;
        ShowAboutTab = false;
    }

    [RelayCommand]
    private void SelectHotkeys()
    {
        ShowGeneralTab = false;
        ShowWallpaperTab = false;
        ShowLightingTab = false;
        ShowAppearanceTab = false;
        ShowNotificationTab = false;
        ShowPluginsTab = false;
        ShowHotkeysTab = true;
        ShowStorageTab = false;
        ShowAboutTab = false;
    }

    [RelayCommand]
    private void SelectStorage()
    {
        ShowGeneralTab = false;
        ShowWallpaperTab = false;
        ShowLightingTab = false;
        ShowAppearanceTab = false;
        ShowNotificationTab = false;
        ShowPluginsTab = false;
        ShowHotkeysTab = false;
        ShowStorageTab = true;
        ShowAboutTab = false;
        _ = RefreshStorageAsync();
    }

    [RelayCommand]
    private void SelectAbout()
    {
        ShowGeneralTab = false;
        ShowWallpaperTab = false;
        ShowLightingTab = false;
        ShowAppearanceTab = false;
        ShowNotificationTab = false;
        ShowPluginsTab = false;
        ShowHotkeysTab = false;
        ShowStorageTab = false;
        ShowAboutTab = true;
    }

    [RelayCommand]
    private async Task RefreshStorageAsync()
    {
        if (IsScanningStorage) return;
        IsScanningStorage = true;

        try
        {
            var snapshot = await Task.Run(() => StorageAnalyzer.Scan(_runtime));
            StorageTotalText = StorageCategoryVm.FormatBytes(snapshot.TotalBytes);
            HasCleanableStorage = snapshot.CleanableBytes > 0;
            StorageCleanableText = snapshot.CleanableBytes > 0
                ? $"可释放 {StorageCategoryVm.FormatBytes(snapshot.CleanableBytes)}"
                : "暂无可清理项";
            StorageCategories = snapshot.Categories;
            StorageRingSegments = snapshot.Segments;
        }
        finally
        {
            IsScanningStorage = false;
        }
    }

    [RelayCommand]
    private async Task StorageCategoryActionAsync(StorageCategoryVm? category)
    {
        if (category is null || !category.HasAction) return;

        if (category.Id == StorageAnalyzer.CategoryRuntime)
        {
            OpenPluginCenterRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (category.Id == StorageAnalyzer.CategoryVideos)
        {
            var window = new VideoManagerWindow(_runtime, _host);
            if (Application.Current.MainWindow is { } owner) window.Owner = owner;
            window.ShowDialog();
            if (window.HasChanges) await RefreshStorageAsync();
            return;
        }

        if (IsScanningStorage) return;
        IsScanningStorage = true;

        try
        {
            var freed = await Task.Run(() => StorageAnalyzer.CleanCategory(_runtime, category.Id));
            StorageActionNotice = freed > 0
                ? $"已清理「{category.Name}」，释放 {StorageCategoryVm.FormatBytes(freed)}"
                : $"「{category.Name}」没有可删除的文件";
        }
        finally
        {
            IsScanningStorage = false;
        }

        await RefreshStorageAsync();
    }

    [RelayCommand]
    private async Task CleanAllStorageAsync()
    {
        if (!HasCleanableStorage || IsScanningStorage) return;
        IsScanningStorage = true;

        try
        {
            var freed = await Task.Run(() => StorageAnalyzer.CleanAll(_runtime));
            StorageActionNotice = freed > 0
                ? $"已清理全部可清理项，共释放 {StorageCategoryVm.FormatBytes(freed)}"
                : "没有可删除的文件";
        }
        finally
        {
            IsScanningStorage = false;
        }

        await RefreshStorageAsync();
    }

    public void UpdateHotkey(HotkeyItemVm item, string gesture)
    {
        item.IsRecording = false;
        item.Gesture = gesture;
        ApplyAndSaveHotkeys();
    }

    [RelayCommand]
    private void ClearHotkey(HotkeyItemVm item)
    {
        item.IsRecording = false;
        item.Gesture = string.Empty;
        ApplyAndSaveHotkeys();
    }

    [RelayCommand]
    private void ResetHotkeys()
    {
        foreach (var item in HotkeyItems)
        {
            item.IsRecording = false;
            item.Gesture = item.DefaultGesture;
        }

        ApplyAndSaveHotkeys();
    }

    private void ApplyAndSaveHotkeys()
    {
        var map = HotkeyItems.ToDictionary(item => item.Id, item => item.Gesture, StringComparer.OrdinalIgnoreCase);
        var failed = App.Hotkeys?.Apply(HotkeysEnabled, map);
        foreach (var item in HotkeyItems)
            item.IsConflict = HotkeysEnabled && failed is not null && failed.Contains(item.Id);

        ScheduleSave();
    }

    partial void OnHotkeysEnabledChanged(bool value)
    {
        if (_suppress) return;
        ApplyAndSaveHotkeys();
    }

    [RelayCommand]
    private void SelectPluginGroup(PluginSettingsGroup group) => SelectedPluginGroup = group;

    partial void OnSelectedPluginGroupChanged(PluginSettingsGroup? value)
    {
        foreach (var group in PluginGroups)
            group.IsSelected = ReferenceEquals(group, value);
    }

    /// <summary>全局搜索选中扩展或某条扩展设置时，通知宿主跳转到扩展中心并滑出对应抽屉。</summary>
    public event EventHandler<string>? OpenExtensionDrawerRequested;

    public PluginSettingsGroup? FindPluginGroup(string? pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId)) return null;
        if (PluginGroups.Count == 0 && _host.Loaded.Count > 0) Refresh();
        return PluginGroups.FirstOrDefault(g => string.Equals(g.Id, pluginId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>从扩展中心点齿轮跳过来时，切到「插件」分区并选中目标插件。</summary>
    public void FocusPlugin(string pluginId)
    {
        SelectPlugins();
        var match = PluginGroups.FirstOrDefault(g => string.Equals(g.Id, pluginId, StringComparison.OrdinalIgnoreCase));
        if (match is not null) SelectedPluginGroup = match;
    }

    [RelayCommand]
    private void StartMonitoring()
    {
        _runtime.StartMonitoring();
        CanStartMonitoring = !_runtime.IsMonitoring;
    }

    /// <summary>改一下就存一下。拖动滑块时连续变化，用 350 毫秒的间隔合并，避免反复写文件。</summary>
    private void ScheduleSave()
    {
        if (_suppress) return;

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Persist()
    {
        if (_suppress) return;
        if (Cooldown < 0) Cooldown = 0;

        // 拿起当前设置拷一份再改。整份替换的话，这里没列的字段
        // （比如预览播放器的音量）会被当成默认值一起写回去。
        var settings = _runtime.Settings.Clone();

        settings.EnableVsr = EnableVsr;
        settings.EnableIntelVsr = EnableIntelVsr;
        settings.EnableFsr = EnableFsr;
        settings.EnableAnime4K = EnableAnime4K;
        settings.EnableRtxHdr = EnableRtxHdr;
        settings.EnableNis = EnableNis;
        settings.EnableDeband = EnableDeband;
        settings.EnableIccColorManagement = EnableIccColorManagement;
        var wallpaperMonitors = WallpaperMonitorOptions.Where(m => m.IsSelected).Select(m => m.Index).Order().ToList();
        if (wallpaperMonitors.Count == 0) wallpaperMonitors.Add(0);
        settings.WallpaperMonitors = wallpaperMonitors;
        settings.WallpaperMonitor = wallpaperMonitors[0];
        settings.WallpaperScaleMode = SelectedWallpaperScaleMode?.Value ?? WallpaperScaleMode.Fill;
        settings.WallpaperTransition = SelectedWallpaperTransition?.Value ?? WallpaperTransitionStyle.Fade;
        settings.WallpaperVideoLoadMode = SelectedWallpaperVideoLoadMode?.Value ?? WallpaperVideoLoadMode.MemoryCache;
        settings.WallpaperDisableWindowsTransition = WallpaperDisableWindowsTransition;
        settings.WallpaperOverrideDesktop = WallpaperOverrideDesktop;
        settings.WallpaperOverrideLockScreen = WallpaperOverrideLockScreen;
        settings.CloseBehavior = SelectedCloseBehavior?.Value ?? WindowCloseBehavior.Ask;
        settings.AutoSwitchEnabled = AutoSwitch;
        settings.ConfidenceThreshold = Math.Clamp(Threshold, 0.5, 1.0);
        settings.CooldownSeconds = Cooldown;
        settings.MonitorOnStartup = MonitorOnStartup;
        settings.UsePlaybackSupplement = UsePlaybackSupplement;
        settings.EnhanceCoverArtwork = EnhanceCoverArtwork;
        settings.ProgressLeadMs = (int)Math.Round(ProgressLeadMs);
        settings.PluginMirror = Mirror;
        settings.ColorScheme = ColorScheme;
        settings.FollowCoverAccent = FollowCoverAccent;
        settings.NowPlayingSpectrumFollowCover = NowPlayingSpectrumFollowCover;
        settings.NowPlayingShowHotComments = NowPlayingShowHotComments;
        settings.DownloadDirectory = DownloadDirectory.Trim();
        settings.CleanUnusedVideos = CleanUnusedVideos;
        settings.CleanUnusedWebWallpapers = CleanUnusedWebWallpapers;
        settings.CleanOldLogs = CleanOldLogs;
        settings.TaskbarCover = TaskbarCover;
        settings.DesktopLyrics = DesktopLyrics;
        settings.DesktopLyricsTranslation = DesktopLyricsTranslation;
        settings.DesktopLyricsRomanization = DesktopLyricsRomanization;
        settings.DesktopLyricsScan = DesktopLyricsScan;
        settings.DesktopLyricsAutoInverse = DesktopLyricsAutoInverse;
        settings.TaskbarControllerEnabled = TaskbarControllerEnabled;
        settings.TaskbarControllerShowLyrics = TaskbarControllerShowLyrics;
        settings.TaskbarControllerLocked = TaskbarControllerLocked;
        settings.TaskbarControllerPosition = TaskbarControllerPosition;
        settings.TaskbarControllerCoverProgress = TaskbarControllerCoverProgress;
        settings.TaskbarControllerCoverHover = TaskbarControllerCoverHover;
        settings.TaskbarControllerCoverClickAction = TaskbarControllerCoverClickAction;
        if (_resetTaskbarOffsetPending)
        {
            settings.TaskbarControllerOffsetX = 0;
            _resetTaskbarOffsetPending = false;
        }
        var pauseMode = SelectedWallpaperPauseMode?.Value ?? WallpaperPauseMode.Fullscreen;
        settings.WallpaperPauseMode = pauseMode;
        settings.PauseOnFullscreen = pauseMode != WallpaperPauseMode.Off;
        settings.PauseOnBattery = PauseOnBattery;
        settings.WallpaperPauseAction = WallpaperPauseAction;
        settings.LightingTakeoverEnabled = LightingTakeoverEnabled;
        settings.WallpaperLightingEnabled = WallpaperLightingEnabled;
        settings.BuiltinLightingMode = SelectedBuiltinLightingMode?.Value ?? BuiltinLightingMode.AccentPulse;
        settings.WallpaperLightingIcue = WallpaperLightingIcue;
        settings.WallpaperLightingChroma = WallpaperLightingChroma;
        settings.WallpaperLightingAsus = WallpaperLightingAsus;
        settings.WallpaperLightingMaxsun = WallpaperLightingMaxsun;
        settings.WallpaperLightingColorful = WallpaperLightingColorful;
        settings.WallpaperLightingJginyue = WallpaperLightingJginyue;
        settings.WallpaperLightingKeyboard = WallpaperLightingKeyboard;
        settings.WallpaperLightingClevo = WallpaperLightingClevo;
        settings.WallpaperLightingAutoOff = WallpaperLightingAutoOff;
        settings.WallpaperLightingWindows = WallpaperLightingWindows;
        settings.WallpaperAudioEnabled = WallpaperAudioEnabled;
        settings.WallpaperVolume = Math.Clamp(WallpaperVolume, 0, 100);
        settings.TrackToastEnabled = TrackToastEnabled;
        settings.TrackToastDisplayMode = SelectedTrackToastDisplayMode?.Value ?? ToastDisplayMode.OnTrackChange;
        settings.TrackToastClickAction = SelectedTrackToastClickAction?.Value ?? TrackToastClickAction.OpenNowPlaying;
        settings.TrackToastDurationSeconds = TrackToastDurationSeconds;
        settings.TrackToastPosition = TrackToastPosition;
        settings.TrackToastPerMonitorPosition = TrackToastPerMonitorPosition;
        settings.TrackToastMonitorPositions = new Dictionary<int, TrackToastPosition>(_toastMonitorPositions);
        settings.TrackToastHoverMode = SelectedTrackToastHoverMode?.Value ?? TrackToastHoverMode.ShowControls;
        settings.TrackToastSeekStyle = SelectedTrackToastSeekStyle.Value;
        settings.TrackToastShowInFullscreen = TrackToastShowInFullscreen;
        var selectedMonitors = ToastMonitors.Where(m => m.IsSelected).Select(m => m.Index).ToList();
        settings.TrackToastMonitors = selectedMonitors.Count > 0 ? selectedMonitors : [0];
        settings.IgnoreBrowserSmtc = IgnoreBrowserSmtc;
        var smtcSources = new Dictionary<string, SmtcSourceConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in settings.SmtcSources)
            smtcSources[key] = value.Clone();
        foreach (var item in SmtcSourceItems)
            smtcSources[item.SourceKey] = item.ToConfig();
        settings.SmtcSources = smtcSources;
        settings.TelemetryEnabled = TelemetryEnabled;
        settings.HotkeysEnabled = HotkeysEnabled;
        settings.Hotkeys = HotkeyItems.ToDictionary(item => item.Id, item => item.Gesture, StringComparer.OrdinalIgnoreCase);
        settings.PluginValues = new Dictionary<string, string>(_pluginValues, StringComparer.OrdinalIgnoreCase);

        _runtime.UpdateSettings(settings);

        RadioLog.Info($"设置已保存：自动切换={AutoSwitch} 冷却={Cooldown} 配色={ColorScheme} 阈值={Threshold:P0}");
    }

    /// <summary>挑壁纸下载目录。选完就存，已经下好的文件不搬。</summary>
    [RelayCommand]
    private void BrowseDownloadDirectory()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选壁纸下载目录",
            InitialDirectory = _runtime.Settings.VideoDirectory
        };

        if (dialog.ShowDialog() != true) return;

        DownloadDirectory = dialog.FolderName;
    }

    /// <summary>选一个视频、图片或网页当桌面默认场景。</summary>
    [RelayCommand]
    private async Task BrowseDefaultSceneAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择桌面默认场景",
            Filter = WallpaperSource.BuildDialogFilter()
        };

        if (dialog.ShowDialog() != true) return;

        var selectedPath = dialog.FileName;
        if (selectedPath.EndsWith(WebWallpaperPackager.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var imported = PackageImportConfirm.PrepareUserWebPack(Application.Current.MainWindow, selectedPath);
                if (imported is null) return;
                selectedPath = imported;
            }
            catch (Exception exception)
            {
                DefaultSceneNotice = $"导入 .drweb 失败：{exception.Message}";
                return;
            }
        }

        var (type, resolvedPath, projectTitle) = WallpaperSource.ResolveSelection(selectedPath);
        var title = string.IsNullOrWhiteSpace(projectTitle) ? Path.GetFileNameWithoutExtension(resolvedPath) : projectTitle;
        var error = await _runtime.SetDefaultSceneAsync(resolvedPath, type, title);
        if (error is not null)
        {
            DefaultSceneNotice = error;
            return;
        }

        DefaultScenePath = resolvedPath;
        DefaultSceneTitle = title;
        DefaultSceneNotice = $"已设为「{title}」";
    }

    /// <summary>清掉桌面默认场景，当前正贴着它的话收回系统壁纸。</summary>
    [RelayCommand]
    private async Task ClearDefaultSceneAsync()
    {
        var error = await _runtime.ClearDefaultSceneAsync();
        if (error is not null)
        {
            DefaultSceneNotice = error;
            return;
        }

        DefaultScenePath = string.Empty;
        DefaultSceneTitle = string.Empty;
        DefaultSceneNotice = "已清除桌面默认场景";
    }

    [RelayCommand]
    private void OpenDataFolder() => OpenInExplorer(AppPaths.Root);

    [RelayCommand]
    private void OpenLogFolder() => OpenInExplorer(AppPaths.LogDirectory);

    [ObservableProperty] private bool _exportingDiagnostics;
    partial void OnExportingDiagnosticsChanged(bool value) => ExportDiagnosticsCommand.NotifyCanExecuteChanged();
    private bool CanExportDiagnostics() => !ExportingDiagnostics;

    /// <summary>一键把日志、最近崩溃转储、插件清单和当前状态打成 zip，方便用户直接发回来排查。</summary>
    [RelayCommand(CanExecute = nameof(CanExportDiagnostics))]
    private async Task ExportDiagnosticsAsync()
    {
        ExportingDiagnostics = true;
        try
        {
            var path = await Task.Run(() => DiagnosticsExporter.Export(ResolveVersion(), BuildDiagnosticsSummary()));
            RadioLog.Info($"已导出诊断包：{path}");
            ShowCornerToast("诊断包已导出");
            OpenInExplorer(Path.GetDirectoryName(path)!);
        }
        catch (Exception exception)
        {
            RadioLog.Warn("导出诊断包失败", exception);
            ShowCornerToast("诊断包导出失败");
        }
        finally
        {
            ExportingDiagnostics = false;
        }
    }

    private List<string> BuildDiagnosticsSummary()
    {
        var lines = new List<string> { "== 显示器 ==" };
        foreach (var monitor in Monitors.All())
            lines.Add($"  {monitor.Index}: {monitor.Label}");
        var layout = DisplayLayout.Snapshot();
        lines.Add($"  布局：{DisplayLayout.Describe(layout)}（{(DisplayLayout.HasMixedRefreshRates(layout) ? "混合刷新率" : "单一刷新率")}）");
        lines.Add($"  壁纸恢复：{_runtime.DescribeWallpaperDisplayStatus()}");

        lines.Add("== 运行状态 ==");
        lines.Add($"  {Core.Diagnostics.RuntimeHealthProbe.Describe()}");

        lines.Add("== 设置摘要 ==");
        var settings = _runtime.Settings;
        lines.Add($"  仓库线路：{settings.PluginMirror}");
        lines.Add($"  壁纸显示器：{string.Join(",", settings.EffectiveWallpaperMonitors())}");
        lines.Add($"  演出启用：{settings.ShowEnabled} / 显示器：{string.Join(",", settings.EffectiveShowMonitors())}");
        lines.Add($"  统计开关：{settings.TelemetryEnabled} / 不校验插件来源：{settings.AllowUnverifiedPlugins}");

        lines.Add("== 插件 ==");
        lines.Add($"  安全模式：{_host.SafeMode}");
        lines.Add($"  开发者热重载监听：{(_host.DeveloperWatchActive ? "开启" : "关闭")}");
        lines.Add($"  已加载（{_host.Loaded.Count}）：");
        foreach (var plugin in _host.Loaded)
        {
            var flags = new List<string> { _host.IsPluginEnabled(plugin.Id) ? "启用" : "停用" };
            if (_host.IsPluginAutoDisabled(plugin.Id)) flags.Add("重复崩溃自动停用");
            lines.Add($"  {plugin.Id} | {plugin.Name} | v{plugin.Version} | {string.Join(" / ", flags)}");
        }

        lines.Add($"  核验失败（{_host.Rejected.Count}）：");
        foreach (var rejected in _host.Rejected)
            lines.Add($"  {rejected.FileName} | {rejected.Reason}");

        lines.Add($"  安全策略停用（{_host.SecurityBlocked.Count}）：");
        foreach (var blocked in _host.SecurityBlocked)
            lines.Add($"  {blocked.Id} | v{blocked.Version} | {blocked.Reason}");

        return lines;
    }

    public void Refresh()
    {
        _suppress = true;

        var settings = _runtime.Settings;

        EnableVsr = settings.EnableVsr;
        EnableIntelVsr = settings.EnableIntelVsr;
        EnableFsr = settings.EnableFsr;
        EnableAnime4K = settings.EnableAnime4K;
        EnableRtxHdr = settings.EnableRtxHdr;
        EnableNis = settings.EnableNis;
        EnableDeband = settings.EnableDeband;
        EnableIccColorManagement = settings.EnableIccColorManagement;

        // 显示器可能拔了或者插了新的，重建列表；勾的屏不在了就去掉，一块不剩退回主屏。
        WallpaperMonitors = Monitors.All();
        var configuredWallpaperMonitors = settings.EffectiveWallpaperMonitors().ToHashSet();
        WallpaperMonitorOptions = new ObservableCollection<MonitorOption>(
            WallpaperMonitors.Select(m => new MonitorOption(
                m.Index, m.Label, configuredWallpaperMonitors.Contains(m.Index), OnWallpaperMonitorToggled)));
        if (WallpaperMonitorOptions.Count > 0 && WallpaperMonitorOptions.All(m => !m.IsSelected))
            WallpaperMonitorOptions[0].IsSelected = true;
        SelectedWallpaperScaleMode = WallpaperScaleModes.FirstOrDefault(m => m.Value == settings.WallpaperScaleMode)
            ?? WallpaperScaleModes[0];
        SelectedWallpaperTransition = WallpaperTransitions.FirstOrDefault(m => m.Value == settings.WallpaperTransition)
            ?? WallpaperTransitions[1];
        SelectedWallpaperVideoLoadMode = WallpaperVideoLoadModes.FirstOrDefault(m => m.Value == settings.WallpaperVideoLoadMode)
            ?? WallpaperVideoLoadModes[0];
        WallpaperDisableWindowsTransition = settings.WallpaperDisableWindowsTransition;
        WallpaperOverrideDesktop = settings.WallpaperOverrideDesktop;
        WallpaperOverrideLockScreen = settings.WallpaperOverrideLockScreen;
        SelectedCloseBehavior = CloseBehaviorOptions.FirstOrDefault(m => m.Value == settings.CloseBehavior)
            ?? CloseBehaviorOptions[0];

        AutoSwitch = settings.AutoSwitchEnabled;
        Threshold = settings.ConfidenceThreshold;
        Cooldown = settings.CooldownSeconds;
        MonitorOnStartup = settings.MonitorOnStartup;
        UsePlaybackSupplement = settings.UsePlaybackSupplement;
        EnhanceCoverArtwork = settings.EnhanceCoverArtwork;
        ProgressLeadMs = settings.ProgressLeadMs;
        Mirror = settings.PluginMirror;
        ColorScheme = settings.ColorScheme;
        FollowCoverAccent = settings.FollowCoverAccent;
        NowPlayingSpectrumFollowCover = settings.NowPlayingSpectrumFollowCover;
        NowPlayingShowHotComments = settings.NowPlayingShowHotComments;
        DownloadDirectory = settings.DownloadDirectory;
        CleanUnusedVideos = settings.CleanUnusedVideos;
        CleanUnusedWebWallpapers = settings.CleanUnusedWebWallpapers;
        CleanOldLogs = settings.CleanOldLogs;
        TaskbarCover = settings.TaskbarCover;
        DesktopLyrics = settings.DesktopLyrics;
        DesktopLyricsTranslation = settings.DesktopLyricsTranslation;
        DesktopLyricsRomanization = settings.DesktopLyricsRomanization;
        DesktopLyricsScan = settings.DesktopLyricsScan;
        DesktopLyricsAutoInverse = settings.DesktopLyricsAutoInverse;
        TaskbarControllerEnabled = settings.TaskbarControllerEnabled;
        TaskbarControllerShowLyrics = settings.TaskbarControllerShowLyrics;
        TaskbarControllerLocked = settings.TaskbarControllerLocked;
        TaskbarControllerPosition = settings.TaskbarControllerPosition;
        TaskbarControllerCoverProgress = settings.TaskbarControllerCoverProgress;
        TaskbarControllerCoverHover = settings.TaskbarControllerCoverHover;
        TaskbarControllerCoverClickAction = settings.TaskbarControllerCoverClickAction == TrackToastClickAction.OpenPlayer
            ? TrackToastClickAction.OpenPlayer
            : TrackToastClickAction.OpenNowPlaying;
        SelectedWallpaperPauseMode = WallpaperPauseModes.FirstOrDefault(m => m.Value == settings.WallpaperPauseMode)
            ?? WallpaperPauseModes[1];
        PauseOnBattery = settings.PauseOnBattery;
        WallpaperPauseAction = settings.WallpaperPauseAction;
        RefreshLightingStatus();
        LightingTakeoverEnabled = settings.LightingTakeoverEnabled;
        WallpaperLightingEnabled = settings.WallpaperLightingEnabled;
        SelectedBuiltinLightingMode = BuiltinLightingModes.FirstOrDefault(m => m.Value == settings.BuiltinLightingMode)
            ?? BuiltinLightingModes[1];
        WallpaperLightingIcue = settings.WallpaperLightingIcue;
        WallpaperLightingChroma = settings.WallpaperLightingChroma;
        WallpaperLightingAsus = settings.WallpaperLightingAsus;
        WallpaperLightingMaxsun = settings.WallpaperLightingMaxsun;
        WallpaperLightingColorful = settings.WallpaperLightingColorful;
        WallpaperLightingJginyue = settings.WallpaperLightingJginyue;
        WallpaperLightingKeyboard = settings.WallpaperLightingKeyboard;
        WallpaperLightingClevo = settings.WallpaperLightingClevo;
        WallpaperLightingAutoOff = settings.WallpaperLightingAutoOff;
        WallpaperLightingWindows = settings.WallpaperLightingWindows;
        WallpaperAudioEnabled = settings.WallpaperAudioEnabled;
        WallpaperVolume = Math.Clamp(settings.WallpaperVolume, 0, 100);
        DefaultScenePath = settings.DefaultScenePath;
        DefaultSceneTitle = settings.DefaultSceneTitle;
        TrackToastEnabled = settings.TrackToastEnabled;
        SelectedTrackToastDisplayMode = TrackToastDisplayModes.FirstOrDefault(m => m.Value == settings.TrackToastDisplayMode)
            ?? TrackToastDisplayModes[0];
        SelectedTrackToastClickAction = TrackToastClickActions.FirstOrDefault(a => a.Value == settings.TrackToastClickAction)
            ?? TrackToastClickActions[0];
        TrackToastDurationSeconds = TrackToastDurations.Contains(settings.TrackToastDurationSeconds)
            ? settings.TrackToastDurationSeconds
            : 4.0;
        TrackToastPosition = settings.TrackToastPosition;
        _toastMonitorPositions.Clear();
        foreach (var (index, position) in settings.TrackToastMonitorPositions) _toastMonitorPositions[index] = position;
        SelectedTrackToastHoverMode = TrackToastHoverModes.FirstOrDefault(m => m.Value == settings.TrackToastHoverMode)
            ?? TrackToastHoverModes[0];
        SelectedTrackToastSeekStyle = TrackToastSeekStyles.FirstOrDefault(s => s.Value == settings.TrackToastSeekStyle)
            ?? TrackToastSeekStyles[0];
        TrackToastShowInFullscreen = settings.TrackToastShowInFullscreen;

        var configuredMonitors = settings.TrackToastMonitors.Count > 0
            ? settings.TrackToastMonitors.ToHashSet()
            : [0];
        ToastMonitors = new ObservableCollection<MonitorOption>(
            WallpaperMonitors.Select(m => new MonitorOption(
                m.Index, m.Label, configuredMonitors.Contains(m.Index), OnToastMonitorToggled)));

        // 列表是重建的，编辑目标按编号重新落到新对象上，别让位置预览指向已经扔掉的选项
        var editingIndex = ToastEditingMonitor?.Index ?? -1;
        ToastEditingMonitor = null;
        var editing = ToastMonitors.FirstOrDefault(m => m.Index == editingIndex)
                      ?? ToastMonitors.FirstOrDefault(m => m.IsSelected)
                      ?? ToastMonitors.FirstOrDefault();
        if (editing is not null) SelectToastEditingMonitor(editing);
        TrackToastPerMonitorPosition = settings.TrackToastPerMonitorPosition;

        IgnoreBrowserSmtc = settings.IgnoreBrowserSmtc;
        ReloadSmtcSourceItems(settings);
        TelemetryEnabled = settings.TelemetryEnabled;
        HotkeysEnabled = settings.HotkeysEnabled;

        var failedHotkeys = App.Hotkeys?.FailedIds;
        HotkeyItems = GlobalHotkeyManager.Definitions
            .Select(def =>
            {
                var gesture = settings.Hotkeys.TryGetValue(def.Id, out var stored) ? stored : def.DefaultGesture;
                var conflict = settings.HotkeysEnabled && failedHotkeys is not null && failedHotkeys.Contains(def.Id);
                return new HotkeyItemVm(def.Id, def.Label, def.DefaultGesture, gesture, conflict);
            })
            .ToArray();

        // 注册表可能被外面动过，每次进来重新读一遍。
        OnPropertyChanged(nameof(LaunchOnStartup));
        ReloadColorSchemes();

        // 设置里存的那套配色可能已经不在了（比如拆成样式包还没装），先退回默认，退出 suppress 后再应用。
        if (ColorSchemes.All(option => option.Id != ColorScheme)) ColorScheme = DefaultColorScheme;

        CanStartMonitoring = !_runtime.IsMonitoring;

        _pluginValues.Clear();
        foreach (var (key, value) in settings.PluginValues) _pluginValues[key] = value;
        ReloadPluginSettings();

        _suppress = false;

        // 上面兜过底就把默认写回去，下次启动不用再兜一次。
        if (ColorScheme != settings.ColorScheme)
        {
            App.ApplyColorScheme(ColorScheme);
            ScheduleSave();
        }
    }

    /// <summary>把每个插件的设置项包成界面对象。初始值直接从存储里取，没存过就用插件声明的默认值。</summary>
    private void ReloadPluginSettings()
    {
        var groups = new List<PluginSettingsGroup>();

        foreach (var plugin in _host.Loaded)
        {
            var items = plugin.Settings
                .Select(setting =>
                {
                    var key = $"{plugin.Id}.{setting.Key}";
                    var value = _pluginValues.TryGetValue(key, out var stored) ? stored : setting.DefaultValue;
                    var migrated = NormalizeLegacySettingValue(plugin.Id, setting, value);
                    if (!string.Equals(migrated, value, StringComparison.Ordinal))
                    {
                        value = migrated;
                        _pluginValues[key] = value;
                        _runtime.Settings.SetPluginValue(plugin.Id, setting.Key, value);
                    }
                    var item = new PluginSettingVm(setting, plugin.Id, value,
                        v => OnPluginValueChanged(plugin.Id, setting.Key, v));
                    item.SetLock(() => _host.IsHeldByShow(plugin.Id), plugin.Name);
                    return item;
                })
                .ToArray();

            // 所有插件均允许在标题行停用/启用：插件自己声明了 enabled 就用它的，没声明就由宿主补一个默认开启的总开关。
            var gate = items.FirstOrDefault(item =>
                item.Setting.Key == "enabled" && item.Setting.Type == PluginSettingType.Flag);
            if (gate is null)
            {
                var enabledValue = _pluginValues.TryGetValue($"{plugin.Id}.enabled", out var stored) ? stored : "1";
                gate = new PluginSettingVm(
                    new PluginSetting("enabled", "启用", string.Empty, PluginSettingType.Flag, "1"),
                    plugin.Id,
                    enabledValue,
                    v => OnPluginValueChanged(plugin.Id, "enabled", v));
                gate.SetLock(() => _host.IsHeldByShow(plugin.Id), plugin.Name);
            }

            foreach (var item in items.Where(item => item != gate))
                item.SetControlEnabled(gate.Flag);

            // 条件显示项（如自定义调色板）：盯住「key=值」指向的主项，值对上才露出来。
            foreach (var item in items.Where(item => item.Setting.ShowWhen is not null))
            {
                var condition = item.Setting.ShowWhen!;
                var separator = condition.IndexOf('=');
                if (separator <= 0) continue;

                var master = items.FirstOrDefault(candidate => candidate.Setting.Key == condition[..separator]);
                if (master is not null) item.BindVisibility(master, condition[(separator + 1)..]);
            }

            // 门禁开关（enabled）提上插件标题行直出，不进正文重复渲染。
            var bodyItems = gate is null ? items : items.Where(item => item != gate).ToArray();
            var sections = Sections(bodyItems);
            if (gate is null && sections.Count == 0) continue;

            var authorParts = new List<string>();
            var author = PluginHost.AuthorOf(plugin);
            var copyright = PluginHost.CopyrightOf(plugin);
            var license = PluginHost.LicenseOf(plugin);
            if (!string.IsNullOrWhiteSpace(author)) authorParts.Add(author);
            if (!string.IsNullOrWhiteSpace(copyright)) authorParts.Add(copyright);
            if (!string.IsNullOrWhiteSpace(license)) authorParts.Add(license);

            var legal = plugin as ILegalNoticePlugin;
            groups.Add(new PluginSettingsGroup(plugin.Id, plugin.Name, plugin.Version, sections,
                gate, plugin as ILoginPlugin, string.Join(" · ", authorParts), PluginHost.HomepageOf(plugin),
                PluginHost.FooterOf(plugin), legal?.TermsOfUse, legal?.PrivacyPolicy));
        }

        var previousId = SelectedPluginGroup?.Id;
        PluginGroups = groups;
        HasPluginSettings = groups.Count > 0;
        LoadedPluginCountText = $"{_host.Loaded.Count} 个插件";

        var next = previousId is not null
            ? groups.FirstOrDefault(g => string.Equals(g.Id, previousId, StringComparison.OrdinalIgnoreCase))
            : null;
        SelectedPluginGroup = next ?? groups.FirstOrDefault();
    }

    /// <summary>把旧版开关值迁移成二选一模式的选项值（如时钟的 divergence-mode 旧 true/false → 世界线探测器/时钟）。</summary>
    private static string NormalizeLegacySettingValue(string pluginId, PluginSetting setting, string value)
    {
        if (setting.Type != PluginSettingType.Choice) return value;
        if (!string.Equals(pluginId, "nixie-clock", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(setting.Key, "divergence-mode", StringComparison.Ordinal)) return value;
        if (setting.Choices is not { Count: > 0 } choices || choices.Contains(value)) return value;

        return value is "true" or "True" or "1" ? choices[^1] : choices[0];
    }

    /// <summary>按插件声明顺序把相邻同名项聚成一段，无组名的项平铺到最前。</summary>
    private static List<PluginSettingsSection> Sections(PluginSettingVm[] items)
    {
        items = items.Where(item => item.Setting.Category != PluginSettingCategory.Developer).ToArray();
        var sections = new List<(int Order, PluginSettingsSection Section)>();

        for (var index = 0; index < items.Length; index++)
        {
            var group = items[index].Setting.Group;

            if (string.IsNullOrWhiteSpace(group)) continue;

            var start = index;
            var hint = items[index].Setting.GroupHint;
            var members = new List<PluginSettingVm>();

            while (index < items.Length && string.Equals(items[index].Setting.Group, group, StringComparison.Ordinal))
            {
                if (hint is null) hint = items[index].Setting.GroupHint;
                members.Add(items[index++]);
            }

            index--;
            sections.Add((start, new PluginSettingsSection(group, hint, members)));
        }

        var loose = items
            .Select((item, index) => (Item: item, Index: index))
            .Where(pair => string.IsNullOrWhiteSpace(pair.Item.Setting.Group))
            .ToArray();
        if (loose.Length > 0)
            sections.Add((loose[0].Index, new PluginSettingsSection(null, null, loose.Select(pair => pair.Item).ToArray())));

        return sections.OrderBy(pair => pair.Order).Select(pair => pair.Section).ToList();
    }

    /// <summary>扫码登录：弹窗轮询，成功后把凭据写回 cookie 设置项。</summary>
    [RelayCommand]
    private void BeginQrLogin(ILoginPlugin plugin)
    {
        var window = new QrLoginWindow(plugin, credential =>
        {
            if (string.IsNullOrEmpty(credential)) return;

            _pluginValues[$"{plugin.Id}.cookie"] = credential;
            ReloadPluginSettings();
            ScheduleSave();
        });

        if (System.Windows.Application.Current.MainWindow is { } owner) window.Owner = owner;

        window.ShowDialog();
    }

    private void OnPluginValueChanged(string pluginId, string key, string value)
    {
        if (_suppress) return;

        _pluginValues[$"{pluginId}.{key}"] = value;

        // 插件的 GetSetting 读的是运行时内存值，防抖落盘要等 350ms——
        // 这里先把内存值写进去，面板刷新才能拿到刚改的数。
        _runtime.Settings.SetPluginValue(pluginId, key, value);
        ScheduleSave();

        // "启用"开关变化时同步同插件其余项的可用状态，并通知宿主刷新各功能插件列表。
        if (key == "enabled")
        {
            var on = value is "1" or "true" or "True";
            foreach (var group in PluginGroups.Where(group => group.Id == pluginId))
                foreach (var section in group.Sections)
                    foreach (var item in section.Settings.Where(item => item.Setting.Key != "enabled"))
                        item.SetControlEnabled(on);

            // 用户手动重新打开，就把自动停用标记和崩溃计数清掉。
            if (on) _host.ClearAutoDisabled(pluginId);
            _host.NotifyPluginsStateChanged();
        }

        // 桌面面板插件的开关和样式参数是即时生效的，存完就喊它们重摆。
        foreach (var panel in _host.DesktopPanels.Where(panel => panel.Id == pluginId))
        {
            try
            {
                panel.RefreshPanel();
            }
            catch (Exception exception)
            {
                _host.ReportPluginException(panel, exception, "应用设置");
            }
        }
    }

    /// <summary>
    /// 插件自己写的设置（双击切彩蛋模式、频谱上点了锁定、右键开关背景框）：把控件刷成实际状态。
    /// 内存和落盘在插件写回那条链已经做完，这里只管界面，不再触发保存。
    /// 快照也要同步进这一份：Persist 是拿 _pluginValues 整表覆盖落盘的，插件写回的键
    /// 不进快照的话，下一笔任何设置保存都会把它冲回旧值——彩蛋模式被调概率顶回去就是这个坑。
    /// </summary>
    private void OnExternalPluginSettingChanged(string pluginId, string key, string value)
    {
        _pluginValues[$"{pluginId}.{key}"] = value;

        _suppress = true;
        try
        {
            foreach (var group in PluginGroups.Where(group => group.Id == pluginId))
            {
                if (group.EnabledGate is { } gate && gate.Setting.Key == key)
                {
                    var on = value is "1" or "true" or "True";
                    gate.Flag = on;
                    if (key == "enabled")
                        foreach (var section in group.Sections)
                            foreach (var item in section.Settings.Where(item => item.Setting.Key != "enabled"))
                                item.SetControlEnabled(on);
                }

                foreach (var section in group.Sections)
                    foreach (var item in section.Settings.Where(item => item.Setting.Key == key))
                    {
                        if (item.IsFlag) item.Flag = value is "1" or "true" or "True";
                        else if (item.IsChoice) item.Choice = value;
                        else item.Text = value;
                    }
            }
        }
        finally
        {
            _suppress = false;
        }
    }

    partial void OnThresholdChanged(double value)
    {
        ThresholdText = $"{value:P0}";
        ScheduleSave();
    }

    partial void OnProgressLeadMsChanged(double value)
    {
        var rounded = (int)Math.Round(value);
        ProgressLeadText = $"{rounded:+0;-0;0} ms";
        foreach (var item in SmtcSourceItems)
            item.SyncGlobalDefaults(IgnoreBrowserSmtc, rounded);
        ScheduleSave();
    }

    partial void OnEnableVsrChanged(bool value)
    {
        if (!_suppress && value)
        {
            if (EnableIntelVsr) EnableIntelVsr = false;
            if (EnableFsr) EnableFsr = false;
            if (EnableAnime4K) EnableAnime4K = false;
            if (EnableNis) EnableNis = false;
        }
        ScheduleSave();
    }

    partial void OnEnableIntelVsrChanged(bool value)
    {
        if (!_suppress && value)
        {
            if (EnableVsr) EnableVsr = false;
            if (EnableFsr) EnableFsr = false;
            if (EnableAnime4K) EnableAnime4K = false;
            if (EnableRtxHdr) EnableRtxHdr = false;
            if (EnableNis) EnableNis = false;
        }
        ScheduleSave();
    }

    partial void OnEnableFsrChanged(bool value)
    {
        if (!_suppress && value)
        {
            if (EnableVsr) EnableVsr = false;
            if (EnableIntelVsr) EnableIntelVsr = false;
            if (EnableAnime4K) EnableAnime4K = false;
            if (EnableNis) EnableNis = false;
        }
        ScheduleSave();
    }

    partial void OnEnableAnime4KChanged(bool value)
    {
        if (!_suppress && value)
        {
            if (EnableVsr) EnableVsr = false;
            if (EnableIntelVsr) EnableIntelVsr = false;
            if (EnableFsr) EnableFsr = false;
            if (EnableNis) EnableNis = false;
        }
        ScheduleSave();
    }

    partial void OnEnableRtxHdrChanged(bool value)
    {
        if (!_suppress && value && EnableIntelVsr) EnableIntelVsr = false;
        ScheduleSave();
    }

    partial void OnEnableNisChanged(bool value)
    {
        if (!_suppress && value)
        {
            if (EnableVsr) EnableVsr = false;
            if (EnableIntelVsr) EnableIntelVsr = false;
            if (EnableFsr) EnableFsr = false;
            if (EnableAnime4K) EnableAnime4K = false;
        }
        ScheduleSave();
    }

    partial void OnEnableDebandChanged(bool value) => ScheduleSave();

    partial void OnEnableIccColorManagementChanged(bool value)
    {
        WpfColorManagement.Enabled = value;
        ScheduleSave();
    }
    partial void OnSelectedWallpaperScaleModeChanged(WallpaperScaleModeOption value) => ScheduleSave();
    partial void OnSelectedWallpaperTransitionChanged(WallpaperTransitionOption value) => ScheduleSave();
    partial void OnSelectedWallpaperVideoLoadModeChanged(WallpaperVideoLoadModeOption value) => ScheduleSave();
    partial void OnWallpaperDisableWindowsTransitionChanged(bool value) => ScheduleSave();
    partial void OnWallpaperOverrideDesktopChanged(bool value) => ScheduleSave();
    partial void OnWallpaperOverrideLockScreenChanged(bool value) => ScheduleSave();
    partial void OnSelectedCloseBehaviorChanged(CloseBehaviorOption value) => ScheduleSave();
    partial void OnDownloadDirectoryChanged(string value) => ScheduleSave();
    partial void OnCleanUnusedVideosChanged(bool value) => ScheduleSave();
    partial void OnCleanUnusedWebWallpapersChanged(bool value) => ScheduleSave();
    partial void OnCleanOldLogsChanged(bool value) => ScheduleSave();

partial void OnTaskbarCoverChanged(bool value)
{
    TaskbarThumbnail.SetEnabled(value);
    ScheduleSave();
}

partial void OnDesktopLyricsTranslationChanged(bool value) => ScheduleSave();
partial void OnDesktopLyricsRomanizationChanged(bool value) => ScheduleSave();
partial void OnDesktopLyricsScanChanged(bool value) => ScheduleSave();
partial void OnDesktopLyricsAutoInverseChanged(bool value) => ScheduleSave();

partial void OnTaskbarControllerEnabledChanged(bool value) => ScheduleSave();
partial void OnTaskbarControllerShowLyricsChanged(bool value) => ScheduleSave();
partial void OnTaskbarControllerLockedChanged(bool value) => ScheduleSave();

partial void OnTaskbarControllerPositionChanged(TaskbarControllerPosition value)
{
    OnPropertyChanged(nameof(IsTaskbarPositionAuto));
    OnPropertyChanged(nameof(IsTaskbarPositionRight));
    OnPropertyChanged(nameof(IsTaskbarPositionLeft));
}

partial void OnTaskbarControllerCoverProgressChanged(TaskbarCoverProgressStyle value)
{
    OnPropertyChanged(nameof(IsTaskbarCoverProgressOff));
    OnPropertyChanged(nameof(IsTaskbarCoverProgressLine));
    OnPropertyChanged(nameof(IsTaskbarCoverProgressFill));
}

partial void OnTaskbarControllerCoverHoverChanged(TaskbarCoverHoverMode value)
{
    OnPropertyChanged(nameof(IsTaskbarCoverHoverSlight));
    OnPropertyChanged(nameof(IsTaskbarCoverHoverZoom));
    OnPropertyChanged(nameof(IsTaskbarCoverHoverPreview));
    OnPropertyChanged(nameof(IsTaskbarCoverHoverNone));
}

[RelayCommand]
private void SelectTaskbarCoverProgressOff() => SelectTaskbarCoverProgress(TaskbarCoverProgressStyle.Off);

[RelayCommand]
private void SelectTaskbarCoverProgressLine() => SelectTaskbarCoverProgress(TaskbarCoverProgressStyle.Line);

[RelayCommand]
private void SelectTaskbarCoverProgressFill() => SelectTaskbarCoverProgress(TaskbarCoverProgressStyle.Fill);

private void SelectTaskbarCoverProgress(TaskbarCoverProgressStyle style)
{
    if (TaskbarControllerCoverProgress == style) return;
    TaskbarControllerCoverProgress = style;
    Persist();
}

[RelayCommand]
private void SelectTaskbarCoverHoverSlight() => SelectTaskbarCoverHover(TaskbarCoverHoverMode.Slight);

[RelayCommand]
private void SelectTaskbarCoverHoverZoom() => SelectTaskbarCoverHover(TaskbarCoverHoverMode.Zoom);

[RelayCommand]
private void SelectTaskbarCoverHoverPreview() => SelectTaskbarCoverHover(TaskbarCoverHoverMode.Preview);

[RelayCommand]
private void SelectTaskbarCoverHoverNone() => SelectTaskbarCoverHover(TaskbarCoverHoverMode.None);

private void SelectTaskbarCoverHover(TaskbarCoverHoverMode mode)
{
    if (TaskbarControllerCoverHover == mode) return;
    TaskbarControllerCoverHover = mode;
    Persist();
}

partial void OnTaskbarControllerCoverClickActionChanged(TrackToastClickAction value)
{
    OnPropertyChanged(nameof(IsTaskbarCoverClickNowPlaying));
    OnPropertyChanged(nameof(IsTaskbarCoverClickPlayer));
}

[RelayCommand]
private void SelectTaskbarCoverClickNowPlaying() => SelectTaskbarCoverClick(TrackToastClickAction.OpenNowPlaying);

[RelayCommand]
private void SelectTaskbarCoverClickPlayer() => SelectTaskbarCoverClick(TrackToastClickAction.OpenPlayer);

private void SelectTaskbarCoverClick(TrackToastClickAction action)
{
    if (TaskbarControllerCoverClickAction == action) return;
    TaskbarControllerCoverClickAction = action;
    Persist();
}

[RelayCommand]
private void SelectTaskbarPositionAuto()
{
    if (TaskbarControllerPosition == TaskbarControllerPosition.Auto) return;
    _resetTaskbarOffsetPending = true;
    TaskbarControllerPosition = TaskbarControllerPosition.Auto;
    Persist();
}

[RelayCommand]
private void SelectTaskbarPositionRight()
{
    if (TaskbarControllerPosition == TaskbarControllerPosition.Right) return;
    _resetTaskbarOffsetPending = true;
    TaskbarControllerPosition = TaskbarControllerPosition.Right;
    Persist();
}

[RelayCommand]
private void SelectTaskbarPositionLeft()
{
    if (TaskbarControllerPosition == TaskbarControllerPosition.Left) return;
    _resetTaskbarOffsetPending = true;
    TaskbarControllerPosition = TaskbarControllerPosition.Left;
    Persist();
}

[RelayCommand]
private void ResetTaskbarPosition()
{
    _resetTaskbarOffsetPending = true;
    Persist();
}

partial void OnTrackToastEnabledChanged(bool value) => ScheduleSave();
partial void OnSelectedTrackToastDisplayModeChanged(ToastDisplayModeOption value) => ScheduleSave();
partial void OnSelectedTrackToastClickActionChanged(TrackToastClickActionOption value) => Persist();
partial void OnTrackToastDurationSecondsChanged(double value) => ScheduleSave();
partial void OnTrackToastPositionChanged(TrackToastPosition value)
{
    // 共用位置变了，画布上编的东西也跟着变（单独模式下当前那块屏没单独设过时就是回落到它）
    RaiseToastEditingChanged();
    ScheduleSave();
}

partial void OnTrackToastPerMonitorPositionChanged(bool value)
{
    if (value && ToastEditingMonitor is null)
    {
        var first = ToastMonitors.FirstOrDefault(m => m.IsSelected) ?? ToastMonitors.FirstOrDefault();
        if (first is not null) SelectToastEditingMonitor(first);
    }

    RaiseToastEditingChanged();
    ScheduleSave();
}

partial void OnToastEditingMonitorChanged(MonitorOption? value) => RaiseToastEditingChanged();

partial void OnDesktopLyricsChanged(bool value)
{
    OnPropertyChanged(nameof(IsToastHijackedByDesktopLyrics));
    ScheduleSave();
}
partial void OnSelectedTrackToastHoverModeChanged(TrackToastHoverModeOption value) => ScheduleSave();
partial void OnTrackToastShowInFullscreenChanged(bool value) => ScheduleSave();
partial void OnSelectedTrackToastSeekStyleChanged(TrackToastSeekStyleOption value) => ScheduleSave();

private void OnToastMonitorToggled()
{
    if (_suppress) return;
    // 至少保留一块显示器被选中，若全部取消则自动勾选主屏。
    if (ToastMonitors.All(m => !m.IsSelected) && ToastMonitors.Count > 0)
    {
        ToastMonitors[0].IsSelected = true;
        return;
    }
    ScheduleSave();
}

    private void OnWallpaperMonitorToggled()
    {
        if (_suppress) return;
        // 至少保留一块显示器被选中，若全部取消则自动勾选主屏。
        if (WallpaperMonitorOptions.All(m => !m.IsSelected) && WallpaperMonitorOptions.Count > 0)
        {
            WallpaperMonitorOptions[0].IsSelected = true;
            return;
        }
        ScheduleSave();
    }
    partial void OnIgnoreBrowserSmtcChanged(bool value)
    {
        var roundedLead = (int)Math.Round(ProgressLeadMs);
        foreach (var item in SmtcSourceItems)
            item.SyncGlobalDefaults(value, roundedLead);
        ScheduleSave();
    }

    [RelayCommand]
    private void RefreshSmtcSources() => ReloadSmtcSourceItems(_runtime.Settings);

    private void ReloadSmtcSourceItems(RadioSettings settings)
    {
        var activeSessions = _runtime.GetActiveSmtcSessions();
        var activeByKey = new Dictionary<string, SmtcSessionSummary>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in activeSessions)
        {
            if (string.IsNullOrWhiteSpace(session.SourceKey)) continue;
            if (!activeByKey.TryGetValue(session.SourceKey, out var existing) ||
                session.IsLocked || (session.IsPlaying && !existing.IsPlaying))
            {
                activeByKey[session.SourceKey] = session;
            }
        }

        var keys = new HashSet<string>(settings.SmtcSources.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var key in activeByKey.Keys) keys.Add(key);

        var items = new List<SmtcSourceItemVm>(keys.Count);
        foreach (var key in keys)
        {
            settings.SmtcSources.TryGetValue(key, out var stored);
            var isActive = activeByKey.TryGetValue(key, out var active);
            var displayName = !string.IsNullOrWhiteSpace(active?.DisplayName)
                ? active.DisplayName
                : !string.IsNullOrWhiteSpace(stored?.DisplayName)
                    ? stored.DisplayName
                    : PlaybackSourceCatalog.Resolve(key).DisplayName;

            items.Add(new SmtcSourceItemVm(
                sourceKey: key,
                displayName: displayName,
                isActive: isActive,
                isPlaying: active?.IsPlaying ?? false,
                isLocked: active?.IsLocked ?? false,
                stored: stored,
                globalIgnoreBrowser: settings.IgnoreBrowserSmtc,
                globalProgressLeadMs: settings.ProgressLeadMs,
                onChanged: ScheduleSave));
        }

        var ordered = items
            .OrderByDescending(i => i.IsLocked)
            .ThenByDescending(i => i.IsPlaying)
            .ThenByDescending(i => i.IsActive)
            .ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        SmtcSourceItems = new ObservableCollection<SmtcSourceItemVm>(ordered);
        OnPropertyChanged(nameof(HasSmtcSourceItems));
        OnPropertyChanged(nameof(HasNoSmtcSourceItems));
    }
    partial void OnTelemetryEnabledChanged(bool value) => ScheduleSave();
    partial void OnSelectedWallpaperPauseModeChanged(WallpaperPauseModeOption? value) => ScheduleSave();
    partial void OnPauseOnBatteryChanged(bool value) => ScheduleSave();
    partial void OnWallpaperPauseActionChanged(WallpaperPauseAction value) => ScheduleSave();

    [RelayCommand]
    private void RefreshLightingStatus() =>
        LightingStatusText = _runtime.GetLightingStatusSummary();

    [RelayCommand]
    private void TestLighting()
    {
        _runtime.TriggerLightingTestFlash();
        RefreshLightingStatus();
    }

    [RelayCommand]
    private void ExportBackup()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "备份配置",
            Filter = $"次元电台备份包 (*{ConfigBackupService.FileExtension})|*{ConfigBackupService.FileExtension}",
            DefaultExt = ConfigBackupService.FileExtension,
            FileName = $"dimensional-radio-backup-{DateTime.Now:yyyyMMdd}.drbackup"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var version = typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
            ConfigBackupService.ExportBackup(dialog.FileName, _runtime.Settings, version);
            MessageBox.Show("配置备份已导出（已自动剔除敏感凭证）。", "次元电台",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception exception)
        {
            RadioLog.Warn("导出配置备份失败", exception);
            MessageBox.Show($"备份失败：{exception.Message}", "次元电台",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    [RelayCommand]
    private void ImportBackup()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "恢复配置",
            Filter = $"次元电台备份包 (*{ConfigBackupService.FileExtension})|*{ConfigBackupService.FileExtension}"
        };
        if (dialog.ShowDialog() != true) return;

        var confirm = MessageBox.Show(
            "恢复将覆盖当前设置、曲库与演出图片，完成后需重启应用。是否继续？",
            "次元电台",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            var meta = ConfigBackupService.ImportBackup(dialog.FileName);
            MessageBox.Show($"已恢复备份（{meta.CreatedAt:yyyy-MM-dd HH:mm}），请重启次元电台。", "次元电台",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception exception)
        {
            RadioLog.Warn("恢复配置备份失败", exception);
            MessageBox.Show($"恢复失败：{exception.Message}", "次元电台",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    partial void OnLightingTakeoverEnabledChanged(bool value) => ScheduleSave();
    partial void OnWallpaperLightingEnabledChanged(bool value) => ScheduleSave();
    partial void OnWallpaperLightingIcueChanged(bool value) => ScheduleSave();
    partial void OnWallpaperLightingChromaChanged(bool value) => ScheduleSave();
    partial void OnWallpaperLightingAsusChanged(bool value) => ScheduleSave();
    partial void OnWallpaperLightingMaxsunChanged(bool value) => ScheduleSave();
    partial void OnWallpaperLightingColorfulChanged(bool value) => ScheduleSave();
    partial void OnWallpaperLightingJginyueChanged(bool value) => ScheduleSave();
    partial void OnWallpaperLightingKeyboardChanged(bool value) => ScheduleSave();
    partial void OnWallpaperLightingClevoChanged(bool value) => ScheduleSave();
    partial void OnWallpaperLightingAutoOffChanged(bool value) => ScheduleSave();
    partial void OnWallpaperLightingWindowsChanged(bool value) => ScheduleSave();
    partial void OnWallpaperAudioEnabledChanged(bool value) => ScheduleSave();
    partial void OnWallpaperVolumeChanged(double value) => ScheduleSave();
    partial void OnAutoSwitchChanged(bool value) => ScheduleSave();
    partial void OnCooldownChanged(int value) => ScheduleSave();
    partial void OnMonitorOnStartupChanged(bool value) => ScheduleSave();
    partial void OnUsePlaybackSupplementChanged(bool value) => ScheduleSave();
    partial void OnEnhanceCoverArtworkChanged(bool value) => ScheduleSave();
    partial void OnMirrorChanged(PluginMirror value) => ScheduleSave();

    partial void OnColorSchemeChanged(string value)
    {
        SyncSelectedColorScheme(value);
        if (_suppress) return;

        // 配色是"点了就要看见"的，不等防抖；App.ApplyColorScheme 会自动广播给所有桌面组件。
        App.ApplyColorScheme(value);
        ScheduleSave();
    }

    partial void OnFollowCoverAccentChanged(bool value)
    {
        NotifyCoverAccentStatusChanged();
        if (_suppress) return;

        var playback = _runtime.State.Playback;
        var hex = value && playback.HasSession ? CoverAccentExtractor.ExtractHex(playback.Artwork) : null;
        App.SetCoverAccentOverride(hex);
        NotifyCoverAccentStatusChanged();
        Persist();
    }

    partial void OnNowPlayingSpectrumFollowCoverChanged(bool value)
    {
        if (_suppress) return;
        Persist();
    }

    partial void OnNowPlayingShowHotCommentsChanged(bool value)
    {
        if (_suppress) return;
        Persist();
    }

    private void SyncSelectedColorScheme(string activeId)
    {
        foreach (var option in ColorSchemes)
            option.IsSelected = string.Equals(option.Id, activeId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>内置配色 + 已装样式包/主题包 + 未安装的在线样式包/主题包（统一合并在外观页）。</summary>
    private void ReloadColorSchemes()
    {
        var store = new ThemePackageStore();
        var installed = store.LoadAll();
        var onlineById = _onlineThemes.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
        var installedIds = installed.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        RadioLog.Info($"配色：内置 {BuiltInSchemes.Length} 套，已装样式包 {installed.Count} 个，在线 {_onlineThemes.Count} 个（目录 {store.Root}）");

        var allPackages = installed.Select(package =>
        {
            onlineById.TryGetValue(package.Id, out var online);
            var updateAvailable = online is not null && _host.LocalState(online.ToPluginEntry()).UpdateAvailable;
            return new ColorSchemeOption(
                $"theme:{package.Id}",
                package.Name,
                BrushFrom(package, "BgBrush", "#101116"),
                BrushFrom(package, "PanelBrush", "#191B23"),
                BrushFrom(package, "AccentBrush", "#8B9CF6"),
                BrushFrom(package, "TextBrush", "#F1F1F5"),
                package,
                LoadThemePreview(package.EffectivePreviewPath),
                online,
                updateAvailable,
                _busyThemeIds.Contains(package.Id));
        }).ToArray();

        var onlineOnly = _onlineThemes
            .Where(entry => !installedIds.Contains(entry.Id))
            .Select(entry => new ColorSchemeOption(
                $"theme:{entry.Id}",
                entry.Name,
                BrushFromDict(entry.Colors, "BgBrush", "#101116"),
                BrushFromDict(entry.Colors, "PanelBrush", "#191B23"),
                BrushFromDict(entry.Colors, "AccentBrush", "#8B9CF6"),
                BrushFromDict(entry.Colors, "TextBrush", "#F1F1F5"),
                package: null,
                backgroundPreview: null,
                onlineEntry: entry,
                updateAvailable: false,
                installing: _busyThemeIds.Contains(entry.Id)))
            .ToArray();

        // 纯配色样式包（不含背景图与自定义图标）已安装后归入上方「配色方案」区；
        // 完整主题包与未安装的在线样式包统一合并进下方「样式包」网格，并打标签区分。
        BuiltInColorSchemes = [.. BuiltInSchemes, .. allPackages.Where(o => !o.Package!.IsRichTheme)];
        ThemePackages = [.. allPackages.Where(o => o.Package!.IsRichTheme), .. onlineOnly];
        ColorSchemes = [.. BuiltInSchemes, .. allPackages];
        SyncSelectedColorScheme(ColorScheme);
    }

    private static Brush BrushFromDict(IReadOnlyDictionary<string, string>? colors, string key, string fallbackHex)
    {
        if (colors is not null && colors.TryGetValue(key, out var value))
        {
            try
            {
                if (ColorConverter.ConvertFromString(value) is Color color)
                    return new SolidColorBrush(color);
            }
            catch
            {
                // 忽略异常色值，走默认兜底色。
            }
        }
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallbackHex));
    }

    private static ImageSource? LoadThemePreview(string? path) =>
        App.LoadSafeThemeBitmap(
            path,
            maxDecodeSide: 360,
            ThemePackageStore.MaxBackgroundDimension,
            ThemePackageStore.MaxBackgroundBytes);

    /// <summary>样式包装卸之后刷新列表；当前选中那套要是被卸了，退回默认。</summary>
    private void OnPluginHostChanged() =>
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            var current = ColorScheme;

            ReloadColorSchemes();

            if (ColorSchemes.Any(option => option.Id == current))
            {
                // 包被更新过就重新套一遍，不然界面上还是旧颜色。
                App.ApplyColorScheme(current);
                return;
            }

            RadioLog.Info($"配色「{current}」已经不在列表里，切回默认");
            ColorScheme = DefaultColorScheme;
        });

    private static string DefaultColorScheme => BuiltInSchemes[0].Id;

    /// <summary>样式包自己没声明的颜色取不到，就回退暗色默认色，保证预览卡完整。</summary>
    private static Brush BrushFrom(ThemePackage package, string key, string fallbackHex)
    {
        if (package.Colors.TryGetValue(key, out var value) && ColorConverter.ConvertFromString(value) is Color color)
            return new SolidColorBrush(color);

        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallbackHex));
    }

    private static string ResolveVersion()
    {
        var assembly = typeof(SettingsViewModel).Assembly;

        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational)) return informational.Split('+')[0];

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    /// <summary>打开插件声明的主页链接。</summary>
    [RelayCommand]
    private void OpenPluginHomepage(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url)) Shell.OpenUrl(url);
    }

    /// <summary>查看当前插件声明的使用协议。</summary>
    [RelayCommand]
    private void OpenPluginTerms(PluginSettingsGroup? group)
    {
        if (group is null || !group.HasTermsOfUse) return;
        var window = new Views.TextContentWindow($"「{group.Name}」使用协议", $"# {group.Name} · 使用协议\n\n{group.TermsOfUse}");
        if (Application.Current.MainWindow is { } owner) window.Owner = owner;
        window.ShowDialog();
    }

    /// <summary>查看当前插件声明的隐私政策。</summary>
    [RelayCommand]
    private void OpenPluginPrivacy(PluginSettingsGroup? group)
    {
        if (group is null || !group.HasPrivacyPolicy) return;
        var window = new Views.TextContentWindow($"「{group.Name}」隐私政策", $"# {group.Name} · 隐私政策\n\n{group.PrivacyPolicy}");
        if (Application.Current.MainWindow is { } owner) window.Owner = owner;
        window.ShowDialog();
    }

    /// <summary>设置页右上角实时搜索关键词。</summary>
    [ObservableProperty] private string _settingsSearchQuery = string.Empty;

    [ObservableProperty] private IReadOnlyList<SettingsSearchEntry> _searchResults = [];

    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SettingsSearchQuery);
    public bool HasSearchResults => HasSearchQuery && SearchResults.Count > 0;
    public bool NoSearchResults => HasSearchQuery && SearchResults.Count == 0;

    partial void OnSettingsSearchQueryChanged(string value)
    {
        UpdateSearchResults();
        OnPropertyChanged(nameof(HasSearchQuery));
        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(NoSearchResults));
    }

    [RelayCommand]
    private void ClearSettingsSearch() => SettingsSearchQuery = string.Empty;

    [RelayCommand]
    private void NavigateSearchResult(SettingsSearchEntry? entry)
    {
        if (entry is null) return;
        SettingsSearchQuery = string.Empty;
        entry.Navigate();
    }

    private void UpdateSearchResults()
    {
        var raw = SettingsSearchQuery.Trim();
        if (raw.Length == 0)
        {
            SearchResults = [];
            return;
        }

        var tokens = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var hits = new List<SettingsSearchEntry>();

        bool Matches(params string?[] fields)
        {
            foreach (var token in tokens)
            {
                var found = false;
                foreach (var field in fields)
                {
                    if (!string.IsNullOrEmpty(field) &&
                        field.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        found = true;
                        break;
                    }
                }
                if (!found) return false;
            }
            return true;
        }

        // 1. 内置常规 / 壁纸 / 灯光 / 外观 / 通知 / 快捷键 / 空间 / 关于全量索引
        var builtins = new SettingsSearchEntry[]
        {
            // 常规 · 系统
            new("开机自动启动", "常规 · 系统", "随 Windows 登录自动启动", "自启 startup boot", SelectGeneral),
            new("任务栏缩略图显示封面", "常规 · 系统", "鼠标悬停任务栏图标时显示专辑封面", "封面 缩略图 taskbar thumbnail", SelectGeneral),
            new("发送匿名使用统计", "常规 · 系统", "仅上报软件版本与系统语言，可随时关闭", "telemetry analytics umami 统计 遥测 匿名", SelectGeneral),

            // 常规 · 桌面歌词
            new("显示桌面歌词", "常规 · 桌面歌词", "控制桌面歌词开关，以及翻译、罗马音、逐字扫描与自动反色", "歌词 翻译 罗马音 逐字 扫描 反色 lyrics", SelectGeneral),

            // 常规 · 任务栏控制器
            new("任务栏控制器", "常规 · 任务栏控制器", "在任务栏显示迷你封面、歌词与播放控制按钮，支持自动避让与锁定位置", "任务栏 控制器 迷你 播放条 歌词 锁定 自动避让 封面 进度 悬停 大图 点击 打开播放器 taskbar controller", SelectGeneral),

            // 常规 · 跟播与识别
            new("启动时自动监听播放", "常规 · 跟播与识别", "开启后启动软件即自动监听系统媒体播放状态", "自动监听 跟播 启动 播放 smtc", SelectGeneral),
            new("精准进度", "常规 · 跟播与识别", "网易云、酷狗、Apple Music 直接读播放器内存取位置，关掉改用系统上报", "内存 进度 同步 网易云 酷狗 apple music smtc", SelectGeneral),
            new("高清封面增强", "常规 · 跟播与识别", "自动拉取高清专辑封面替代模糊缩略图", "封面 高清 增强 专辑 artwork cover", SelectGeneral),
            new("正在播放显示热评", "常规 · 跟播与识别", "正在播放页歌词下方轮播显示网易云热评和光玉寄语", "热评 评论 网易云 光玉 献给麻枝准先生的光玉 纪念墙 麻枝准 正在播放 歌词 轮播", SelectGeneral),
            new("进度补偿", "常规 · 跟播与识别", "调节播放器上报位置与实际出声之间的毫秒级时差", "补偿 延迟 偏移 提前 毫秒 lead", SelectGeneral),
            new("忽略浏览器媒体", "常规 · 跟播与识别", "跳过浏览器标签页播放的媒体会话，避免误识别", "浏览器 chrome edge firefox smtc 忽略", SelectGeneral),
            new("音源管理", "常规 · 跟播与识别", "按应用单独控制启用状态、在线歌词与独立进度补偿", "音源 播放器 smtc 浏览器 网页音乐 歌词 屏蔽 锁定 延迟 补偿", SelectGeneral),
            new("识别门槛", "常规 · 跟播与识别", "调整歌名匹配作品时的最低置信度阈值", "识别 阈值 灵敏度 匹配 置信度", SelectGeneral),

            // 常规 · 仓库线路
            new("仓库线路", "常规 · 网络", "切换扩展与版本更新的仓库加速线路", "代理 镜像 github mirror 线路 加速", SelectGeneral),

            // 壁纸 · 壁纸播放
            new("匹配时自动切换壁纸", "壁纸 · 壁纸播放", "播放已识别作品的歌曲时自动切换对应动态壁纸", "自动 切换 壁纸 跟播 场景", SelectWallpaper),
            new("切换冷却", "壁纸 · 壁纸播放", "连续切歌时限制壁纸切换的最短间隔秒数", "冷却 间隔 秒数 切歌 防抖", SelectWallpaper),
            new("壁纸显示器", "壁纸 · 壁纸播放", "勾选动态壁纸要铺的显示器，可多选", "显示器 屏幕 多屏 副屏 主屏 monitor", SelectWallpaper),
            new("填充方式", "壁纸 · 壁纸播放", "调整视频壁纸的填充、适应、拉伸或居中显示方式", "填充 适应 拉伸 居中 裁剪 比例 scale", SelectWallpaper),
            new("视频加载方式", "壁纸 · 壁纸播放", "内存缓存随播放按需增长、最多占用 128 MiB，或直接读磁盘", "加载 方式 按需 内存 缓存 磁盘 预读 占用 video cache disk", SelectWallpaper),
            new("全屏应用时自动暂停壁纸", "壁纸 · 壁纸播放", "检测到前台全屏游戏或全屏视频时自动暂停壁纸", "全屏 暂停 游戏 省电 gpu", SelectWallpaper),
            new("壁纸声音与音量", "壁纸 · 壁纸播放", "开关动态壁纸音轨并调节音量百分比", "静音 音量 声音 音频 mute volume", SelectWallpaper),
            new("桌面默认场景", "壁纸 · 壁纸播放", "没有曲目匹配到作品时展示的兜底动态壁纸", "默认壁纸 默认场景 兜底", SelectWallpaper),

            // 壁纸 · 画质增强
            new("RTX 视频超分 (VSR)", "壁纸 · 画质增强", "依赖 RTX 显卡与驱动 VSR（需驱动 530+ 且低于 1080P）", "nvidia rtx vsr 超分 画质 清晰度", SelectWallpaper),
            new("Intel 视频超分 (VSR)", "壁纸 · 画质增强", "依赖 Intel 10 代及以上核显或 Arc 独显与驱动 VSR", "intel 核显 arc vsr 超分 画质", SelectWallpaper),
            new("AMD FSR 超分", "壁纸 · 画质增强", "FidelityFX 1.0 空间超分，全显卡可用", "amd fsr 超分 锐化 画质", SelectWallpaper),
            new("Anime4K 动漫超分", "壁纸 · 画质增强", "二次元线条恢复与 2x 超分，全显卡可用", "anime4k 动漫 二次元 线条 超分", SelectWallpaper),
            new("SDR 转 HDR", "壁纸 · 画质增强", "依赖 RTX 显卡、驱动 551.23+ 与 HDR 显示器", "hdr sdr rtx 色彩", SelectWallpaper),
            new("NIS 锐化", "壁纸 · 画质增强", "NVIDIA Image Scaling 画面锐化增强", "nis 锐化 清晰", SelectWallpaper),
            new("画面去色带", "壁纸 · 画质增强", "平滑暗部与渐变色块断层", "去色带 deband 断层 暗部 平滑", SelectWallpaper),
            new("画质对比", "壁纸 · 画质增强", "用本地视频实时拉杆对比原画与增强效果", "vsr fsr anime4k hdr 对比 拉杆 预览", () => { SelectWallpaper(); _ = OpenQualityCompareAsync(); }),

            // 灯光
            new("允许次元电台接管 RGB 设备", "灯光 · 接管权限", "次元电台接管 RGB 设备总开关", "灯光 rgb icue chroma asus aura 华硕 maxsun 铭瑄 colorful 七彩虹 jginyue 精粤 windows 动态光效 接管 权限", SelectLighting),
            new("允许壁纸接管 RGB 设备", "灯光 · 接管权限", "允许网页壁纸向已启用的 RGB 提供方推送灯效", "灯效 壁纸 接管 rgb led", SelectLighting),
            new("内置灯效", "灯光 · 接管权限", "次元电台自己的灯效：按封面主色和音量律动，演出时优先", "内置 灯效 封面 强调色 律动 流光 频谱 彩虹 音乐", SelectLighting),
            new("RGB 提供方", "灯光 · RGB 提供方", "选择 Corsair iCUE、Razer Chroma、ASUS Aura、Maxsun Sync、七彩虹、精粤、机械键盘或 Windows 动态光效设备", "icue corsair chroma razer asus aura 华硕 maxsun 铭瑄 colorful 七彩虹 jginyue 精粤 keyboard 键盘 aula 狼蛛 迈从 黑爵 signalrgb windows 动态光效 hid lamp rgb", SelectLighting),

            // 外观
            new("强调色跟随音乐封面主色", "外观 · 动态配色", "程序强调色随当前播放歌曲封面主色自动变化", "封面 颜色 主题 强调色 动态 跟随", SelectAppearance),
            new("正在播放页频谱颜色跟随封面主色", "外观 · 动态配色", "正在播放页底部实时频谱按歌曲封面主色着彩", "频谱 封面 颜色 正在播放", SelectAppearance),
            new("配色方案", "外观 · 配色方案", "切换内置深色/浅色等配色方案", "主题 皮肤 颜色 深色 浅色 外观", SelectAppearance),
            new("样式包与导入本地样式包", "外观 · 样式包", "下载或导入 .zip 样式包，自定义背景图与导航图标", "样式包 主题包 zip 导入 背景图 图标", SelectAppearance),

            // 通知
            new("切歌通知与屏幕位置预览", "通知", "开关切歌通知、拖动预览屏幕位置与吸附定位", "灵动岛 气泡 toast 通知 位置 拖动 预览", SelectNotification),
            new("显示方式与点击通知", "通知 · 通知行为", "设置灵动岛/卡片显示方式，以及点击通知时打开播放器或主页", "显示方式 点击 行为 灵动岛 卡片 播放器", SelectNotification),
            new("通知停留时长与悬停行为", "通知 · 通知行为", "设置通知自动收起秒数及鼠标悬停时保持/展开控制", "停留 时长 悬停 秒数 控制", SelectNotification),
            new("进度条样式与全屏显示通知", "通知 · 通知行为", "选择通知进度条样式并控制全屏应用时是否弹出", "进度条 样式 全屏 通知", SelectNotification),
            new("显示屏幕与每屏不同位置", "通知 · 显示屏幕", "勾选显示通知的屏幕并支持每块屏幕单独设位置", "多屏 显示器 屏幕 位置 独立", SelectNotification),

            // 快捷键
            new("全局快捷键", "快捷键", "启用并自定义主窗口、桌面演出、桌面歌词、壁纸暂停/静音/退出、挂件显隐与锁定热键", "热键 hotkey 绑定 组合键 演出 桌面演出 静音 退出壁纸 歌词 挂件 锁定", SelectHotkeys),

            // 空间
            new("存储总览与占用清理", "空间 · 清理", "查看各目录缓存占用并一键清理可释放文件", "硬盘 清理 缓存 空间 占用", SelectStorage),
            new("自动清理 3 天未使用的 B 站下载视频", "空间 · 自动清理", "定期清理超过 3 天未播放且未绑定场景的 B 站视频，不包括壁纸中心视频和网页壁纸", "自动清理 B站 视频 3天 未绑定", SelectStorage),
            new("自动清理3天未绑定场景的WE网页壁纸副本", "空间 · 自动清理", "不包括壁纸中心下载的网页壁纸。默认关闭。", "自动清理 WE 网页 壁纸 3天 未绑定", SelectStorage),
            new("下载目录与数据日志目录", "空间 · 目录与日志", "自定义壁纸视频下载目录，打开应用数据与日志文件夹", "下载 目录 路径 数据 日志 folder", SelectStorage),

            // 关于
            new("检查更新", "关于", "检查 GitHub Releases 是否有新版本与更新亮点", "升级 新版本 update release", () => { SelectAbout(); _ = CheckForUpdateAsync(); }),
            new("更新日志", "关于", "查看 GitHub Releases 各版本更新亮点", "changelog 版本 历史 变更", () => { SelectAbout(); _ = OpenChangelogAsync(); }),
            new("欢迎引导", "关于", "重新查看首次启动欢迎页与使用引导", "onboarding welcome guide 欢迎 引导 新手 上手", SelectAbout),
            new("赞助我们", "关于", "支持次元电台持续开发", "打赏 支持 捐助 sponsor", () => { SelectAbout(); OpenSponsor(); }),
            new("致谢与版权 / 开源许可 / 隐私说明", "关于", "查看作者署名、插件版权、开源协议与隐私政策", "license notice privacy 协议 版权 隐私", SelectAbout),
        };

        foreach (var item in builtins)
        {
            if (Matches(item.Title, item.Category, item.Subtitle, item.Keywords))
                hits.Add(item);
        }

        // 2. 动态检索全部已加载插件及其每个设置项
        foreach (var group in PluginGroups)
        {
            if (Matches(group.Name, group.Id, group.AuthorLine))
            {
                var targetGroup = group;
                hits.Add(new SettingsSearchEntry(
                    group.Name,
                    $"扩展 · v{group.Version}",
                    "打开该扩展设置页",
                    group.Id,
                    () => OpenExtensionDrawerRequested?.Invoke(this, targetGroup.Id)));
            }

            foreach (var section in group.Sections)
            {
                foreach (var settingVm in section.Settings)
                {
                    var label = settingVm.Setting.Label;
                    var desc = settingVm.Setting.Description;
                    var secTitle = section.HasTitle ? section.Title : "";
                    if (!Matches(label, desc, group.Name, secTitle, settingVm.Setting.Key))
                        continue;

                    var targetGroup = group;
                    var targetSection = section;
                    hits.Add(new SettingsSearchEntry(
                        label,
                        string.IsNullOrEmpty(secTitle) ? $"扩展 · {group.Name}" : $"扩展 · {group.Name} / {secTitle}",
                        desc,
                        settingVm.Setting.Key,
                        () =>
                        {
                            if (targetSection.HasTitle) targetSection.IsExpanded = true;
                            OpenExtensionDrawerRequested?.Invoke(this, targetGroup.Id);
                        }));
                }
            }
        }

        SearchResults = hits.Take(32).ToArray();
    }

    /// <summary>进入设置页时静默检查一次新版本（5 分钟内不重复请求），发现未忽略的新版本时点亮关于页小红点。</summary>
    public async Task CheckUpdateSilentlyOnEnterAsync()
    {
        if (_isSilentCheckingUpdate || IsCheckingUpdate) return;
        if (DateTime.UtcNow - _lastSilentUpdateCheckUtc < TimeSpan.FromMinutes(5)) return;

        _isSilentCheckingUpdate = true;
        _lastSilentUpdateCheckUtc = DateTime.UtcNow;
        try
        {
            var result = await AppUpdateChecker.CheckAsync(AppVersion, _runtime.Settings.PluginMirror);
            if (result.Status == AppUpdateStatus.UpdateAvailable)
            {
                _availableUpdate = result;
                if (result.IsMandatory)
                {
                    HasAvailableUpdate = true;
                    _ = Application.Current?.Dispatcher.InvokeAsync(() => ShowUpdatePrompt(result));
                    return;
                }
                var ignored = _runtime.Settings.IgnoredUpdateVersion;
                HasAvailableUpdate = string.IsNullOrWhiteSpace(ignored)
                    || !string.Equals(ignored, result.LatestVersion, StringComparison.OrdinalIgnoreCase);
            }
            else if (result.Status == AppUpdateStatus.UpToDate)
            {
                _availableUpdate = null;
                HasAvailableUpdate = false;
            }
        }
        catch
        {
            // 静默检查失败不打扰用户。
        }
        finally
        {
            _isSilentCheckingUpdate = false;
        }
    }

    /// <summary>点击关于页版本号/小红点：已有新版本时直接弹出更新页，否则触发一次检查。</summary>
    [RelayCommand]
    private async Task OpenUpdatePageAsync()
    {
        if (_availableUpdate is { Status: AppUpdateStatus.UpdateAvailable } cached)
        {
            ShowUpdatePrompt(cached);
            return;
        }

        await CheckForUpdateAsync();
    }

    /// <summary>检查 GitHub Releases 最新版本（走「仓库线路」加速），已是最新或异常时弹出右下角气泡。</summary>
    [RelayCommand]
    private async Task CheckForUpdateAsync()
    {
        if (IsCheckingUpdate) return;
        IsCheckingUpdate = true;

        try
        {
            var result = await AppUpdateChecker.CheckAsync(AppVersion, _runtime.Settings.PluginMirror);
            _lastSilentUpdateCheckUtc = DateTime.UtcNow;

            switch (result.Status)
            {
                case AppUpdateStatus.UpdateAvailable:
                    _availableUpdate = result;
                    HasAvailableUpdate = true;
                    ShowUpdatePrompt(result);
                    break;

                case AppUpdateStatus.UpToDate:
                    _availableUpdate = null;
                    HasAvailableUpdate = false;
                    ShowCornerToast($"当前已是最新版本 v{AppVersion}");
                    break;

                default:
                    ShowCornerToast(result.ErrorMessage ?? "检查更新失败，请稍后重试");
                    break;
            }
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    private void ShowUpdatePrompt(AppUpdateResult result)
    {
        if (result.IsMandatory)
        {
            TextContentWindow.ShowMandatoryUpdatePrompt(Application.Current.MainWindow, result, _runtime.Settings.PluginMirror);
            Application.Current?.Shutdown();
            return;
        }

        var markdown = $"# {result.Title}\n\n当前版本：`v{AppVersion}` → 最新版本：`v{result.LatestVersion}`\n\n{result.ReleaseNotes}";
        var choice = TextContentWindow.ShowUpdatePrompt(Application.Current.MainWindow, $"发现新版本 v{result.LatestVersion}", markdown);
        if (choice == UpdatePromptChoice.Download)
        {
            _ = App.DownloadAppUpdateAsync(result, _runtime.Settings.PluginMirror);
        }
        else if (choice == UpdatePromptChoice.IgnoreVersion && !string.IsNullOrWhiteSpace(result.LatestVersion))
        {
            var updated = _runtime.Settings.Clone();
            updated.IgnoredUpdateVersion = result.LatestVersion;
            _runtime.UpdateSettings(updated);
            HasAvailableUpdate = false;
            ShowCornerToast($"已忽略 v{result.LatestVersion} 更新提示");
        }
    }

    private bool _isLoadingChangelog;

    /// <summary>优先从 GitHub Releases 实时拉取更新日志（走「仓库线路」加速），离线或尚无 Release 时回退本地 CHANGELOG.md。</summary>
    [RelayCommand]
    private async Task OpenChangelogAsync()
    {
        if (_isLoadingChangelog) return;
        _isLoadingChangelog = true;
        ShowCornerToast("正在获取更新日志…");

        try
        {
            var remote = await AppUpdateChecker.FetchChangelogMarkdownAsync(AppVersion, _runtime.Settings.PluginMirror);

            if (!string.IsNullOrWhiteSpace(remote))
            {
                var window = new Views.TextContentWindow("更新日志", remote);
                if (Application.Current.MainWindow is { } owner) window.Owner = owner;
                window.ShowDialog();
                return;
            }

            ShowLocalText("更新日志", "CHANGELOG.md");
        }
        finally
        {
            _isLoadingChangelog = false;
        }
    }

    private static void ShowCornerToast(string message)
    {
        if (Application.Current?.MainWindow is MainWindow window)
            window.ShowToast(message);
    }

    /// <summary>打开主程序 GitHub 仓库主页。</summary>
    [RelayCommand]
    private void OpenGitHub() => Shell.OpenUrl("https://github.com/DimensionalRadio/DimensionalRadio");

    /// <summary>打开纯本地听歌足迹与分享卡片窗口。</summary>
    [RelayCommand]
    private void OpenListeningStats()
    {
        var window = new ListeningStatsWindow(_runtime.Library);
        if (Application.Current.MainWindow is { } owner) window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.ShowDialog();
    }

    /// <summary>灯光疑难解答：实时检测 Windows 动态光效开关、冲突软件与当前设备状态。</summary>
    [RelayCommand]
    private void OpenLightingTroubleshoot()
    {
        var window = new Views.TextContentWindow("灯光疑难解答", _runtime.BuildLightingTroubleshootMarkdown());
        if (Application.Current.MainWindow is { } owner) window.Owner = owner;
        window.ShowDialog();
    }

    /// <summary>灯没亮：带着版本、系统版本和已启用的提供方去 GitHub 开 Issue。</summary>
    [RelayCommand]
    private void ReportLightingIssue()
    {
        var providers = new List<string>();
        if (WallpaperLightingIcue) providers.Add("iCUE");
        if (WallpaperLightingChroma) providers.Add("Chroma");
        if (WallpaperLightingAsus) providers.Add("ASUS Aura");
        if (WallpaperLightingMaxsun) providers.Add("Maxsun Sync");
        if (WallpaperLightingColorful) providers.Add("七彩虹");
        if (WallpaperLightingJginyue) providers.Add("精粤");
        if (WallpaperLightingKeyboard) providers.Add("机械键盘");
        if (WallpaperLightingClevo) providers.Add("蓝天/同方键盘");
        if (WallpaperLightingWindows) providers.Add("Windows 动态光效");
        var enabled = providers.Count > 0 ? string.Join("、", providers) : "（无）";
        var includeHid = ConfirmWindow.Show(
            Application.Current.MainWindow,
            "检测外设硬件信息",
            "是否由次元电台自动检测当前连接的键盘与外设 HID 硬件信息（VID/PID、接口与报告长度）并附带到本次反馈中？",
            confirmText: "检测并附带",
            cancelText: "跳过",
            primaryConfirm: true);

        var hidSection = string.Empty;
        if (includeHid)
        {
            var report = LightingService.BuildHidDiagnosticReport();
            try { Clipboard.SetText(report); } catch { }

            const int maxUrlReportLen = 1600;
            if (report.Length > maxUrlReportLen)
            {
                report = report[..maxUrlReportLen] + "\n...（完整 HID 报告已复制到剪贴板，可直接粘贴）";
            }
            hidSection = $"\n\n### HID 硬件信息\n```\n{report}\n```";
        }

        var title = Uri.EscapeDataString("灯光问题：RGB 设备没亮");
        var description = Uri.EscapeDataString(
            $"已启用的 RGB 提供方：{enabled}\n接管总开关：{(LightingTakeoverEnabled ? "开" : "关")}，壁纸接管：{(WallpaperLightingEnabled ? "开" : "关")}，内置灯效：{SelectedBuiltinLightingMode?.Label ?? "关闭"}\n灯没亮的具体表现：\n{hidSection}");
        var version = Uri.EscapeDataString(AppVersion);
        var os = Uri.EscapeDataString(RuntimeInformation.OSDescription);
        Shell.OpenUrl($"https://github.com/DimensionalRadio/DimensionalRadio/issues/new?template=bug_report.yml&title={title}&app-version={version}&os-version={os}&description={description}");
    }

    /// <summary>赞助我们弹窗。</summary>
    [RelayCommand]
    private void OpenSponsor()
    {
        var window = new Views.SponsorWindow();
        if (Application.Current.MainWindow is { } owner) window.Owner = owner;
        window.ShowDialog();
    }

    /// <summary>致谢与版权：主程序版权、全部已加载插件作者与版权署名，以及后续赞助者扩展位。</summary>
    [RelayCommand]
    private void OpenCredits()
    {
        var window = new Views.CreditsWindow(_host.PluginCredits);
        if (Application.Current.MainWindow is { } owner) window.Owner = owner;
        window.ShowDialog();
    }

    /// <summary>开源许可：弹窗列出来，每项能跳到项目主页；插件带进来的库按插件分组列在下面。</summary>
    [RelayCommand]
    private void OpenNotices()
    {
        var window = new Views.OpenSourceWindow(_host.OpenSourceGroups);
        if (System.Windows.Application.Current.MainWindow is { } owner) window.Owner = owner;

        window.ShowDialog();
    }

    /// <summary>许可证弹窗：Apache-2.0 没有官方中文版，前面垫一段中文导读，法律文本保留英文原文。</summary>
    [RelayCommand]
    private void OpenLicense() => ShowLocalText("许可证", "LICENSE",
        "本程序以 Apache License 2.0 发行。简言之：可自由使用、修改和再分发，含商用；贡献者附带专利授权；协议不授予“次元电台”名称的使用权；软件按现状提供，不含担保。协议没有官方中文版，法律效力以下面这份英文原文为准。");

    [RelayCommand]
    private void OpenOnboarding()
    {
        var originalScheme = _runtime.Settings.ColorScheme;
        var window = new Views.OnboardingWindow(_runtime.Settings.Clone(), _runtime.UpdateSettings, isReopen: true);
        if (Application.Current.MainWindow is { } owner) window.Owner = owner;
        if (window.ShowDialog() == true)
        {
            Refresh();
        }
        else if (!string.Equals(_runtime.Settings.ColorScheme, originalScheme, StringComparison.OrdinalIgnoreCase))
        {
            App.ApplyColorScheme(originalScheme);
        }
    }

    private bool _isLoadingPrivacy;

    [RelayCommand]
    private async Task OpenPrivacyAsync()
    {
        if (_isLoadingPrivacy) return;
        _isLoadingPrivacy = true;
        ShowCornerToast("正在获取隐私政策…");

        try
        {
            var remote = await AppUpdateChecker.FetchPrivacyMarkdownAsync(AppVersion, _runtime.Settings.PluginMirror);
            var content = (!string.IsNullOrWhiteSpace(remote)
                ? remote
                : AppUpdateChecker.LoadBestLocalPrivacyMarkdown()).TrimEnd();

            // 只拼接当前已加载且主动声明了隐私政策的插件；没装的插件绝不出现在主程序隐私政策里。
            var pluginPolicies = _host.PluginLegalNotices
                .Where(entry => !string.IsNullOrWhiteSpace(entry.PrivacyPolicy))
                .ToArray();

            if (pluginPolicies.Length > 0)
            {
                var sb = new System.Text.StringBuilder(content);
                sb.Append("\n\n---\n\n## 已安装插件的隐私政策\n");

                foreach (var entry in pluginPolicies)
                {
                    var meta = string.IsNullOrWhiteSpace(entry.Author)
                        ? $"v{entry.Version}"
                        : $"v{entry.Version} · {entry.Author}";
                    sb.Append($"\n### {entry.Name}（{meta}）\n\n");
                    sb.Append(entry.PrivacyPolicy);
                    sb.Append('\n');
                }

                content = sb.ToString();
            }

            var window = new Views.TextContentWindow("隐私政策", content);
            if (Application.Current.MainWindow is { } owner) window.Owner = owner;
            window.ShowDialog();
        }
        finally
        {
            _isLoadingPrivacy = false;
        }
    }

    /// <summary>读程序目录里的文本文件弹窗展示，读不到给出提示，不再扔给系统默认打开方式。</summary>
    private static void ShowLocalText(string title, string fileName, string? intro = null)
    {
        var path = Path.Combine(AppContext.BaseDirectory, fileName);

        if (!File.Exists(path))
        {
            ConfirmWindow.Alert(Application.Current.MainWindow, "打开失败", $"没有找到 {fileName}。");
            return;
        }

        var content = File.ReadAllText(path);
        if (intro is not null) content = intro + "\n\n---\n\n" + content;

        var window = new Views.TextContentWindow(title, content);
        if (System.Windows.Application.Current.MainWindow is { } owner) window.Owner = owner;

        window.ShowDialog();
    }

    private static void OpenInExplorer(string path) => Shell.OpenFolder(path);

}
