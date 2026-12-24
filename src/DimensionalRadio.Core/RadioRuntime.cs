using System.Diagnostics;
using System.Text.Json.Nodes;
using DimensionalRadio.Core.Context;
using DimensionalRadio.Core.Media;
using DimensionalRadio.Core.Media.Comments;
using DimensionalRadio.Core.Media.Notes;
using DimensionalRadio.Core.Media.Playback;
using DimensionalRadio.Core.Lighting;
using DimensionalRadio.Core.Models;
using DimensionalRadio.Core.Storage;
using DimensionalRadio.Core.Wallpaper;

namespace DimensionalRadio.Core;

/// <summary>
/// 把整条链路串起来：读媒体 → 洗数据 → 查作品 → 挑场景 → 调壁纸 → 通知界面。
///
/// 所有状态变化都从这一处发布，界面只订阅 <see cref="StateChanged"/>，不自己拼数据、不自己查库。
/// 事件可能来自任意线程，订阅方负责封送。
/// </summary>
public sealed class RadioRuntime : IDisposable
{
    private static readonly TimeSpan MediaReadTimeout = TimeSpan.FromSeconds(3);

    private readonly SmtcMediaMonitor _monitor = new();
    private readonly AppleMusicOriginalResolver _appleMusic = new();
    private readonly QqMusicDurationReader _qqDurations = new();
    private string _qqDurationLogKey = string.Empty;
    private readonly NetEaseComments _netEaseComments = new();
    private readonly KeyWishes _keyWishes = new();
    private readonly LibraryStore _store;
    private readonly SettingsStore _settings;
    private readonly WorkMatcher _matcher;
    private readonly SceneDispatcher _dispatcher;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _memoryReconcileGate = new(1, 1);
    private readonly object _wallpaperPropertyLock = new();
    private readonly object _smtcDiscoveryLock = new();
    private readonly CancellationTokenSource _lifetime = new();

    private CancellationTokenSource? _appleMatchCts;
    private string _appleMatchAttemptKey = string.Empty;

    // 补进度用的读取器。只认网易云和酷狗，别的播放器直接走 SMTC。
    private readonly IPlaybackSupplement[] _supplements =
    [
        new NetEasePlaybackSupplement(),
        new KuGouPlaybackSupplement()
    ];

    // 高清封面统一在这里处理：网易云直接用内存里的原图地址，酷狗先读引擎内存，读不到再走公开搜索。
    private readonly CoverEnhancer _coverEnhancer = new();
    private readonly HashSet<string> _coverAttempts = new(StringComparer.Ordinal);
    private string _coverAttemptTitle = string.Empty;

    // Apple Music 的 SMTC 位置偏慢，真正的播放时钟藏在 AMPLibraryAgent 进程里。
    private readonly AppleClockReader _appleClock = new();

    private int _progressTicks;

    private IWallpaperProvider _wallpaper;
    private WallpaperSpectrumReader? _audioSpectrumReader;
    private string? _wallpaperAccentHex;
    private string? _accentScenePath;
    private volatile bool _accentSceneInitialized;
    private LibraryTrack? _currentTrack;
    private MatchResult _match = MatchResult.Unmatched;
    private RadioState _state = RadioState.Empty;
    private DateTimeOffset _lastSwitchAt = DateTimeOffset.MinValue;
    private string _lastDecisionReason = string.Empty;

    /// <summary>上次同步给壁纸的播放状态。变了才发一次命令，不每帧刷。</summary>
    private bool? _syncedPlaying;

    /// <summary>前台检测到全屏应用/游戏时临时暂停壁纸。</summary>
    private bool _pausedByFullscreen;

    /// <summary>已因自动节能停止并卸载了壁纸（解除后自动重载当前场景）。</summary>
    private bool _unloadedByAutoPause;

    /// <summary>用户通过托盘或快捷键手动暂停壁纸。</summary>
    private bool _manualWallpaperPaused;

    private CancellationTokenSource? _playbackSyncCts;
    private CancellationTokenSource? _autoUnloadCts;

    /// <summary>手动摆过的偏差：壁纸位置 = 音乐位置 + 这个值。</summary>
    private double _wallpaperOffset;

    /// <summary>当前这条视频有记忆偏差，校准目标换成用户的偏差，不走自动策略。</summary>
    private bool _manualOffsetActive;

    /// <summary>桌面上的场景是用户手动点上去的。切到下一首之前不动它。</summary>
    private bool _manualOverride;

    private int _refreshing;
    private int _pendingRefresh;
    private bool _monitoring;
    private bool _disposed;
    private readonly LightingService _lighting;

    public RadioRuntime(LibraryStore store, SettingsStore settings)
    {
        _store = store;
        _settings = settings;
        _matcher = new WorkMatcher(store);
        _dispatcher = new SceneDispatcher(store);
        _lighting = new LightingService();
        ConfigureLighting(_lighting, settings.Current);
        _lighting.SetShowActive(settings.Current.ShowEnabled);
        _wallpaper = CreateWallpaper(settings.Current);
        _monitor.IgnoreBrowserSessions = settings.Current.IgnoreBrowserSmtc;
        _monitor.SourceEnabledEvaluator = sourceId => _settings.Current.IsSmtcSourceEnabled(sourceId);

        _monitor.Changed += (_, _) => RequestRefresh();
    }

    private static bool AllowWallpaperLighting(RadioSettings settings) =>
        settings.LightingTakeoverEnabled && settings.WallpaperLightingEnabled;

    private static bool HasAnyLighting(RadioSettings settings) =>
        AllowWallpaperLighting(settings) &&
        (settings.WallpaperLightingIcue || settings.WallpaperLightingChroma ||
         settings.WallpaperLightingAsus || settings.WallpaperLightingMaxsun ||
         settings.WallpaperLightingColorful || settings.WallpaperLightingJginyue ||
         settings.WallpaperLightingKeyboard || settings.WallpaperLightingClevo || settings.WallpaperLightingWindows);

    private static void ConfigureLighting(LightingService lighting, RadioSettings settings)
    {
        var master = settings.LightingTakeoverEnabled;
        lighting.Configure(
            master && settings.WallpaperLightingIcue,
            master && settings.WallpaperLightingChroma,
            master && settings.WallpaperLightingAsus,
            master && settings.WallpaperLightingMaxsun,
            master && settings.WallpaperLightingColorful,
            master && settings.WallpaperLightingJginyue,
            master && settings.WallpaperLightingKeyboard,
            master && settings.WallpaperLightingClevo,
            master && settings.WallpaperLightingWindows,
            AllowWallpaperLighting(settings),
            settings.BuiltinLightingMode,
            settings.WallpaperLightingAutoOff);
    }

    /// <summary>把封面/主题强调色交给内置灯效。</summary>
    public void SetLightingAccent(string? accentHex) => _lighting.SetAccentHex(accentHex);

    /// <summary>通知灯效调度器当前是否处于锁屏状态。</summary>
    public void SetLightingSessionLocked(bool locked) => _lighting.SetSessionLocked(locked);

    /// <summary>通知灯效调度器当前是否处于休眠挂起状态。</summary>
    public void SetLightingPowerSuspended(bool suspended) => _lighting.SetPowerSuspended(suspended);

    /// <summary>壁纸总引擎固定在进程内：视频/图片走内置 libmpv，网页走 WebView2。</summary>
    private IWallpaperProvider CreateWallpaper(RadioSettings settings)
    {
        var dll = MpvLibrary.ResolvePath();
        var monitors = settings.EffectiveWallpaperMonitors();
        var engine = new WallpaperEngine(dll, monitors);
        engine.WebMediaTakenOver += () => WebMediaTakenOver?.Invoke(this, EventArgs.Empty);
        engine.WebPropertyUpdateRequested += ApplyWebPropertyUpdate;
        engine.WebLedFrameRequested += frame => _lighting.PushFrame(frame);
        engine.WebCueRequested += request =>
        {
            if (_disposed) return;
            _ = Task.Run(() =>
            {
                try
                {
                    if (_disposed) return;
                    var response = _lighting.HandleCue(request);
                    if (!_disposed) engine.SendWebCueResult(response);
                }
                catch (Exception exception)
                {
                    RadioLog.Warn("处理网页灯光指令失败", exception);
                }
            });
        };
        engine.WebActivityChanged += active => _lighting.SetActive(active);
        engine.WebLyricsSubscriptionChanged += wants => WebLyricsSubscriptionChanged?.Invoke(this, wants);
        engine.WebPlaybackCommandRequested += cmd => _ = HandleWebPlaybackCommandAsync(cmd);
        engine.WebPickFileRequested += req => WebPickFileRequested?.Invoke(this, req);
        engine.WebWallpaperErrorOccurred += (stage, errorType, message, webViewVersion) =>
            WebWallpaperErrorOccurred?.Invoke(stage, errorType, message, webViewVersion);
        engine.SetWebLightingEnabled(HasAnyLighting(settings));
        WebViewEnvironment.ConfigureColorManagement(settings.EnableIccColorManagement);
        DesktopWallpaperWindow.DisableTransitions = settings.WallpaperDisableWindowsTransition;
        engine.UpdateQuality(MpvQualityOptions.FromSettings(settings));
        engine.UpdateAudio(settings.WallpaperAudioEnabled, settings.WallpaperVolume);
        engine.UpdateScaleMode(settings.WallpaperScaleMode);
        engine.UpdateVideoLoadMode(settings.WallpaperVideoLoadMode);
        engine.UpdateTransition(settings.WallpaperTransition);
        engine.UpdateSpectrumReader(_audioSpectrumReader);
        engine.UpdateMedia(BuildWallpaperMedia(_state));

        var mpvReady = !string.IsNullOrWhiteSpace(dll) && File.Exists(dll);
        var webReady = WebViewEnvironment.IsRuntimeAvailable();
        RadioLog.Info($"壁纸总引擎：显示器 {string.Join("、", monitors)}，libmpv {(mpvReady ? "就绪" : "缺失")}，WebView2 {(webReady ? "就绪" : "缺失")}");
        return engine;
    }

    /// <summary>App 把频谱读取入口（PluginHost.ReadAudioSpectrum）接给网页壁纸和内置灯效。</summary>
    public void SetAudioSpectrumReader(WallpaperSpectrumReader? reader)
    {
        _audioSpectrumReader = reader;
        if (_wallpaper is WallpaperEngine engine) engine.UpdateSpectrumReader(reader);
        _lighting.SetSpectrumReader(reader);
    }

    private static WallpaperMediaState? BuildWallpaperMedia(RadioState state)
    {
        var playback = state.Playback;
        if (!playback.HasSession)
            return new WallpaperMediaState(false, false, string.Empty, string.Empty, string.Empty, string.Empty, 0, 0, null);

        return new WallpaperMediaState(
            true,
            playback.IsPlaying,
            playback.Title,
            playback.Artist,
            playback.Album,
            playback.Artist,
            playback.PositionSeconds,
            playback.DurationSeconds,
            playback.Artwork,
            state.Match.Work?.Name,
            state.Match.Kind == MatchKind.None ? null : state.Match.Kind.ToString(),
            playback.CanSeek,
            playback.CanSeekBackward);
    }

    private async Task HandleWebPlaybackCommandAsync(WebPlaybackCommand command)
    {
        if (_disposed) return;
        try
        {
            switch (command.Action)
            {
                case "playPause": await TryPlayPauseAsync().ConfigureAwait(false); break;
                case "next": await TryNextAsync().ConfigureAwait(false); break;
                case "previous": await TryPreviousAsync().ConfigureAwait(false); break;
                case "seek":
                    if (!_state.Playback.CanSeek) break;
                    var currentPos = PlaybackClock.EstimatePosition(_state.Playback, DateTimeOffset.Now);
                    if (command.Value < currentPos && !_state.Playback.CanSeekBackward) break;
                    await TrySeekAsync(command.Value).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception exception)
        {
            RadioLog.Warn($"网页壁纸播控指令执行失败：{command.Action}", exception);
        }
    }

    public event EventHandler<RadioState>? StateChanged;

    /// <summary>设置页保存完一次才喊一次（不走 500ms 轮询的界面需要它才能立刻生效）。</summary>
    public event EventHandler<RadioSettings>? SettingsChanged;

    /// <summary>当前网页壁纸的主题色变了（切场景或属性面板改了 schemecolor）。</summary>
    public event EventHandler? WallpaperAccentChanged;

    /// <summary>网页页面把属性改回了宿主，参数是规范化后的项目根目录；打开着的设置面板据此刷新。</summary>
    public Action<string>? WallpaperPropertiesChanged;

    /// <summary>网页壁纸页面接管媒体信息时触发，界面用它弹桌面提示。</summary>
    public event EventHandler? WebMediaTakenOver;

    /// <summary>网页壁纸页面订阅或取消订阅实时歌词时触发。</summary>
    public event EventHandler<bool>? WebLyricsSubscriptionChanged;

    /// <summary>网页壁纸页面请求弹出系统文件选择器时触发。</summary>
    public event EventHandler<WebPickFileRequest>? WebPickFileRequested;

    /// <summary>网页壁纸引擎运行异常时触发（stage, errorType, message, webViewVersion）。</summary>
    public event Action<string, string, string, string>? WebWallpaperErrorOccurred;

    public void SendWebPickFileResult(int requestId, WebPickedFile? file)
    {
        if (_wallpaper is WallpaperEngine engine) engine.SendWebPickFileResult(requestId, file);
    }

    public bool HasWebLyricsSubscriber => _wallpaper is WallpaperEngine engine && engine.HasWebLyricsSubscriber;

    /// <summary>把当前实时歌词帧推给已订阅的网页壁纸。</summary>
    public void UpdateWallpaperLyrics(WallpaperLyricsState? lyrics)
    {
        if (_wallpaper is WallpaperEngine engine) engine.UpdateLyrics(lyrics);
    }

    /// <summary>当前网页壁纸声明给应用主题色用的颜色，没有就是 null。</summary>
    public string? WallpaperAccentHex => Volatile.Read(ref _wallpaperAccentHex);

    public RadioState State => Volatile.Read(ref _state);
    public LibraryStore Library => _store;
    public RadioSettings Settings => _settings.Current;

    /// <summary>需要直接走存储层（比如统计上报的客户端 ID、落盘）时用。</summary>
    public SettingsStore Store => _settings;
    public IWallpaperProvider Wallpaper => _wallpaper;

    /// <summary>加载网页壁纸的 WE 项目定义，给属性设置面板用。</summary>
    public WeWebProject? TryLoadWeProject(string resourcePath) => WeWebProject.TryLoad(resourcePath);

    /// <summary>某个壁纸项目保存过的用户属性值；没改过返回空表。</summary>
    public IReadOnlyDictionary<string, string> GetWallpaperPropertyOverrides(string resourcePath)
    {
        var project = WeWebProject.TryLoad(resourcePath);
        return project is null
            ? new Dictionary<string, string>()
            : GetOverridesForProject(project) ?? new Dictionary<string, string>();
    }

    /// <summary>属性存盘和通知里用的项目键，设置面板拿它认自己的事件。</summary>
    public string GetWallpaperPropertyStoreKey(string resourcePath)
    {
        var project = WeWebProject.TryLoad(resourcePath);
        return NormalizeProjectKey(project?.RootDirectory ?? resourcePath);
    }

    public JsonObject BuildEffectiveWallpaperProperties(string resourcePath, WeWebProject project) =>
        project.BuildEffectiveProperties(GetOverridesForProject(project));

    /// <summary>保存一条属性值；当前桌面正好是这个项目时立刻推给页面并刷新主题色。</summary>
    public void SaveWallpaperProperty(string resourcePath, string key, string rawJson)
    {
        var project = WeWebProject.TryLoad(resourcePath);
        if (project is null || !project.DefaultProperties.ContainsKey(key)) return;

        string storeKey;
        HashSet<string> oldAssets;
        lock (_wallpaperPropertyLock)
        {
            storeKey = NormalizeProjectKey(project.RootDirectory);
            var settings = Settings.Clone();
            if (!settings.WallpaperPropertyValues.TryGetValue(storeKey, out var values))
            {
                values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                settings.WallpaperPropertyValues[storeKey] = values;
            }
            oldAssets = WebAssetStore.CollectAssetFileNames(values.Values);
            values[key] = rawJson;
            _settings.Save(settings);
        }

        DeleteUnreferencedWebAssets(oldAssets);
        ApplyPropertyChangeIfActive(project, storeKey, key);
    }

    /// <summary>
    /// 网页页面自己改了属性（dradio.setProperty 或 WE 页面写 localStorage），
    /// 按 project.json 定义校验后存盘；确实变了才推回页面并通知设置面板。
    /// </summary>
    public void ApplyWebPropertyUpdate(string resourcePath, JsonObject values)
    {
        var project = WeWebProject.TryLoad(resourcePath);
        if (project is null || values.Count == 0) return;

        var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
        {
            var definition = project.Properties.FirstOrDefault(item =>
                item.IsEditable && string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
            if (definition is null) continue;
            if (!WePropertyValueNormalizer.TryNormalize(definition, value, out var rawJson)) continue;
            normalized[definition.Key] = rawJson;
        }
        if (normalized.Count == 0) return;

        var storeKey = NormalizeProjectKey(project.RootDirectory);
        HashSet<string> oldAssets;
        lock (_wallpaperPropertyLock)
        {
            var settings = Settings.Clone();
            if (!settings.WallpaperPropertyValues.TryGetValue(storeKey, out var stored))
            {
                stored = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                settings.WallpaperPropertyValues[storeKey] = stored;
            }
            oldAssets = WebAssetStore.CollectAssetFileNames(stored.Values);

            var effective = project.BuildEffectiveProperties(stored);
            var changed = false;
            foreach (var (key, rawJson) in normalized)
            {
                var definition = project.Properties.FirstOrDefault(item =>
                    item.IsEditable && string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
                if (definition is null) continue;
                if (!effective.TryGetPropertyValue(definition.Key, out var node) || node is not JsonObject property)
                    continue;

                var currentRaw = property["value"] is { } currentValue &&
                                 WePropertyValueNormalizer.TryNormalize(definition, currentValue, out var normalizedCurrent)
                    ? normalizedCurrent
                    : null;
                if (string.Equals(currentRaw, rawJson, StringComparison.Ordinal)) continue;

                stored[definition.Key] = rawJson;
                changed = true;
            }

            if (!changed) return;
            _settings.Save(settings);
        }

        DeleteUnreferencedWebAssets(oldAssets);
        ApplyPropertyChangeIfActive(project, storeKey, null);
        WallpaperPropertiesChanged?.Invoke(storeKey);
    }

    /// <summary>清掉某个壁纸项目的全部自定义值，恢复 project.json 默认值。</summary>
    public void ResetWallpaperProperties(string resourcePath)
    {
        var project = WeWebProject.TryLoad(resourcePath);
        if (project is null) return;

        var storeKey = NormalizeProjectKey(project.RootDirectory);
        var oldAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_wallpaperPropertyLock)
        {
            if (Settings.WallpaperPropertyValues.ContainsKey(storeKey))
            {
                var settings = Settings.Clone();
                if (settings.WallpaperPropertyValues.TryGetValue(storeKey, out var oldValues))
                    oldAssets = WebAssetStore.CollectAssetFileNames(oldValues.Values);
                settings.WallpaperPropertyValues.Remove(storeKey);
                _settings.Save(settings);
            }
        }

        DeleteUnreferencedWebAssets(oldAssets);
        ApplyPropertyChangeIfActive(project, storeKey, null);
    }

    /// <summary>本地网页壁纸删掉后清掉它的属性存档，并把不再被别的壁纸引用的素材文件一并删掉。</summary>
    public void ForgetWebWallpaperData(string resourcePath)
    {
        if (string.IsNullOrWhiteSpace(resourcePath)) return;
        string storeKey;
        try
        {
            var full = Path.GetFullPath(resourcePath);
            var directory = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
            if (string.IsNullOrWhiteSpace(directory)) return;
            storeKey = NormalizeProjectKey(directory);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_wallpaperPropertyLock)
        {
            var settings = Settings.Clone();
            var matchingKeys = settings.WallpaperPropertyValues.Keys
                .Where(key => string.Equals(NormalizeProjectKey(key), storeKey, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matchingKeys.Count == 0) return;

            foreach (var key in matchingKeys)
            {
                if (!settings.WallpaperPropertyValues.Remove(key, out var values)) continue;
                foreach (var fileName in WebAssetStore.CollectAssetFileNames(values.Values))
                    candidates.Add(fileName);
            }
            _settings.Save(settings);
        }

        DeleteUnreferencedWebAssets(candidates);
    }

    private void DeleteUnreferencedWebAssets(IEnumerable<string> candidateFileNames)
    {
        var candidates = candidateFileNames as IReadOnlyCollection<string> ?? candidateFileNames.ToList();
        if (candidates.Count == 0) return;

        var referenced = WebAssetStore.CollectAssetFileNames(
            Settings.WallpaperPropertyValues.Values.SelectMany(values => values.Values));
        var deleted = WebAssetStore.DeleteUnreferencedAssets(candidates, referenced);
        if (deleted > 0) RadioLog.Info($"已清理 {deleted} 个不再引用的网页壁纸素材");
    }

    private static string NormalizeProjectKey(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path.Trim();
        }
    }

    private IReadOnlyDictionary<string, string>? GetOverridesForProject(WeWebProject project)
    {
        var key = NormalizeProjectKey(project.RootDirectory);
        return Settings.WallpaperPropertyValues.TryGetValue(key, out var values) ? values : null;
    }

    private void ApplyPropertyChangeIfActive(WeWebProject project, string storeKey, string? changedKey)
    {
        var active = _state.CurrentScene;
        if (active is null || active.ResourceType != SceneResourceType.Web) return;

        var activeProject = WeWebProject.TryLoad(active.ResourcePath);
        var activeKey = NormalizeProjectKey(activeProject?.RootDirectory
            ?? (WeWebProject.IsHtml(active.ResourcePath) ? Path.GetDirectoryName(active.ResourcePath) ?? active.ResourcePath : active.ResourcePath));
        if (!string.Equals(activeKey, storeKey, StringComparison.OrdinalIgnoreCase)) return;

        var target = activeProject ?? project;
        var effective = target.BuildEffectiveProperties(GetOverridesForProject(target));
        if (_wallpaper is WallpaperEngine engine) engine.UpdateWebProperties(effective, changedKey);
        UpdateWallpaperAccentForScene(active, force: true);
    }

    private void UpdateWallpaperAccentForScene(Scene? scene, bool force = false)
    {
        var key = scene is { ResourceType: SceneResourceType.Web } ? scene.ResourcePath : null;
        if (!force && _accentSceneInitialized && string.Equals(_accentScenePath, key, StringComparison.OrdinalIgnoreCase))
            return;

        _accentSceneInitialized = true;
        _accentScenePath = key;

        string? hex = null;
        if (scene is { ResourceType: SceneResourceType.Web } && !string.IsNullOrWhiteSpace(scene.ResourcePath))
        {
            var project = WeWebProject.TryLoad(scene.ResourcePath);
            if (project is not null)
                hex = WeWebProject.ResolveSchemeColorHex(project.BuildEffectiveProperties(GetOverridesForProject(project)));
        }

        var previous = Interlocked.Exchange(ref _wallpaperAccentHex, hex);
        if (!string.Equals(previous, hex, StringComparison.OrdinalIgnoreCase))
            WallpaperAccentChanged?.Invoke(this, EventArgs.Empty);
    }
    public AppleMusicOriginalResolver AppleMusicResolver => _appleMusic;
    public NetEaseComments NetEaseComments => _netEaseComments;
    public KeyWishes KeyWishes => _keyWishes;

    /// <summary>让壁纸后端把桌面当前画面存成一张图，首页拿去做场景预览。</summary>
    /// <summary>将当前壁纸画面（图片直用，视频/网页等待首帧后截帧）同步到 Windows 桌面背景 / 锁屏图片。</summary>
    private async Task SyncSystemWallpapersAsync(
        string resourcePath,
        SceneResourceType resourceType,
        bool overrideDesktop,
        bool overrideLockScreen)
    {
        try
        {
            string? imagePath = null;
            if (resourceType == SceneResourceType.Image)
            {
                var ext = Path.GetExtension(resourcePath).ToLowerInvariant();
                if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp")
                    imagePath = resourcePath;
            }

            if (imagePath is null)
            {
                await Task.Delay(450);
                var capturePath = Path.Combine(AppPaths.ThumbnailDirectory, "active-desktop-sync.png");
                if (TryCaptureWallpaperFrame(resourcePath, capturePath) && File.Exists(capturePath))
                    imagePath = capturePath;
            }

            if (string.IsNullOrWhiteSpace(imagePath)) return;

            if (overrideDesktop)
                WindowsWallpaperSync.ApplyDesktopWallpaper(imagePath);

            if (overrideLockScreen)
                await WindowsWallpaperSync.ApplyLockScreenAsync(imagePath);
        }
        catch (Exception exception)
        {
            RadioLog.Warn("同步系统桌面/锁屏图片失败", exception);
        }
    }

    public bool TryCaptureWallpaperFrame(string resourcePath, string imagePath) =>
        _wallpaper is WallpaperEngine engine && engine.TryCaptureFrame(resourcePath, imagePath);
    public bool IsMonitoring => _monitoring;
    public bool IsWallpaperManuallyPaused => _manualWallpaperPaused;

    /// <summary>
    /// 以文件系统为准对账壁纸记忆。启动、打开壁纸中心和监听到下载目录变化时调用，
    /// 用户绕过程序手动删掉视频后，旧偏差不会继续套在下一条视频上。
    /// </summary>
    public async Task<VideoMemoryReconcileResult> ReconcileVideoMemoriesAsync()
    {
        await _memoryReconcileGate.WaitAsync();
        try
        {
            var directory = Settings.VideoDirectory;
            var extra = new List<string>();
            if (!string.IsNullOrWhiteSpace(Settings.DefaultScenePath))
                extra.Add(Settings.DefaultScenePath);

            return await Task.Run(() => _store.ReconcileVideoMemories(directory, extra));
        }
        finally
        {
            _memoryReconcileGate.Release();
        }
    }

    /// <summary>手动暂停或恢复壁纸渲染（供托盘菜单和全局快捷键复用）。</summary>
    public void ToggleWallpaperPaused()
    {
        _manualWallpaperPaused = !_manualWallpaperPaused;
        RadioLog.Info(_manualWallpaperPaused ? "用户手动暂停壁纸" : "用户手动恢复壁纸");
        if (_state.CurrentScene is not null)
            SyncWallpaperPlayback(EffectiveWallpaperShouldPlay());
    }

    /// <summary>按指定状态暂停或恢复壁纸播放（用于保护机制或外部控制）。</summary>
    public void SetWallpaperPaused(bool paused)
    {
        if (_manualWallpaperPaused == paused) return;
        ToggleWallpaperPaused();
    }

    private bool EffectiveWallpaperShouldPlay(bool? playbackPlaying = null)
    {
        if (_manualWallpaperPaused) return false;
        if ((Settings.WallpaperPauseMode != WallpaperPauseMode.Off || Settings.PauseOnBattery) && _pausedByFullscreen) return false;

        // 默认场景不跟音乐走，没人播放也得自己循环。
        if (IsDesktopScene(_state.CurrentScene)) return true;

        return playbackPlaying ?? (State.Playback.HasSession && State.Playback.IsPlaying);
    }

    /// <summary>向当前外部播放器发送 SMTC 播控指令。</summary>
    public Task<bool> TryPlayPauseAsync() => _monitor.TryPlayPauseAsync();
    public Task<bool> TryPreviousAsync() => _monitor.TryPreviousAsync();
    public Task<bool> TryNextAsync() => _monitor.TryNextAsync();

    /// <summary>当前用户手动锁定的 SMTC 规范化音源键；null 表示自动选择（系统焦点优先）。</summary>
    public string? LockedSmtcSourceKey => _monitor.LockedSourceKey;

    /// <summary>枚举当前所有活跃 SMTC 会话摘要（含已禁用会话）。</summary>
    public IReadOnlyList<SmtcSessionSummary> GetActiveSmtcSessions() => _monitor.GetActiveSessions();

    /// <summary>异步枚举当前活跃 SMTC 会话并补全尚未缓存的曲目标题。</summary>
    public Task<IReadOnlyList<SmtcSessionSummary>> GetActiveSmtcSessionsAsync(CancellationToken cancellationToken = default) =>
        _monitor.GetActiveSessionsAsync(cancellationToken);

    /// <summary>手动锁定到指定 SMTC 音源；若该音源此前被禁用，会自动启用后再锁定。</summary>
    public void LockSmtcSource(string sourceIdOrKey, string? displayName = null)
    {
        var key = PlaybackSourceCatalog.NormalizeSourceKey(sourceIdOrKey);
        if (key.Length == 0) return;

        if (!_settings.Current.IsSmtcSourceEnabled(sourceIdOrKey))
        {
            SetSmtcSourceEnabled(sourceIdOrKey, displayName, enabled: true);
        }

        _monitor.LockSource(key);
        RadioLog.Info($"[音源] 已锁定 SMTC 音源：{displayName ?? key}（{key}）");
        RequestRefresh(force: true);
    }

    /// <summary>解除 SMTC 音源锁定，恢复系统焦点优先的自动选择策略。</summary>
    public void UnlockSmtcSource()
    {
        if (string.IsNullOrWhiteSpace(_monitor.LockedSourceKey)) return;
        _monitor.UnlockSource();
        RadioLog.Info("[音源] 已解除音源锁定，恢复自动选择");
        RequestRefresh(force: true);
    }

    /// <summary>快捷启用或屏蔽指定 SMTC 音源；屏蔽当前已锁定音源时自动解除锁定并回退到其余可用音源。</summary>
    public void SetSmtcSourceEnabled(string sourceIdOrKey, string? displayName, bool enabled)
    {
        var key = PlaybackSourceCatalog.NormalizeSourceKey(sourceIdOrKey);
        if (key.Length == 0) return;

        var settings = Settings.Clone();
        if (!settings.SmtcSources.TryGetValue(key, out var config))
        {
            config = new SmtcSourceConfig();
            settings.SmtcSources[key] = config;
        }

        if (string.IsNullOrWhiteSpace(config.DisplayName))
        {
            config.DisplayName = !string.IsNullOrWhiteSpace(displayName)
                ? displayName.Trim()
                : PlaybackSourceCatalog.Resolve(sourceIdOrKey).DisplayName;
        }

        config.Enabled = enabled;

        if (!enabled && string.Equals(_monitor.LockedSourceKey, key, StringComparison.OrdinalIgnoreCase))
            _monitor.UnlockSource();

        RadioLog.Info($"[音源] {(enabled ? "已启用" : "已屏蔽")} SMTC 音源：{config.DisplayName}（{key}）");
        UpdateSettings(settings);
    }

    /// <summary>把新发现的活跃 SMTC 应用记入配置表（覆盖项留 null，不改变默认启用/补偿/取词策略）。</summary>
    private void RecordDiscoveredSmtcSources(IReadOnlyList<SmtcSessionSummary> sessions)
    {
        if (sessions.Count == 0) return;

        lock (_smtcDiscoveryLock)
        {
            var current = _settings.Current;
            var needsSave = false;

            foreach (var session in sessions)
            {
                if (string.IsNullOrWhiteSpace(session.SourceKey)) continue;
                if (!current.SmtcSources.TryGetValue(session.SourceKey, out var existing) ||
                    (string.IsNullOrWhiteSpace(existing.DisplayName) && !string.IsNullOrWhiteSpace(session.DisplayName)))
                {
                    needsSave = true;
                    break;
                }
            }

            if (!needsSave) return;

            var updated = current.Clone();
            foreach (var session in sessions)
            {
                if (string.IsNullOrWhiteSpace(session.SourceKey)) continue;
                if (!updated.SmtcSources.TryGetValue(session.SourceKey, out var entry))
                {
                    updated.SmtcSources[session.SourceKey] = new SmtcSourceConfig
                    {
                        DisplayName = session.DisplayName
                    };
                }
                else if (string.IsNullOrWhiteSpace(entry.DisplayName) && !string.IsNullOrWhiteSpace(session.DisplayName))
                {
                    entry.DisplayName = session.DisplayName;
                }
            }

            _settings.Save(updated);
        }
    }

    /// <summary>
    /// 拖进度条。播放器收到指令后不一定马上把新位置报回来，这里先把锚点挪过去，
    /// 界面当场就跟上；校准那边看到位置和锚点差不多，也不会把这一下判成"时间轴没跟上"。
    /// </summary>
    public async Task<bool> TrySeekAsync(double seconds)
    {
        var ok = await _monitor.TrySeekAsync(seconds).ConfigureAwait(false);
        if (!ok) return false;

        var current = State;
        var updated = current with
        {
            Playback = current.Playback with
            {
                PositionSeconds = Math.Clamp(seconds, 0, current.Playback.DurationSeconds),
                TimelineUpdatedAt = DateTimeOffset.Now
            }
        };
        Volatile.Write(ref _state, updated);
        SyncWallpaperMedia(updated);

        // 用户拖了进度条，新位置是他指定的，不用再按"新歌开头"去验播放器接下来的读数。
        _handoverKey = string.Empty;
        Interlocked.Exchange(ref _handoverStartTicks, DateTimeOffset.MinValue.UtcTicks);

        return true;
    }

    /// <summary>开始监听系统媒体。重复调用无副作用。</summary>
    public void StartMonitoring()
    {
        if (_monitoring || _disposed) return;

        _monitor.Start();
        _monitoring = true;
        RequestRefresh();
        // 后台进度补充循环，不等它 —— 没人读这个 Task，存下来也没用。
        _ = Task.Run(ProgressLoopAsync);
        RadioLog.Info("开始监听系统媒体");
    }

    /// <summary>
    /// 每半秒问一次补充器。读到了就悄悄改进度，不发状态事件 —— 界面自己的节拍会来读 State。
    /// </summary>
    private async Task ProgressLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));

        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token))
            {
                if (_disposed) return;

                try
                {
                    // 先让内存补充器（网易云 / 酷狗）把精确到小数 / 毫秒的时长与位置写进快照，
                    // 再做时间轴校准和壁纸对齐：否则首拍会用 SMTC 的整秒时长算偏移，之后的半秒误差又落在容差内。
                    PumpProgress();

                    // 时间轴每拍都拉一次真值，拖动和暂停这类插值算不准的地方最多半秒就跟上。
                    // 封面补刷、冷启动补探这些要发请求的活留在三拍档，别跟着涨上来。
                    CalibrateProgress(++_progressTicks);

                    // 网页壁纸的时间轴由宿主推，进度只是悄悄写进快照的话页面收不到；
                    // 每拍同步一次，位置没变时后端自己会跳过重复消息。
                    SyncWallpaperMedia(State);

                    // 每两拍（约 1 秒）检查一次前台是否进入/退出全屏应用，自动暂停或恢复壁纸。
                    if (_progressTicks % 2 == 0)
                    {
                        CheckFullscreenPause();
                        CheckPreviewFinished();
                    }

                    ApplyCover();
                }
                catch (Exception exception)
                {
                    RadioLog.Warn("补充播放进度时出错", exception);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 退出时正常结束。
        }
    }

    private string _artworkRetryKey = string.Empty;
    private int _artworkRetryCount;
    private DateTimeOffset _lastTimelineWarnAt;
    private string _appleClockKey = string.Empty;
    private bool _appleClockPending;
    private long _lastSupplementUtcTicks;

    private void MarkSupplementFresh() =>
        Interlocked.Exchange(ref _lastSupplementUtcTicks, DateTimeOffset.UtcNow.UtcTicks);

    private bool IsSupplementFresh()
    {
        var ticks = Interlocked.Read(ref _lastSupplementUtcTicks);
        return ticks > 0 && (DateTimeOffset.UtcNow - new DateTimeOffset(ticks, TimeSpan.Zero)).TotalSeconds <= 3.0;
    }

    // 换歌从这里自己认：曲名或来源一变就算一次。刷新线程那边也可能并发改状态，
    // 拿它写的时间当窗口起点会慢半拍，那一拍就拦不住残留读数。
    private string _handoverKey = string.Empty;
    private long _handoverStartTicks = DateTimeOffset.MinValue.UtcTicks;
    private long _handoverReportedSong = long.MinValue;

    // 上一次归零的时刻。播放器切一首歌会把歌名分两步报，窗口内的第二次不算新换歌。
    private long _zeroedAtTicks = DateTimeOffset.MinValue.UtcTicks;

    // 换歌后这么久以内，播放器报的读数要先验明是不是新歌的。
    private const double HandoverWindow = 10;

    // 换歌窗口内的读数，是上一首残留的就别要。两条判据：
    // 时间戳早于换歌时刻 —— 上一首停了，它的时间轴不会再更新；
    // 位置比换歌后过去的秒数还大 —— 新歌是从头播的，走不出这个数（留三秒余量给检测和上报的延迟）。
    // QQ 切歌途中会把上一首的位置连着刷新十来秒，时间戳还是新的，只靠第一条拦不住。
    private static bool IsPreviousSongRemnant(double position, DateTimeOffset reportedAt, double sinceSongChanged, DateTimeOffset songChangedAt)
    {
        if (reportedAt < songChangedAt) return true;
        return position > sinceSongChanged + 3;
    }

    private DateTimeOffset _lastPlaceholderAt = DateTimeOffset.MinValue;

    /// <summary>
    /// 拿 SMTC 的真实时间轴覆盖掉插值结果。暂停久了再继续、拖动进度条这些情况，
    /// 只靠插值会算出一个越来越离谱的位置，这里每拍拉回一次正轨。
    /// 顺便兜底两件事，这两件都要发请求，三拍（约 1.5 秒）才做一次：冷启动漏认会话补刷、播放器封面晚到补刷（每首歌最多补试 3 次）。
    /// </summary>
    private void CalibrateProgress(int beat)
    {
        var current = State;
        if (!current.Playback.HasSession)
        {
            if (beat % 3 == 0 && _monitor.HasAnySession()) RequestRefresh();
            return;
        }

        if (beat % 3 == 0 && current.Playback.Artwork is not { Length: > 0 })
        {
            var key = $"{current.Playback.SourceId}\u0001{current.Playback.Title}\u0001{current.Playback.Artist}";
            if (!string.Equals(key, _artworkRetryKey, StringComparison.Ordinal))
            {
                _artworkRetryKey = key;
                _artworkRetryCount = 0;
            }

            if (_artworkRetryCount < 3)
            {
                _artworkRetryCount++;
                RequestRefresh();
            }
        }

        // 壁纸跟随只看播放快照，哪一种播放器都该对齐 —— 这里不能放在补充器的早退后面。
        SyncWallpaperProgress(current.Playback);

        // 精准进度总开关：开着就走各家自己的读法（网易云、酷狗读内存，Apple 读 CMTimebase），
        // 关掉就统一退回播放器上报的时间轴。
        var useSupplement = _settings.Current.UsePlaybackSupplement;

        // 有内存补充器的播放器在补充器正常工作时以补充器为准；若补充器失效超 3 秒则自动退回 SMTC 兜底。
        if (useSupplement && _supplements.Any(item => item.Matches(current.Playback.SourceId)) && IsSupplementFresh()) return;

        var profile = current.Playback.Profile;
        var isApple = profile.Timeline == PlaybackTimelineKind.AppleMusicClock;
        if (ReadTimelineBest(isApple && _appleClockPending) is not { } timeline) return;

        // 播放器报的位置和真正出声之间隔着输出缓冲，各家的缓冲不一样，只能靠听感补。
        // 优先应用当前 SMTC 音源的独立补偿，未覆盖时回退全局进度补偿；走内存补充器的（网易云、酷狗）不经过这里。
        var lead = _settings.Current.GetEffectiveProgressLeadMs(current.Playback.SourceId) / 1000.0;
        var position = timeline.Position;
        var reportedAt = timeline.ReportedAt;
        var clocked = false;

        // Apple Music 走的是别的进程出声，SMTC 那份位置整秒跳、还比实际晚一秒多。
        // AMPLibraryAgent 里那份 CMTimebase 才是它的播放时钟，读到了就以它为准。
        // 切歌会换时钟对象，这里当场作废旧地址，后台慢慢重新认领，期间用 SMTC 和插值顶着。
        if (useSupplement && isApple)
        {
            var clockKey = $"{current.Playback.Title}\u0001{current.Playback.Artist}";
            if (!string.Equals(clockKey, _appleClockKey, StringComparison.Ordinal))
            {
                _appleClockKey = clockKey;
                _appleClock.Invalidate();
                _appleClockPending = true;
            }

            if (_appleClock.ReadPosition(timeline.Position, timeline.Duration, current.Playback.IsPlaying) is { } clock)
            {
                position = clock;
                reportedAt = DateTimeOffset.Now;
                clocked = true;

                if (_appleClockPending)
                {
                    _appleClockPending = false;
                    RadioLog.Info($"[进度] Apple 时钟接上：SMTC {timeline.Position:0.00}s，时钟 {clock:0.00}s，差 {clock - timeline.Position:0.00}s");
                }
            }
        }

        var now = DateTimeOffset.Now;

        // 曲名或来源一变就是换歌，窗口从现在重新计时，本拍记为换歌起点。
        var handoverKey = $"{current.Playback.SourceId}\u0001{current.Playback.Title}";
        if (!string.Equals(handoverKey, _handoverKey, StringComparison.Ordinal))
        {
            _handoverKey = handoverKey;
            Interlocked.Exchange(ref _handoverStartTicks, now.UtcTicks);
        }

        var handoverStart = new DateTimeOffset(Interlocked.Read(ref _handoverStartTicks), TimeSpan.Zero);
        var sinceSongChanged = (now - handoverStart).TotalSeconds;

        // 位置以播放器上报为准，但只认新鲜的读数（时间轴是一秒多以内更新的）。
        // 两次上报之间、缓冲卡住的时候读数不新鲜，这一拍不写，界面按上一次读数自己往前推。
        if (!clocked)
        {
            // 切歌那一两拍播放器常先报成暂停，位置还是上一首的；残留判定要排在播放状态前面。
            var remnant = sinceSongChanged < HandoverWindow &&
                IsPreviousSongRemnant(timeline.Position, timeline.ReportedAt, sinceSongChanged, handoverStart);

            if (remnant)
            {
                if ((now - _lastTimelineWarnAt).TotalSeconds > 3)
                {
                    _lastTimelineWarnAt = now;
                    RadioLog.Info($"[进度] 换歌后播放器还报着 {timeline.Position:0.0}s，等它更新");
                }

                return;
            }

            if (!current.Playback.IsPlaying)
            {
                // 暂停后无音频输出缓冲延迟，只刷新时间戳为当前，免得恢复播放时按旧时间戳一下推出老远。
                reportedAt = now;
            }
            else if ((now - timeline.ReportedAt).TotalSeconds <= 1.2)
            {
                position += lead;
            }
            else if ((now - current.Playback.TimelineUpdatedAt).TotalSeconds > 20)
            {
                // 读数长时间不更新（有的播放器只在拖动时才报一次），本地推算不能一直挂在旧时间戳上，
                // 用当前推算的位置重新记一次起点。
                position = PlaybackClock.EstimatePosition(current.Playback, now);
                reportedAt = now;
            }
            else
            {
                return;
            }
        }

        position = Math.Clamp(position, 0, timeline.Duration);

        // 每次换歌只记一次：多久接上了播放器的读数、接的是哪个位置。进度要是有问题，看这一行就知道卡在哪一步。
        // 换歌前的最后一拍还带着旧标记，不算在这次换歌里。
        if (!clocked && handoverStart != DateTimeOffset.MinValue &&
            Interlocked.Exchange(ref _handoverReportedSong, _handoverStartTicks) != _handoverStartTicks)
        {
            RadioLog.Info($"[进度] 换歌 {sinceSongChanged:0.0}s 后接上播放器读数 {position:0.0}s");
        }

        // 这拍用了快照里几十毫秒前的锚点，期间可能换了歌或被拖动过。
        // 写入前拿最新快照核对锚点，动过就作废本拍，不然旧位置会把归零覆盖回去。
        while (true)
        {
            var latest = Volatile.Read(ref _state);
            if (latest.Playback.TimelineUpdatedAt != current.Playback.TimelineUpdatedAt ||
                Math.Abs(latest.Playback.PositionSeconds - current.Playback.PositionSeconds) > 0.01)
                return;

            var updated = latest with
            {
                Playback = latest.Playback with
                {
                    // 切歌瞬间 QQ 音乐常先发新歌名再更新 Timeline，首帧可能拿到上一首歌的旧时长；
                    // ReadTimeline 已经过 SanitizeDuration 过滤异常假时长，合法的新时长必须及时覆盖进来。
                    DurationSeconds = timeline.Duration,
                    PositionSeconds = position,
                    TimelineUpdatedAt = reportedAt
                }
            };

            if (ReferenceEquals(Interlocked.CompareExchange(ref _state, updated, latest), latest)) return;
        }
    }

    /// <summary>
    /// 仅在 Apple Music 尚未接管 CMTimebase 时做防滞后多采样，其余播放器单次直读不卡 120ms。
    /// 选值优先认更晚的 ReportedAt（保留回拖与切歌归零），仅同时间戳时取更靠前位置。
    /// </summary>
    private (double Position, double Duration, DateTimeOffset ReportedAt)? ReadTimelineBest(bool sampleMultiple)
    {
        if (_monitor.ReadTimeline() is not { } picked) return null;
        if (!sampleMultiple) return picked;

        for (var i = 0; i < 2; i++)
        {
            Thread.Sleep(60);

            if (_monitor.ReadTimeline() is not { } next) continue;
            if (next.ReportedAt > picked.ReportedAt ||
                (next.ReportedAt == picked.ReportedAt && next.Position > picked.Position))
            {
                picked = next;
            }
        }

        return picked;
    }

    private void CancelPendingAutoUnload()
    {
        var oldCts = Interlocked.Exchange(ref _autoUnloadCts, null);
        oldCts?.Cancel();
        oldCts?.Dispose();
    }

    private void ScheduleAutoUnload()
    {
        var nextCts = new CancellationTokenSource();
        var oldCts = Interlocked.Exchange(ref _autoUnloadCts, nextCts);
        oldCts?.Cancel();
        oldCts?.Dispose();
        var token = nextCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3000, token);
                await _gate.WaitAsync(token);
                try
                {
                    if (!_pausedByFullscreen
                        || Settings.WallpaperPauseAction != WallpaperPauseAction.StopAndFreeMemory
                        || _unloadedByAutoPause
                        || _state.CurrentScene is null)
                    {
                        return;
                    }

                    var oldSync = Interlocked.Exchange(ref _playbackSyncCts, null);
                    oldSync?.Cancel();
                    oldSync?.Dispose();

                    await _wallpaper.CloseAsync(token);
                    _unloadedByAutoPause = true;
                    _syncedPlaying = null;
                    RadioLog.Info("自动节能：壁纸已停止并释放内存");
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                RadioLog.Warn("自动节能卸载壁纸失败", exception);
            }
        });
    }

    private async Task RestoreFromAutoUnloadAsync()
    {
        CancelPendingAutoUnload();
        await _gate.WaitAsync();
        try
        {
            if (!_unloadedByAutoPause) return;
            _unloadedByAutoPause = false;

            if (_state.CurrentScene is { } scene && !string.IsNullOrWhiteSpace(scene.ResourcePath))
            {
                var (ok, error) = await SwitchWallpaperAsync(
                    scene.Name,
                    scene.ResourcePath,
                    scene.ResourceType,
                    loadOffset: !IsDesktopScene(scene));
                if (!ok && error is not null)
                    RadioLog.Warn($"自动节能恢复壁纸失败：{error}");
                else
                    SyncWallpaperPlayback(EffectiveWallpaperShouldPlay());
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void CheckFullscreenPause()
    {
        var shouldPause = FullscreenDetector.ShouldAutoPause(Settings, out var reason);
        if (shouldPause == _pausedByFullscreen) return;

        _pausedByFullscreen = shouldPause;
        if (shouldPause)
        {
            RadioLog.Info(Settings.WallpaperPauseAction == WallpaperPauseAction.StopAndFreeMemory
                ? $"检测到自动节能条件（{reason}），先暂停壁纸并在 3 秒后释放内存"
                : $"检测到自动暂停条件（{reason}），暂停壁纸");
            if (_state.CurrentScene is not null)
            {
                SyncWallpaperPlayback(EffectiveWallpaperShouldPlay());
                if (Settings.WallpaperPauseAction == WallpaperPauseAction.StopAndFreeMemory)
                    ScheduleAutoUnload();
            }
        }
        else
        {
            CancelPendingAutoUnload();
            RadioLog.Info("自动节能条件已解除，恢复壁纸");
            if (_unloadedByAutoPause)
                _ = RestoreFromAutoUnloadAsync();
            else if (_state.CurrentScene is not null)
                SyncWallpaperPlayback(EffectiveWallpaperShouldPlay());
        }
    }

    /// <summary>
    /// 把播放状态同步给壁纸。切歌时播放器状态会抖几下，所以先等 400 毫秒稳定下来，
    /// 期间又变了就取消上一次，只发最后一条 —— 不然 --play 和 --pause 会乱序抢着执行。
    /// </summary>
    private void SyncWallpaperPlayback(bool playing)
    {
        if (_unloadedByAutoPause) return;
        if (_syncedPlaying == playing) return;
        _syncedPlaying = playing;

        var nextCts = new CancellationTokenSource();
        var oldCts = Interlocked.Exchange(ref _playbackSyncCts, nextCts);
        oldCts?.Cancel();
        oldCts?.Dispose();
        var token = nextCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                // 暂停保留 350ms 防抖（避开切歌瞬间闪停），恢复播放缩短到 100ms 更跟手。
                await Task.Delay(playing ? 100 : 350, token);

                // 恢复播放前立刻用更紧的容差核对一次时间轴，消掉暂停/恢复防抖带来的半拍偏差。
                if (playing) AlignWallpaperNow(State.Playback, toleranceSeconds: 0.25, "恢复播放对齐");

                await _wallpaper.SetPlayingAsync(playing, token);
                RadioLog.Info($"壁纸：{(playing ? "播放" : "暂停")}");
            }
            catch (OperationCanceledException)
            {
                // 又有新状态来了，这次作废。
            }
            catch (WallpaperException exception)
            {
                RadioLog.Warn("同步壁纸播放状态失败", exception);
            }
        });
    }

    /// <summary>
    /// 壁纸对齐用的歌曲时长：QQ 音乐 SMTC 只报到整秒，改读进程内存里的毫秒级时长，避免尾部对齐差半秒。
    /// 其他播放器沿用播放快照里的时长（网易云 / 酷狗补充器本来就读到小数或毫秒）；读不到时回退原值。
    /// </summary>
    private double WallpaperSongDuration(PlaybackSnapshot playback)
    {
        var fallback = playback.DurationSeconds;
        if (fallback <= 0 || !playback.Profile.PreciseDuration)
            return fallback;

        if (!_qqDurations.TryRead(playback.SourceId, fallback, out var precise)) return fallback;

        if (Math.Abs(precise - fallback) >= 0.02)
        {
            var key = $"{playback.Title}\u0001{playback.Artist}";
            if (!string.Equals(key, _qqDurationLogKey, StringComparison.Ordinal))
            {
                _qqDurationLogKey = key;
                RadioLog.Info($"壁纸：QQ 音乐精确时长 {precise:0.000}s（播放器上报 {fallback:0.###}s，仅用于时长对齐）");
            }
        }

        return precise;
    }

    /// <summary>
    /// 定时闭环校准：平时容差放宽到 1.0s，避免正常播放时频繁 seek 导致画面顿挫。
    /// </summary>
    private void SyncWallpaperProgress(PlaybackSnapshot playback) =>
        AlignWallpaperNow(playback, toleranceSeconds: 1.0, _manualOffsetActive ? "按记忆偏差校准" : "闭环校准");

    /// <summary>
    /// 统一时间轴对齐入口：壁纸目标 = AlignToCircle(实时音乐位置 + 有效偏移, 视频时长)。
    /// 自动模式下 10 秒内做尾部对齐，手动模式下按用户偏移跟；短片自动按片长折返循环。
    /// </summary>
    private void AlignWallpaperNow(PlaybackSnapshot playback, double toleranceSeconds, string reason)
    {
        if (_state.CurrentScene is null || IsDesktopScene(_state.CurrentScene)) return;
        if (_manualWallpaperPaused || ((Settings.WallpaperPauseMode != WallpaperPauseMode.Off || Settings.PauseOnBattery) && _pausedByFullscreen)) return;
        if (!playback.IsPlaying || playback.DurationSeconds <= 0) return;
        var songDuration = WallpaperSongDuration(playback);

        // 撞上后台正在 seek 时这一拍会读不到，等下一拍再算，别当成这一首坏了。
        var wallpaperPosition = _wallpaper.ReadPositionSeconds();
        if (wallpaperPosition is null) return;

        var wallpaperDuration = _wallpaper.ReadDurationSeconds();
        if (wallpaperDuration is not > 0.5) return;

        var musicPosition = PlaybackClock.EstimatePosition(playback, DateTimeOffset.Now);
        var effectiveOffset = EffectiveOffset(songDuration, wallpaperDuration.Value);
        var goal = AlignToCircle(musicPosition + effectiveOffset, wallpaperDuration.Value);

        // 环形最短差值：折返到另一圈另一头时挑更近的方向纠。
        var delta = goal - wallpaperPosition.Value;
        if (delta > wallpaperDuration.Value / 2) delta -= wallpaperDuration.Value;
        if (delta < -wallpaperDuration.Value / 2) delta += wallpaperDuration.Value;

        if (Math.Abs(delta) < toleranceSeconds) return;

        if (_wallpaper.SeekSeconds(goal))
            RadioLog.Info($"壁纸：{reason} {wallpaperPosition.Value:0.0}s → {goal:0.0}s" +
                $"（偏差 {delta:+0.0;-0.0}s，偏移 {effectiveOffset:+0.0;-0.0}s）");
    }

    /// <summary>
    /// 自动模式下的基准偏移：视频比音频略长 10 秒以内时做尾部对齐，让画面和音乐一起收尾；
    /// 其余情况（比歌短或长得多）归零，老实按片长循环。
    /// </summary>
    private static double ComputeAutoOffset(double playbackDuration, double wallpaperDuration)
    {
        const double tailAlignWindow = 10;
        var overshoot = wallpaperDuration - playbackDuration;
        return playbackDuration > 0 && overshoot is > 0 and <= tailAlignWindow ? overshoot : 0;
    }

    private double EffectiveOffset(double playbackDuration, double wallpaperDuration) =>
        _manualOffsetActive ? _wallpaperOffset : ComputeAutoOffset(playbackDuration, wallpaperDuration);

    /// <summary>把时间点折进片长范围里，负数也能收回来。</summary>
    private static double AlignToCircle(double seconds, double duration)
    {
        var folded = seconds % duration;
        if (folded < 0) folded += duration;

        return Math.Clamp(folded, 0, Math.Max(0, duration - 0.5));
    }

    /// <summary>壁纸控制台要显示的实时数字。没有场景或读不到时长就返回 null。</summary>
    public WallpaperConsoleState? ReadWallpaperConsole()
    {
        if (_state.CurrentScene is null) return null;

        var position = _wallpaper.ReadPositionSeconds();
        var duration = _wallpaper.ReadDurationSeconds();
        if (position is null || duration is not > 0.5) return null;

        return new WallpaperConsoleState(position.Value, duration.Value, _wallpaperOffset, _manualOffsetActive);
    }

    /// <summary>
    /// 微调壁纸偏移（±0.5s）：直接改偏差值再按实时音乐位置对齐，保证 +0.5 / -0.5 严格可逆；
    /// 首次从自动模式微调时以自动基准偏移（含 10s 内尾部对齐）为起点，不会吞掉原对齐位置。
    /// </summary>
    public Task<bool> NudgeWallpaperAsync(double deltaSeconds) =>
        Task.Run(() =>
        {
            var duration = _wallpaper.ReadDurationSeconds();
            if (duration is not > 0.5) return false;

            var scene = _state.CurrentScene;
            var playback = State.Playback;
            if (scene is not null && playback.HasSession && playback.DurationSeconds > 0)
            {
                var songDuration = WallpaperSongDuration(playback);
                var nextOffset = EffectiveOffset(songDuration, duration.Value) + deltaSeconds;
                var musicPosition = PlaybackClock.EstimatePosition(playback, DateTimeOffset.Now);
                var goal = AlignToCircle(musicPosition + nextOffset, duration.Value);
                if (!_wallpaper.SeekSeconds(goal)) return false;

                SaveManualOffset(scene.ResourcePath, nextOffset, goal);
                return true;
            }

            // 没在播歌时只挪画面，不记偏差。
            var position = _wallpaper.ReadPositionSeconds();
            if (position is null) return false;

            var fallbackGoal = Math.Clamp(position.Value + deltaSeconds, 0, Math.Max(0, duration.Value - 0.5));
            return _wallpaper.SeekSeconds(fallbackGoal);
        });

    /// <summary>壁纸跳到某个时间点，滑块松手时用。</summary>
    public async Task<bool> SeekWallpaperToAsync(double positionSeconds)
    {
        var duration = _wallpaper.ReadDurationSeconds();
        if (duration is not > 0.5) return false;

        return await MoveWallpaperAsync(positionSeconds, duration.Value);
    }

    // seek 在碎片 MP4 上要跟解码器纠缠几百毫秒，放后台跑，不许堵界面线程。
    private Task<bool> MoveWallpaperAsync(double positionSeconds, double duration) =>
        Task.Run(() => MoveWallpaper(positionSeconds, duration));

    /// <summary>
    /// 挪完就把偏差记下来：目标位置减实时估算的音乐位置。没歌在放就算不出偏差，只挪不记。
    /// </summary>
    private bool MoveWallpaper(double positionSeconds, double duration)
    {
        var goal = Math.Clamp(positionSeconds, 0, Math.Max(0, duration - 0.5));
        if (!_wallpaper.SeekSeconds(goal)) return false;

        var scene = _state.CurrentScene;
        var playback = State.Playback;
        if (scene is null || !playback.HasSession || playback.DurationSeconds <= 0) return true;

        var musicPosition = PlaybackClock.EstimatePosition(playback, DateTimeOffset.Now);
        SaveManualOffset(scene.ResourcePath, goal - musicPosition, goal);
        return true;
    }

    private void SaveManualOffset(string resourcePath, double offsetSeconds, double goalSeconds)
    {
        _wallpaperOffset = offsetSeconds;
        _manualOffsetActive = true;

        _store.SaveWallpaperOffset(new WallpaperOffset(
            WallpaperOffsetKeys.For(resourcePath),
            WallpaperOffsetKeys.BvIdOf(resourcePath),
            resourcePath,
            _wallpaperOffset,
            DateTimeOffset.Now));

        RadioLog.Info($"壁纸：手动挪到 {goalSeconds:0.0}s，偏差 {_wallpaperOffset:+0.0;-0.0}s 已记住，这条视频以后按它校准");
    }

    /// <summary>清除当前视频的手动偏差记忆，恢复按自动策略（含 10s 内尾部对齐）同步。</summary>
    public async Task<bool> ResetWallpaperOffsetAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var scene = _state.CurrentScene;
            if (scene is null) return false;

            _manualOffsetActive = false;
            _wallpaperOffset = 0;
            _store.DeleteWallpaperOffset(WallpaperOffsetKeys.For(scene.ResourcePath));

            var duration = _wallpaper.ReadDurationSeconds();
            var playback = State.Playback;
            if (duration is > 0.5 && playback.HasSession)
            {
                var musicPosition = PlaybackClock.EstimatePosition(playback, DateTimeOffset.Now);
                var autoOffset = ComputeAutoOffset(WallpaperSongDuration(playback), duration.Value);
                var goal = AlignToCircle(musicPosition + autoOffset, duration.Value);
                _wallpaper.SeekSeconds(goal);
            }

            RadioLog.Info("壁纸：已清除手动偏差，恢复自动同步");
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void PumpProgress()
    {
        if (!_settings.Current.UsePlaybackSupplement) return;

        var snapshot = State;
        var playback = snapshot.Playback;
        if (!playback.HasSession) return;

        var supplement = _supplements.FirstOrDefault(item => item.Matches(playback.SourceId));
        if (supplement is null) return;

        var progress = supplement.TryRead(playback);
        if (progress is null || progress.DurationSeconds <= 0) return;

        MarkSupplementFresh();

        // 读内存要几十毫秒，期间可能已经切歌：重新确认一次再写，别把上一首的进度盖到新歌上。
        var current = State;
        if (!string.Equals(current.Playback.Title, playback.Title, StringComparison.Ordinal)) return;

        var updatedPlayback = current.Playback with
        {
            PositionSeconds = Math.Clamp(progress.PositionSeconds, 0, progress.DurationSeconds),
            DurationSeconds = progress.DurationSeconds,
            TimelineUpdatedAt = DateTimeOffset.Now,
            CanonicalTitle = progress.CanonicalTitle,
            CanonicalArtist = progress.CanonicalArtist,
            CanonicalAlbum = progress.CanonicalAlbum,
            NetEaseSongId = progress.NetEaseSongId ?? current.Playback.NetEaseSongId,
            CoverUrl = progress.CoverUrl ?? current.Playback.CoverUrl,
            CoverPending = progress.CoverPending
        };

        Volatile.Write(ref _state, current with { Playback = updatedPlayback });
    }

    /// <summary>
    /// 已经有高清封面缓存时，切歌首拍就把它挂到快照上，
    /// 通知、任务栏这些同步消费的地方不会先拿到缩略图。
    /// </summary>
    private PlaybackSnapshot ApplyCachedCover(PlaybackSnapshot playback)
    {
        if (!_settings.Current.EnhanceCoverArtwork || !playback.HasSession || string.IsNullOrWhiteSpace(playback.Title))
            return playback;

        var url = _coverEnhancer.ResolveUrl(playback);
        if (string.IsNullOrWhiteSpace(url)) return playback;

        var cached = _coverEnhancer.Cached(url);
        if (cached is null || ReferenceEquals(playback.Artwork, cached)) return playback;

        return playback with
        {
            Artwork = cached,
            CoverUrl = url,
            CoverEnhanced = true,
            SourceArtwork = playback.SourceArtwork ?? playback.Artwork,
            CoverAlbumId = _coverEnhancer.AlbumIdOf(playback with { CoverUrl = url })
        };
    }

    /// <summary>
    /// 高清封面统一入口。播放器自带地址（网易云）或按歌名查到地址（QQ 音乐 / 酷狗）后，
    /// 命中缓存直接换图，否则下载一次；下载失败就保持 SMTC 缩略图。
    /// </summary>
    private void ApplyCover()
    {
        var current = State;
        var playback = current.Playback;

        // 关掉增强就把播放器原来的封面还回去，不能只停下载、把高清图留在屏幕上。
        if (!_settings.Current.EnhanceCoverArtwork)
        {
            if (!playback.CoverEnhanced) return;

            var restored = playback.SourceArtwork is { } source
                ? playback with { Artwork = source, CoverUrl = null, CoverEnhanced = false, SourceArtwork = null, CoverAlbumId = null }
                : playback with { CoverUrl = null, CoverEnhanced = false, SourceArtwork = null, CoverAlbumId = null };

            var downgraded = current with { Playback = restored };
            Volatile.Write(ref _state, downgraded);
            SyncWallpaperMedia(downgraded);
            StateChanged?.Invoke(this, downgraded);
            return;
        }

        if (!playback.HasSession || string.IsNullOrWhiteSpace(playback.Title)) return;

        var url = _coverEnhancer.ResolveUrl(playback);
        if (string.IsNullOrWhiteSpace(url)) return;

        var cached = _coverEnhancer.Cached(url);
        if (cached is not null)
        {
            if (ReferenceEquals(playback.Artwork, cached)) return;

            var source = playback.SourceArtwork ?? playback.Artwork;
            var upgraded = current with
            {
                Playback = playback with
                {
                    Artwork = cached,
                    CoverUrl = url,
                    CoverEnhanced = true,
                    SourceArtwork = source,
                    CoverAlbumId = _coverEnhancer.AlbumIdOf(playback with { CoverUrl = url })
                }
            };
            Volatile.Write(ref _state, upgraded);
            SyncWallpaperMedia(upgraded);
            StateChanged?.Invoke(this, upgraded);
            return;
        }

        // 地址已经挂上去了，但图不一定下载过：内存补充会先把 CoverUrl 填好，这里不能因为 URL 相同就跳过。
        if (!string.Equals(_coverAttemptTitle, playback.Title, StringComparison.Ordinal))
        {
            _coverAttempts.Clear();
            _coverAttemptTitle = playback.Title;
        }

        if (_coverAttempts.Contains(url)) return;
        _coverAttempts.Add(url);

        Volatile.Write(ref _state, current with
        {
            Playback = playback with
            {
                CoverUrl = url,
                SourceArtwork = playback.SourceArtwork ?? playback.Artwork
            }
        });
        _ = DownloadCoverAsync(playback.Title, url);
    }

    private async Task DownloadCoverAsync(string expectedTitle, string url)
    {
        var bytes = await _coverEnhancer.DownloadAsync(url);
        if (bytes is null) return;

        var current = State;
        if (!_settings.Current.EnhanceCoverArtwork) return;
        if (!current.Playback.HasSession ||
            !string.Equals(current.Playback.Title, expectedTitle, StringComparison.Ordinal)) return;

        var source = current.Playback.SourceArtwork ?? current.Playback.Artwork;
        var nextState = current with
        {
            Playback = current.Playback with
            {
                Artwork = bytes,
                CoverUrl = url,
                CoverEnhanced = true,
                SourceArtwork = source,
                CoverAlbumId = _coverEnhancer.AlbumIdOf(current.Playback with { CoverUrl = url })
            }
        };
        Volatile.Write(ref _state, nextState);
        SyncWallpaperMedia(nextState);
        StateChanged?.Invoke(this, nextState);
    }

    /// <summary>手动触发一次识别。</summary>
    public Task RefreshAsync() => RequestRefresh();

    /// <summary>卸 libmpv 之前先松开 DLL，不然文件一直被进程占着删不掉。</summary>
    public void ReleaseWallpaperBackend()
    {
        (_wallpaper as IDisposable)?.Dispose();
        _wallpaper = CreateWallpaper(_settings.Current);
    }

    /// <summary>装了或卸了 libmpv 之后重建后端。装完直接能用，不用重启。</summary>
    public void RefreshWallpaperBackend()
    {
        (_wallpaper as IDisposable)?.Dispose();
        _wallpaper = CreateWallpaper(_settings.Current);

        RequestRefresh();
    }

    /// <summary>
    /// 换壁纸并更新状态。返回 null 表示成功，否则是给用户看的错误消息。
    /// 手动切换不计冷却，但会重置冷却起点，避免紧接着又自动切走。
    /// </summary>
    private double _previewLastPos = -1;

    /// <summary>手动桌面预览的视频播完一遍后自动退出预览恢复桌面（静态图片不自动退出）。</summary>
    private void CheckPreviewFinished()
    {
        if (!_manualOverride) return;
        var scene = _state.CurrentScene;
        if (scene is null || scene.ResourceType != SceneResourceType.Video) return;
        if (IsDesktopScene(scene)) return;

        var pos = _wallpaper.ReadPositionSeconds();
        var dur = _wallpaper.ReadDurationSeconds();
        if (pos is not double p || dur is not double d || d <= 1.0) return;

        var reachedEnd = p >= d - 0.35 || (_previewLastPos > d - 2.0 && p < 1.0);
        if (reachedEnd)
        {
            _manualOverride = false;
            _previewLastPos = -1;
            _ = ExitScenePreviewAsync();
            return;
        }

        _previewLastPos = p;
    }

    public async Task<string?> ApplySceneAsync(int sceneId)
    {
        var scene = _store.GetScene(sceneId);
        if (scene is null) return "场景不存在";

        _manualWallpaperPaused = false;
        var (success, error) = await SwitchWallpaperAsync($"{scene.WorkName} / {scene.Name}", scene.ResourcePath, scene.ResourceType);

        if (!success)
        {
            Publish(_state with { WallpaperError = error, UpdatedAt = DateTimeOffset.Now });
            return error;
        }

        Publish(_state with
        {
            CurrentScene = scene,
            WallpaperError = null,
            DecisionReason = $"已手动切换到「{scene.Name}」",
            UpdatedAt = DateTimeOffset.Now
        });

        // 手动贴上去的场景别让下一拍调度顺手关掉，等播完或切歌再交还给自动调度。
        _previewLastPos = -1;
        _manualOverride = true;

        return null;
    }

    private const int DesktopSceneId = -1;

    /// <summary>有默认场景，且文件还在。文件被删了就当没设置，不去桌面上留一块黑屏。</summary>
    public bool HasDefaultScene
    {
        get
        {
            var path = Settings.DefaultScenePath;
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        }
    }

    private Scene BuildDefaultScene()
    {
        var settings = Settings;
        var title = WallpaperSource.ResolveDisplayTitle(settings.DefaultScenePath, settings.DefaultSceneTitle);
        if (string.IsNullOrWhiteSpace(title)) title = "默认场景";

        var type = Enum.TryParse<SceneResourceType>(settings.DefaultSceneType, true, out var parsed)
            ? parsed
            : SceneResourceType.Video;

        return new Scene(DesktopSceneId, 0, "桌面", title, settings.DefaultScenePath, type, true, true);
    }

    public static bool IsDesktopScene(Scene? scene) => scene?.Id == DesktopSceneId;

    /// <summary>
    /// 把视频 / 图片 / 网页设成默认场景。网页走 WebView2，视频和图片走内置 libmpv。
    /// 返回 null 表示成功，否则是给界面看的错误。
    /// </summary>
    public async Task<string?> SetDefaultSceneAsync(string resourcePath, SceneResourceType type, string title)
    {
        if (string.IsNullOrWhiteSpace(resourcePath)) return "没有选择壁纸";
        if (!File.Exists(resourcePath)) return "壁纸文件不存在";

        // 手动设默认场景和后台调度走同一把锁，避免刚贴上去就被下一拍切回歌曲场景。
        await _gate.WaitAsync();
        try
        {
            _manualWallpaperPaused = false;
            var settings = Settings;
            settings.DefaultScenePath = resourcePath;
            settings.DefaultSceneType = type.ToString();
            settings.DefaultSceneTitle = WallpaperSource.ResolveDisplayTitle(resourcePath, title);

            _settings.Save(settings);
            SettingsChanged?.Invoke(this, settings);

            var scene = BuildDefaultScene();
            var (success, error) = await SwitchWallpaperAsync($"桌面 / {scene.Name}", resourcePath, type, loadOffset: false);
            if (!success)
            {
                Publish(_state with { WallpaperError = error, UpdatedAt = DateTimeOffset.Now });
                return error;
            }

            // 默认场景不是临时预览，别让视频播完一遍就自动退出。
            _previewLastPos = -1;
            _manualOverride = true;

            Publish(_state with
            {
                CurrentScene = scene,
                WallpaperError = null,
                DecisionReason = $"已把「{scene.Name}」设为桌面默认场景",
                UpdatedAt = DateTimeOffset.Now
            });

            RadioLog.Info($"默认场景：{scene.Name}（{type}）");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>启动时把上次的默认场景贴回桌面；没有就保持系统壁纸。</summary>
    public async Task RestoreDefaultSceneAsync(bool force = false)
    {
        if (_disposed || !HasDefaultScene) return;
        if (!force && _state.CurrentScene is not null) return;
        if (force && _state.CurrentScene is not null && !IsDesktopScene(_state.CurrentScene)) return;

        await _gate.WaitAsync();
        try
        {
            if (_disposed || !HasDefaultScene) return;

            var scene = BuildDefaultScene();
            var (success, error) = await SwitchWallpaperAsync($"桌面 / {scene.Name}", scene.ResourcePath, scene.ResourceType, loadOffset: false);

            Publish(_state with
            {
                CurrentScene = success ? scene : null,
                WallpaperError = success ? null : error,
                DecisionReason = success ? "已恢复默认场景" : "恢复默认场景失败",
                UpdatedAt = DateTimeOffset.Now
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>清掉默认场景。当前桌面正贴着它就把桌面收回系统壁纸，歌曲场景不受影响。</summary>
    public async Task<string?> ClearDefaultSceneAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var settings = Settings;
            settings.DefaultScenePath = string.Empty;
            settings.DefaultSceneTitle = string.Empty;
            settings.DefaultSceneType = nameof(SceneResourceType.Video);

            _settings.Save(settings);
            SettingsChanged?.Invoke(this, settings);

            if (IsDesktopScene(_state.CurrentScene))
            {
                _manualOverride = false;
                _previewLastPos = -1;
                _syncedPlaying = null;
                await CloseWallpaperAsync();

                Publish(_state with
                {
                    CurrentScene = null,
                    WallpaperError = null,
                    DecisionReason = "已清除桌面默认场景",
                    UpdatedAt = DateTimeOffset.Now
                });
            }

            RadioLog.Info("已清除桌面默认场景");
            return null;
        }
        catch (Exception exception)
        {
            RadioLog.Warn("清除桌面默认场景失败", exception);
            return exception.Message;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>调度判定没场景时优先回默认场景，没设置才真的关桌面。</summary>
    private async Task<(Scene? Scene, string? Error)> ResolveClosedSceneAsync(Scene? currentScene)
    {
        if (!HasDefaultScene)
        {
            if (currentScene is not null) await CloseWallpaperAsync();
            return (null, null);
        }

        var scene = BuildDefaultScene();
        var (success, error) = await SwitchWallpaperAsync($"桌面 / {scene.Name}", scene.ResourcePath, scene.ResourceType, loadOffset: false);
        if (success) return (scene, null);

        // 默认场景都起不来时别把旧画面留在桌面上，直接收掉。
        if (currentScene is not null) await CloseWallpaperAsync();
        return (null, error);
    }

    /// <summary>退出场景库手动桌面预览，关闭当前壁纸并交还给自动调度。</summary>
    public async Task ExitScenePreviewAsync()
    {
        _manualOverride = false;
        _previewLastPos = -1;
        _syncedPlaying = null;
        _unloadedByAutoPause = false;
        CancelPendingAutoUnload();
        await _wallpaper.CloseAsync();

        Publish(_state with
        {
            CurrentScene = null,
            WallpaperError = null,
            DecisionReason = "已退出桌面预览",
            UpdatedAt = DateTimeOffset.Now
        });
    }

    /// <summary>托盘菜单退出壁纸：若当前是默认桌面壁纸则一并清除默认场景，否则直接关闭当前壁纸并恢复系统桌面。</summary>
    public async Task ExitWallpaperAsync()
    {
        _manualWallpaperPaused = false;
        if (IsDesktopScene(_state.CurrentScene))
        {
            await ClearDefaultSceneAsync();
            return;
        }

        await _gate.WaitAsync();
        try
        {
            _manualOverride = false;
            _previewLastPos = -1;
            _syncedPlaying = null;
            await CloseWallpaperAsync();

            Publish(_state with
            {
                CurrentScene = null,
                WallpaperError = null,
                DecisionReason = "已退出壁纸",
                UpdatedAt = DateTimeOffset.Now
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>显示配置变化后重建壁纸后端并恢复当前场景；和切场景共用一把锁，避免同时动 mpv/WebView2。</summary>
    public async Task<bool> HandleDisplayChangedAsync()
    {
        if (_disposed || _wallpaper is not WallpaperEngine engine) return false;

        await _gate.WaitAsync();
        try
        {
            var recovered = await engine.RefreshDisplaysAsync();
            if (!recovered) return false;

            _syncedPlaying = null;
            RadioLog.Info("壁纸：显示配置变化处理完成");
            return true;
        }
        catch (Exception exception)
        {
            RadioLog.Warn("处理显示配置变化失败", exception);
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public string DescribeWallpaperDisplayStatus() =>
        _wallpaper is WallpaperEngine engine ? engine.DescribeDisplayStatus() : "当前不是内置壁纸引擎";

    /// <summary>
    /// 真正去动壁纸：调后端、记耗时、更新冷却起点。
    /// 手动「应用到桌面」和自动调度两条路都走这里，区别只在于拿到结果之后各自怎么更新状态。
    /// </summary>
    private async Task<(bool Success, string? Error)> SwitchWallpaperAsync(string sceneTitle, string resourcePath,
        SceneResourceType resourceType, bool loadOffset = true)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            if (_wallpaper is WallpaperEngine engine)
            {
                var project = resourceType == SceneResourceType.Web ? WeWebProject.TryLoad(resourcePath) : null;
                engine.UpdateWebProperties(project is null
                    ? null
                    : project.BuildEffectiveProperties(GetOverridesForProject(project)));
            }

            await _wallpaper.SetSceneAsync(resourcePath, resourceType);
            _lastSwitchAt = DateTimeOffset.Now;

            _unloadedByAutoPause = false;
            CancelPendingAutoUnload();
            if (_pausedByFullscreen && Settings.WallpaperPauseAction == WallpaperPauseAction.StopAndFreeMemory)
                ScheduleAutoUnload();

            // 新场景是新开的 mpv，上一次同步过的播放状态不作数，逼它下一拍重新发一次。
            _syncedPlaying = null;

            if (loadOffset && resourceType != SceneResourceType.Web)
            {
                LoadWallpaperOffset(resourcePath);
            }
            else
            {
                _wallpaperOffset = 0;
                _manualOffsetActive = false;
            }

            RadioLog.Info($"壁纸：已切到「{sceneTitle}」，耗时 {stopwatch.ElapsedMilliseconds} ms");

            // 资源用上了：记下摆上桌面的时刻，下载目录清理靠它判"三天没播放"。
            _store.TouchResourcePlayed(resourcePath);

            var currentSettings = _settings.Current;
            if (currentSettings.WallpaperOverrideDesktop || currentSettings.WallpaperOverrideLockScreen)
            {
                _ = SyncSystemWallpapersAsync(
                    resourcePath,
                    resourceType,
                    currentSettings.WallpaperOverrideDesktop,
                    currentSettings.WallpaperOverrideLockScreen);
            }
            return (true, null);
        }
        catch (WallpaperException exception)
        {
            RadioLog.Warn($"壁纸：切到「{sceneTitle}」失败，耗时 {stopwatch.ElapsedMilliseconds} ms", exception);
            return (false, exception.Message);
        }
    }

    /// <summary>这条视频以前手动调过就把偏差捡回来；没有就按自动同步走。</summary>
    private void LoadWallpaperOffset(string resourcePath)
    {
        var memory = _store.GetWallpaperOffset(WallpaperOffsetKeys.For(resourcePath));

        // 数据库只是身份索引，文件在不在由文件系统说了算。
        // 同一段 B 站视频换了位置时把路径修正过来；确实找不到文件就清掉这条记忆。
        if (memory is { VideoPath.Length: > 0 } && !File.Exists(memory.VideoPath))
        {
            if (File.Exists(resourcePath) &&
                string.Equals(memory.VideoKey, WallpaperOffsetKeys.For(resourcePath), StringComparison.OrdinalIgnoreCase))
            {
                memory = memory with { VideoPath = resourcePath };
                _store.SaveWallpaperOffset(memory);
            }
            else
            {
                _store.DeleteWallpaperOffset(memory.VideoKey);
                memory = null;
                RadioLog.Info("壁纸：偏差记忆对应的视频文件已不在，已清除");
            }
        }

        _wallpaperOffset = memory?.OffsetSeconds ?? 0;
        _manualOffsetActive = memory is not null;

        if (memory is not null)
            RadioLog.Info($"壁纸：这条视频有记忆偏差 {_wallpaperOffset:+0.0;-0.0}s，按它校准，不走自动策略");
    }

    /// <summary>关掉当前壁纸场景，桌面恢复成系统壁纸。切歌后新歌没匹配到场景时收尾。</summary>
    private async Task CloseWallpaperAsync()
    {
        _unloadedByAutoPause = false;
        CancelPendingAutoUnload();
        try
        {
            await _wallpaper.CloseAsync();
            RadioLog.Info("壁纸：已关闭场景");
        }
        catch (WallpaperException exception)
        {
            RadioLog.Warn("关闭壁纸场景失败", exception);
        }
    }

    /// <summary>
    /// 给当前这首歌直接配一张壁纸：自动找作品、建场景、把这首挂上去，然后立刻切过去。
    ///
    /// 界面只让用户选一个文件，"作品—场景—歌曲"这三层在这里补齐。返回落在哪个作品下，界面拿去显示。
    /// </summary>
    public async Task<string> AssignWallpaperToCurrentTrackAsync(string resourcePath, SceneResourceType type)
    {
        if (_currentTrack is null) throw new WallpaperException("当前没有正在播放的歌曲");

        var work = _match.Work ?? EnsureWorkForTrack(_currentTrack);

        // 作品下的第一个场景当默认，同作品其他歌也能用；后面再配的就是这首歌专属。
        var isDefault = _store.GetDefaultScene(work.Id) is null;
        var sceneId = _store.CreateScene(work.Id, _currentTrack.Title, resourcePath, type, isDefault);
        _store.SetSceneTracks(sceneId, [_currentTrack.Id]);

        // 之前没认出来过，就把这次选择当成手动关联，下次直接命中不用再猜。
        if (!_match.Matched)
        {
            _store.LinkTrackToWork(_currentTrack.Id, work.Id, 1.0, manual: true);
            _match = new MatchResult(work, 1.0, MatchKind.Manual);
        }

        var error = await ApplySceneAsync(sceneId);
        if (error is not null) throw new WallpaperException(error);

        // 让界面把识别结果和当前场景重新拿一遍。
        await RequestRefresh(force: true);

        RadioLog.Info($"一键配壁纸：{_currentTrack.Title} → {work.Name} / {_currentTrack.Title}");
        return work.Name;
    }

    /// <summary>
    /// 认不出作品时，拿专辑名兜一个；专辑也空就用歌名。
    /// 同专辑的几首歌会自己落进同一个"作品"，场景能复用，不用用户手动建。
    /// </summary>
    private Work EnsureWorkForTrack(LibraryTrack track)
    {
        var album = (track.Album ?? string.Empty).Trim();
        var name = album.Length > 0 ? album : track.Title;

        var key = SongTitleNormalizer.Key(name);
        var existing = _store.GetWorks().FirstOrDefault(work => SongTitleNormalizer.Key(work.Name) == key);
        if (existing is not null) return existing;

        var workId = _store.CreateWork(name, string.Empty, []);
        return _store.GetWork(workId) ?? throw new WallpaperException($"建不成作品「{name}」");
    }

    /// <summary>把当前这首歌手动挂到某个作品上，置信度按 1 算。</summary>
    public void LinkCurrentTrackToWork(int workId)
    {
        if (_currentTrack is null) return;

        var work = _store.GetWork(workId);
        if (work is null) return;

        _store.LinkTrackToWork(_currentTrack.Id, workId, 1.0, manual: true);
        _match = new MatchResult(work, 1.0, MatchKind.Manual);
        RadioLog.Info($"手动关联：{_currentTrack.Title} → {work.Name}");

        // 关联变了，场景要重新判断，所以强制走一次完整刷新。
        RequestRefresh(force: true);
    }

    /// <summary>解除当前歌曲的作品关联。</summary>
    public void UnlinkCurrentTrack()
    {
        if (_currentTrack is null) return;

        _store.UnlinkTrack(_currentTrack.Id);
        _match = MatchResult.Unmatched;
        RadioLog.Info($"解除关联：{_currentTrack.Title}");
        RequestRefresh(force: true);
    }

    /// <summary>保存设置；换了显示器就重建后端。</summary>
    /// <summary>
    /// 预览播放器单独记一份音量、静音和倍速，下次打开选片窗口还照这个来。
    /// 只改这三个字段就落盘，不走 UpdateSettings，免得牵动壁纸后端的重载逻辑。
    /// </summary>
    public void SavePreviewAudio(double volume, bool muted, double speed)
    {
        var settings = Settings;

        if (Math.Abs(settings.PreviewVolume - volume) < 0.01
            && settings.PreviewMuted == muted
            && Math.Abs(settings.PreviewSpeed - speed) < 0.001)
        {
            return;
        }

        settings.PreviewVolume = Math.Clamp(volume, 0, 100);
        settings.PreviewMuted = muted;
        settings.PreviewSpeed = speed;

        _settings.Save(settings);
    }

    /// <summary>
    /// 插件自己改了设置（频谱上点锁定、右键关背景框这类），内存值已经写进去，
    /// 这里只负责落盘，不走 UpdateSettings 免得牵动壁纸后端。
    /// </summary>
    public void SavePluginSettings() => _settings.Save(Settings);

    public void UpdateSettings(RadioSettings settings)
    {
        var old = _settings.Current;
        var backendChanged = !settings.EffectiveWallpaperMonitors().SequenceEqual(old.EffectiveWallpaperMonitors());

        var qualityChanged =
            settings.EnableVsr != old.EnableVsr ||
            settings.EnableIntelVsr != old.EnableIntelVsr ||
            settings.EnableRtxHdr != old.EnableRtxHdr ||
            settings.EnableFsr != old.EnableFsr ||
            settings.EnableAnime4K != old.EnableAnime4K ||
            settings.EnableNis != old.EnableNis ||
            settings.EnableDeband != old.EnableDeband ||
            settings.EnableIccColorManagement != old.EnableIccColorManagement;
        var audioChanged =
            settings.WallpaperAudioEnabled != old.WallpaperAudioEnabled ||
            Math.Abs(settings.WallpaperVolume - old.WallpaperVolume) > 0.01;
        var scaleModeChanged = settings.WallpaperScaleMode != old.WallpaperScaleMode;
        var videoLoadModeChanged = settings.WallpaperVideoLoadMode != old.WallpaperVideoLoadMode;
        var smtcFilterChanged = settings.IgnoreBrowserSmtc != old.IgnoreBrowserSmtc ||
                                !AreSmtcSourcesEqual(settings.SmtcSources, old.SmtcSources);
        var lightingChanged =
            settings.LightingTakeoverEnabled != old.LightingTakeoverEnabled ||
            settings.WallpaperLightingEnabled != old.WallpaperLightingEnabled ||
            settings.BuiltinLightingMode != old.BuiltinLightingMode ||
            settings.ShowEnabled != old.ShowEnabled ||
            settings.WallpaperLightingIcue != old.WallpaperLightingIcue ||
            settings.WallpaperLightingChroma != old.WallpaperLightingChroma ||
            settings.WallpaperLightingAsus != old.WallpaperLightingAsus ||
            settings.WallpaperLightingMaxsun != old.WallpaperLightingMaxsun ||
            settings.WallpaperLightingColorful != old.WallpaperLightingColorful ||
            settings.WallpaperLightingJginyue != old.WallpaperLightingJginyue ||
            settings.WallpaperLightingKeyboard != old.WallpaperLightingKeyboard ||
            settings.WallpaperLightingClevo != old.WallpaperLightingClevo ||
            settings.WallpaperLightingWindows != old.WallpaperLightingWindows ||
            settings.WallpaperLightingAutoOff != old.WallpaperLightingAutoOff;

        _settings.Save(settings);

        if (lightingChanged)
        {
            ConfigureLighting(_lighting, settings);
            _lighting.SetShowActive(settings.ShowEnabled);
            if (_wallpaper is WallpaperEngine lightingEngine)
                lightingEngine.SetWebLightingEnabled(HasAnyLighting(settings));
        }

        if (smtcFilterChanged)
        {
            _monitor.IgnoreBrowserSessions = settings.IgnoreBrowserSmtc;
            if (_monitor.LockedSourceKey is { } lockedKey && !settings.IsSmtcSourceEnabled(lockedKey))
                _monitor.UnlockSource();
            _monitor.Refresh();
        }

        if (backendChanged)
        {
            (_wallpaper as IDisposable)?.Dispose();
            _wallpaper = CreateWallpaper(settings);

            // 新后端上什么都没贴，桌面现在是空的。场景记成空的，
            // 调度那边「已经在用这个场景」的短路才不会成立，下一拍会重新贴上去。
            _state = _state with { CurrentScene = null };
        }
        else if (_wallpaper is WallpaperEngine engine)
        {
            if (audioChanged)
            {
                engine.UpdateAudio(settings.WallpaperAudioEnabled, settings.WallpaperVolume);
                RadioLog.Info($"壁纸声音：{(settings.WallpaperAudioEnabled ? $"开，音量 {settings.WallpaperVolume:0}" : "关")}");
            }

            if (scaleModeChanged)
            {
                engine.UpdateScaleMode(settings.WallpaperScaleMode);
                RadioLog.Info($"壁纸填充方式：{settings.WallpaperScaleMode}");
            }

            if (qualityChanged)
            {
                WebViewEnvironment.ConfigureColorManagement(settings.EnableIccColorManagement);
                engine.UpdateQuality(MpvQualityOptions.FromSettings(settings));
            }
            DesktopWallpaperWindow.DisableTransitions = settings.WallpaperDisableWindowsTransition;
            engine.UpdateTransition(settings.WallpaperTransition);

            if (videoLoadModeChanged)
            {
                engine.UpdateVideoLoadMode(settings.WallpaperVideoLoadMode);
                RadioLog.Info($"视频壁纸加载方式：{settings.WallpaperVideoLoadMode}");
            }

            if ((qualityChanged || videoLoadModeChanged) && _state.CurrentScene is not { ResourceType: SceneResourceType.Web })
            {
                if (_state.CurrentScene is { } activeScene)
                {
                    RadioLog.Info("壁纸渲染设置已更新，正在重新应用当前壁纸");
                    if (IsDesktopScene(activeScene)) _ = RestoreDefaultSceneAsync(force: true);
                    else _ = ApplySceneAsync(activeScene.Id);
                }
                else
                {
                    RadioLog.Info("壁纸渲染设置已更新，下次切场景生效");
                }
            }
        }

        if (settings.WallpaperPauseMode == WallpaperPauseMode.Off && !settings.PauseOnBattery && _pausedByFullscreen)
        {
            _pausedByFullscreen = false;
            CancelPendingAutoUnload();
            if (_unloadedByAutoPause)
                _ = RestoreFromAutoUnloadAsync();
            else if (_state.CurrentScene is not null)
                SyncWallpaperPlayback(EffectiveWallpaperShouldPlay());
        }
        else if (_pausedByFullscreen)
        {
            if (settings.WallpaperPauseAction == WallpaperPauseAction.Pause)
            {
                CancelPendingAutoUnload();
                if (_unloadedByAutoPause)
                    _ = RestoreFromAutoUnloadAsync();
            }
            else if (!_unloadedByAutoPause && _state.CurrentScene is not null)
            {
                ScheduleAutoUnload();
            }
        }

        Publish(_state with { UpdatedAt = DateTimeOffset.Now });
        SettingsChanged?.Invoke(this, settings);
        RequestRefresh(force: true);
    }

    private static bool AreSmtcSourcesEqual(
        Dictionary<string, SmtcSourceConfig> left,
        Dictionary<string, SmtcSourceConfig> right)
    {
        if (left.Count != right.Count) return false;
        foreach (var (key, leftValue) in left)
        {
            if (!right.TryGetValue(key, out var rightValue)) return false;
            if (leftValue.Enabled != rightValue.Enabled ||
                leftValue.ProgressLeadMs != rightValue.ProgressLeadMs ||
                leftValue.AllowOnlineLyrics != rightValue.AllowOnlineLyrics ||
                !string.Equals(leftValue.DisplayName, rightValue.DisplayName, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>从播放器快照生成曲目身份，标题和歌手都过一遍清洗。</summary>
    private static TrackIdentity BuildIdentity(PlaybackSnapshot playback) => new(
        playback.Title,
        playback.Artist,
        playback.Album,
        playback.SourceId,
        playback.SourceName,
        SongTitleNormalizer.Key(playback.Title),
        SongTitleNormalizer.ArtistKey(playback.Artist));

    /// <summary>播放器切歌瞬间先报的占位标题，不是歌名。</summary>
    private static bool IsPlaceholderTitle(string title)
    {
        var trimmed = title.Trim().TrimEnd('…', '.', ' ');
        if (trimmed.Length == 0) return true;

        return trimmed.Equals("正在连接", StringComparison.Ordinal) ||
               trimmed.Equals("正在载入", StringComparison.Ordinal) ||
               trimmed.Equals("连接中", StringComparison.Ordinal) ||
               trimmed.Equals("Connecting", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 请求刷新。连续来多个事件时合并成一轮，避免切歌瞬间排队切好几次壁纸。
    /// </summary>
    private Task RequestRefresh(bool force = false)
    {
        if (_disposed) return Task.CompletedTask;
        if (!_monitoring && !force) return Task.CompletedTask;

        Interlocked.Increment(ref _pendingRefresh);
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0) return Task.CompletedTask;

        return Task.Run(async () =>
        {
            try
            {
                while (Interlocked.Exchange(ref _pendingRefresh, 0) > 0 && !_disposed)
                {
                    await RefreshOnceAsync();
                }
            }
            finally
            {
                Interlocked.Exchange(ref _refreshing, 0);
            }
        });
    }

    private async Task RefreshOnceAsync()
    {
        await _gate.WaitAsync();
        try
        {
            RecordDiscoveredSmtcSources(_monitor.GetActiveSessions());

            PlaybackSnapshot playback;
            try
            {
                playback = await _monitor.ReadAsync().WaitAsync(MediaReadTimeout);
            }
            catch (TimeoutException)
            {
                RadioLog.Warn("读取媒体会话超时，这一轮跳过");
                return;
            }

            if (!playback.HasSession || string.IsNullOrWhiteSpace(playback.Title))
            {
                await PublishDisconnectedAsync();
                return;
            }

            // Apple Music 切歌瞬间会先报一个「正在连接…」的占位标题，停一大会儿才出真名。
            // 这不是一首歌，发出去曲库、歌词、切歌门控都得跟着抖一下，等真名到了再说。
            if (IsPlaceholderTitle(playback.Title))
            {
                if ((DateTimeOffset.Now - _lastPlaceholderAt).TotalSeconds > 10)
                {
                    _lastPlaceholderAt = DateTimeOffset.Now;
                    RadioLog.Info($"[媒体] 忽略占位标题：{playback.Title}");
                }

                return;
            }

            // 切歌首拍即尝试读取一次内存补充信息，确保网易云 songId（直拉歌词）与高清封面 URL 第一时间就绪。
            var initSupplemented = false;
            if (_settings.Current.UsePlaybackSupplement &&
                _supplements.FirstOrDefault(item => item.Matches(playback.SourceId)) is { } initSupplement &&
                initSupplement.TryRead(playback) is { } initProgress)
            {
                if (initProgress.DurationSeconds > 0)
                {
                    MarkSupplementFresh();
                    initSupplemented = true;
                }
                playback = playback with
                {
                    PositionSeconds = initProgress.DurationSeconds > 0
                        ? Math.Clamp(initProgress.PositionSeconds, 0, initProgress.DurationSeconds)
                        : playback.PositionSeconds,
                    DurationSeconds = initProgress.DurationSeconds > 0
                        ? initProgress.DurationSeconds
                        : playback.DurationSeconds,
                    CanonicalTitle = initProgress.CanonicalTitle ?? playback.CanonicalTitle,
                    CanonicalArtist = initProgress.CanonicalArtist ?? playback.CanonicalArtist,
                    CanonicalAlbum = initProgress.CanonicalAlbum ?? playback.CanonicalAlbum,
                    NetEaseSongId = initProgress.NetEaseSongId ?? playback.NetEaseSongId,
                    CoverUrl = initProgress.CoverUrl ?? playback.CoverUrl,
                    CoverPending = initProgress.CoverPending
                };
            }

            var identity = BuildIdentity(playback);
            var trackChanged = !identity.SameAs(_state.Track);

            // 门控和归零只认真换曲，不吃元数据补全：Apple 切歌后 artist 会分几拍陆续补全，
            // 每补一次 trackChanged 都会成立，跟着它归零等于把进度反复打回开头。
            var songChanged =
                !string.Equals(SongTitleNormalizer.Key(playback.Title), SongTitleNormalizer.Key(_state.Playback.Title), StringComparison.Ordinal) ||
                !string.Equals(playback.SourceId, _state.Playback.SourceId, StringComparison.Ordinal);

            // 走内存补充器的播放器（网易云、酷狗）仅在补充成功时跳过 SMTC 门控，失效时仍保留 SMTC 兜底。
            var supplemented = _settings.Current.UsePlaybackSupplement &&
                (initSupplemented || IsSupplementFresh()) &&
                _supplements.Any(item => item.Matches(playback.SourceId));

            // 同一首歌刷新 SMTC 时别把已经换上的高清封面顶回缩略图，不然角标和封面都会来回闪。
            if (_settings.Current.EnhanceCoverArtwork && !trackChanged && _state.Playback is
                { CoverEnhanced: true, Artwork: { Length: > 0 } artwork, CoverUrl: { Length: > 0 } coverUrl })
            {
                playback = playback with
                {
                    Artwork = artwork,
                    CoverUrl = coverUrl,
                    CoverEnhanced = true,
                    SourceArtwork = _state.Playback.SourceArtwork,
                    CoverAlbumId = _state.Playback.CoverAlbumId
                };
            }

            // 切歌首拍就能拿到缓存里的高清图，通知和任务栏别先用缩略图再补。
            playback = ApplyCachedCover(playback);

            // 音乐播/停，壁纸跟着播/停。只在自己有场景时同步。
            if (_state.CurrentScene is not null) SyncWallpaperPlayback(EffectiveWallpaperShouldPlay(playback.IsPlaying));

            if (trackChanged)
            {
                _manualOverride = false;
                CancelAppleOriginalMatch();
                RadioLog.Info($"播放：{Describe(identity)}");

                _currentTrack = _store.EnsureTrack(identity);
                _match = _matcher.Match(identity);

                RadioLog.Info(_match.Matched
                    ? $"识别：{_match.Work!.Name}（{DescribeKind(_match.Kind)}，置信度 {_match.Confidence:P0}）"
                    : "识别：曲库里没有这首，按普通音乐处理");

                // 手动关联的结果不覆盖；只有达到置信度阈值的自动匹配才落库，防止低置信度同名歌串台污染作品库。
                if (_match.Matched && _match.Kind != MatchKind.Manual && _match.Confidence >= _settings.Current.ConfidenceThreshold)
                {
                    _store.LinkTrackToWork(_currentTrack.Id, _match.Work!.Id, _match.Confidence, manual: false);
                }
            }

            var decision = _dispatcher.Decide(new SceneRequest(
                _currentTrack!.Id,
                _match,
                _state.CurrentScene,
                playback.IsPlaying,
                _settings.Current.AutoSwitchEnabled,
                _settings.Current.ConfidenceThreshold,
                TimeSpan.FromSeconds(Math.Max(0, _settings.Current.CooldownSeconds)),
                _lastSwitchAt));

            if (!string.Equals(decision.Reason, _lastDecisionReason, StringComparison.Ordinal))
            {
                _lastDecisionReason = decision.Reason;
                RadioLog.Info($"调度：{decision.Reason}");
            }

            var currentScene = _state.CurrentScene;
            string? wallpaperError = null;

            // 当前这首歌没有任何可用场景：优先回默认场景；没设置才关壁纸。
            // 不绑在 trackChanged 上 —— 切歌那一拍播放状态常常还在抖，
            // 调度给出的往往是"当前没有播放"，等它稳定下来 trackChanged 已经是 false，关闭就永远轮不到。
            if (decision.ShouldClose && !_manualOverride && !IsDesktopScene(currentScene))
            {
                (currentScene, wallpaperError) = await ResolveClosedSceneAsync(currentScene);
            }
            else if (decision.ShouldSwitch && decision.Target is not null && !_manualOverride)
            {
                var (success, error) = await SwitchWallpaperAsync(
                    $"{decision.Target.WorkName} / {decision.Target.Name}", decision.Target.ResourcePath, decision.Target.ResourceType);

                if (success) currentScene = decision.Target;
                else wallpaperError = $"{decision.Target.Name}：{error}";
            }

            // 播放历史只记真正生效的场景，切失败的那一个不算。桌面默认场景不是曲库里的场景，不记 id。
            if (trackChanged)
                _store.RecordPlay(_currentTrack.Id, _match.Work?.Id,
                    IsDesktopScene(currentScene) ? null : currentScene?.Id);

            // 走系统时间轴的播放器（QQ、Apple 没读到时钟时）位置只归 CalibrateProgress 管：
            // 换歌这一拍归零，之后每拍刷新都不带位置 —— SMTC 在换歌后头几拍还挂着上一首的进度，
            // 跟着刷新写回去会把归零盖掉，进度在旧位置上多卡好几秒。
            // 刚启动时是首次拿到会话，没有旧位置可保留，直接用 SMTC 报的。
            // 走内存补充器的源不进这里，人家首拍读到的就是真位置。
            if (!supplemented && _state.Playback.HasSession)
            {
                var now = DateTimeOffset.Now;
                var lastZero = new DateTimeOffset(Interlocked.Read(ref _zeroedAtTicks), TimeSpan.Zero);

                // 播放器切一首歌常把歌名分两步报上来（有的隔好几秒），第二步不能再算一次换歌：
                // 那会把画面里的位置再打回开头一次。窗口内再判出换歌，都算同一次。
                if (songChanged && (now - lastZero).TotalSeconds >= HandoverWindow)
                {
                    playback = playback with { PositionSeconds = 0, TimelineUpdatedAt = now };
                    Interlocked.Exchange(ref _zeroedAtTicks, now.UtcTicks);
                }
                else
                {
                    playback = playback with
                    {
                        PositionSeconds = _state.Playback.PositionSeconds,
                        TimelineUpdatedAt = _state.Playback.TimelineUpdatedAt
                    };
                }
            }
            else if (playback.TimelineUpdatedAt == DateTimeOffset.MinValue ||
                     (DateTimeOffset.Now - playback.TimelineUpdatedAt).TotalSeconds > 30)
            {
                // 时间戳太旧会让插值凭空往前推一大截，按现在算。
                playback = playback with { TimelineUpdatedAt = DateTimeOffset.Now };
            }

            Publish(new RadioState(
                playback,
                identity,
                _currentTrack.Id,
                _match,
                currentScene,
                decision.Target,
                decision.Reason,
                wallpaperError,
                DateTimeOffset.Now));

            // Apple Music 按当前译名未匹配到作品时，异步用曲库原名补匹配一次（与歌词共享同一份内存请求去重和缓存）。
            if (AppleMusicOriginalResolver.IsAppleMusic(playback.SourceId) &&
                !string.IsNullOrWhiteSpace(playback.Artist) &&
                (!_match.Matched || _match.Confidence < _settings.Current.ConfidenceThreshold))
            {
                var attemptKey = $"{playback.Title}\u0001{playback.Artist}\u0001{(playback.DurationSeconds > 0 ? 1 : 0)}";
                if (!string.Equals(attemptKey, _appleMatchAttemptKey, StringComparison.Ordinal))
                {
                    CancelAppleOriginalMatch();
                    _appleMatchAttemptKey = attemptKey;
                    _appleMatchCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    _ = TryMatchAppleOriginalAsync(playback, identity, _appleMatchCts.Token);
                }
            }
        }
        catch (Exception exception)
        {
            RadioLog.Error("刷新媒体状态时出错", exception);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>没有媒体会话：自动跟播的壁纸先回默认场景；没设默认才关闭。场景库手动预览保留到用户点退出。</summary>
    private async Task PublishDisconnectedAsync()
    {
        if (State.Playback.HasSession)
        {
            RadioLog.Info($"播放：{State.Playback.SourceName} 的会话结束了");
            _lastDecisionReason = string.Empty;
        }

        _currentTrack = null;
        _match = MatchResult.Unmatched;
        CancelAppleOriginalMatch();

        var currentScene = _state.CurrentScene;
        string? wallpaperError = null;

        if (currentScene is null && !_manualOverride && HasDefaultScene)
        {
            (currentScene, wallpaperError) = await ResolveClosedSceneAsync(null);
            _syncedPlaying = null;
        }
        else if (currentScene is not null && !_manualOverride &&
                 _settings.Current.AutoSwitchEnabled && !IsDesktopScene(currentScene))
        {
            (currentScene, wallpaperError) = await ResolveClosedSceneAsync(currentScene);
            _syncedPlaying = null;
        }

        var reason = _monitoring ? "当前没有正在播放的媒体" : "尚未开始监听";
        Publish(new RadioState(
            PlaybackSnapshot.None,
            null,
            null,
            MatchResult.Unmatched,
            currentScene,
            null,
            reason,
            wallpaperError,
            DateTimeOffset.Now));
    }

    private static string Describe(TrackIdentity track)
    {
        var parts = new[] { track.Title, track.Artist, track.SourceName }
            .Where(part => !string.IsNullOrWhiteSpace(part));
        return string.Join(" · ", parts);
    }

    private static string DescribeKind(MatchKind kind) => kind switch
    {
        MatchKind.Manual => "手动关联",
        MatchKind.Exact => "曲库命中",
        MatchKind.Alias => "别名命中",
        _ => "未识别"
    };

    private void CancelAppleOriginalMatch()
    {
        _appleMatchAttemptKey = string.Empty;
        _appleMatchCts?.Cancel();
        _appleMatchCts?.Dispose();
        _appleMatchCts = null;
    }

    private async Task TryMatchAppleOriginalAsync(PlaybackSnapshot playback, TrackIdentity smtcIdentity, CancellationToken token)
    {
        try
        {
            var original = await _appleMusic.ResolveAsync(
                playback.Title,
                playback.Artist,
                playback.Album,
                playback.DurationSeconds > 0 ? playback.DurationSeconds : null,
                token);
            if (original is null || token.IsCancellationRequested) return;

            await _gate.WaitAsync(token);
            try
            {
                if (_currentTrack is null || _state.Track is null || !smtcIdentity.SameAs(_state.Track)) return;
                if (_match.Matched && _match.Confidence >= _settings.Current.ConfidenceThreshold) return;

                var originalIdentity = new TrackIdentity(
                    original.Title,
                    original.Artist,
                    original.Album.Length > 0 ? original.Album : playback.Album,
                    playback.SourceId,
                    playback.SourceName,
                    SongTitleNormalizer.Key(original.Title),
                    SongTitleNormalizer.ArtistKey(original.Artist));

                var resolvedMatch = _matcher.Match(originalIdentity);
                if (!resolvedMatch.Matched || resolvedMatch.Confidence < _settings.Current.ConfidenceThreshold)
                {
                    RadioLog.Info($"[Apple 原名匹配] “{playback.Title}” → “{original.Title}” / {original.Artist}，曲库无对应作品");
                    return;
                }

                _match = resolvedMatch;
                RadioLog.Info($"[Apple 原名匹配] “{playback.Title}” → “{original.Title}” / {original.Artist} 命中「{resolvedMatch.Work!.Name}」（{DescribeKind(resolvedMatch.Kind)}，置信度 {resolvedMatch.Confidence:P0}）");

                _store.LinkTrackToWork(_currentTrack.Id, resolvedMatch.Work.Id, resolvedMatch.Confidence, manual: false);

                var currentPlayback = _state.Playback;
                var decision = _dispatcher.Decide(new SceneRequest(
                    _currentTrack.Id,
                    resolvedMatch,
                    _state.CurrentScene,
                    currentPlayback.IsPlaying,
                    _settings.Current.AutoSwitchEnabled,
                    _settings.Current.ConfidenceThreshold,
                    TimeSpan.FromSeconds(Math.Max(0, _settings.Current.CooldownSeconds)),
                    _lastSwitchAt));

                if (!string.Equals(decision.Reason, _lastDecisionReason, StringComparison.Ordinal))
                {
                    _lastDecisionReason = decision.Reason;
                    RadioLog.Info($"调度：{decision.Reason}");
                }

                var currentScene = _state.CurrentScene;
                string? wallpaperError = null;
                if (decision.ShouldClose && !_manualOverride && !IsDesktopScene(currentScene))
                {
                    (currentScene, wallpaperError) = await ResolveClosedSceneAsync(currentScene);
                }
                else if (decision.ShouldSwitch && decision.Target is not null && !_manualOverride)
                {
                    var (success, error) = await SwitchWallpaperAsync(
                        $"{decision.Target.WorkName} / {decision.Target.Name}", decision.Target.ResourcePath, decision.Target.ResourceType);
                    if (success) currentScene = decision.Target;
                    else wallpaperError = $"{decision.Target.Name}：{error}";
                }

                _store.RecordPlay(_currentTrack.Id, resolvedMatch.Work.Id,
                    IsDesktopScene(currentScene) ? null : currentScene?.Id);

                Publish(new RadioState(
                    currentPlayback,
                    _state.Track,
                    _currentTrack.Id,
                    resolvedMatch,
                    currentScene,
                    decision.Target,
                    decision.Reason,
                    wallpaperError,
                    DateTimeOffset.Now));
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            RadioLog.Warn($"[Apple 原名匹配] 补匹配时出错：{exception.Message}");
        }
    }

    private void SyncWallpaperMedia(RadioState state)
    {
        if (_wallpaper is WallpaperEngine engine) engine.UpdateMedia(BuildWallpaperMedia(state));
    }

    private void Publish(RadioState state)
    {
        Volatile.Write(ref _state, state);
        _lighting.SetShowActive(_settings.Current.ShowEnabled);
        UpdateWallpaperAccentForScene(state.CurrentScene);
        SyncWallpaperMedia(state);
        StateChanged?.Invoke(this, state);
    }

    public string GetLightingStatusSummary() => _lighting.GetStatusSummary();

    public string BuildLightingTroubleshootMarkdown() => _lighting.BuildTroubleshootingMarkdown();

    public void TriggerLightingTestFlash() => _lighting.TriggerTestFlash();

    public IReadOnlyList<int> GetWallpaperProcessIds() =>
        _wallpaper is WallpaperEngine engine ? engine.GetExternalProcessIds() : [];

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _lifetime.Cancel();
        CancelAppleOriginalMatch();
        _monitor.Dispose();
        _appleClock.Dispose();
        _qqDurations.Dispose();

        (_wallpaper as IDisposable)?.Dispose();
        _lighting.Dispose();

        foreach (var supplement in _supplements) (supplement as IDisposable)?.Dispose();

        _lifetime.Dispose();
        CancelPendingAutoUnload();
        var oldSyncCts = Interlocked.Exchange(ref _playbackSyncCts, null);
        oldSyncCts?.Cancel();
        oldSyncCts?.Dispose();
        _memoryReconcileGate.Dispose();
        _gate.Dispose();
    }
}
