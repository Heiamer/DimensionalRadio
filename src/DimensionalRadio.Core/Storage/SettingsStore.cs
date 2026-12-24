using System.Text.Json;
using System.Text.Json.Serialization;
using DimensionalRadio.Core.Media.Playback;
using DimensionalRadio.Core.Models;
using DimensionalRadio.Core.Plugins;
using DimensionalRadio.Core.Show;

namespace DimensionalRadio.Core.Storage;

/// <summary>切歌通知的屏幕停靠位置（6 个锚点）。</summary>
public enum TrackToastPosition
{
    TopCenter,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomCenter,
    BottomRight
}

/// <summary>
/// 鼠标悬停在切歌通知上时的交互行为。
/// 数值按存盘用，只能往后追加，禁止重排或改含义。
/// </summary>
public enum TrackToastHoverMode
{
    ShowControls,
    PauseOnly,
    ShowFullPanel,
    /// <summary>只展开封面+歌名+歌手那张信息卡，不带播控也不带进度条。</summary>
    ShowInfo
}

/// <summary>通知的显示方式：切歌时弹一下，还是常驻在屏幕上显示歌词。</summary>
public enum ToastDisplayMode
{
    OnTrackChange,
    PersistentLyrics
}

/// <summary>点一下通知时干什么。</summary>
public enum TrackToastClickAction
{
    OpenNowPlaying,
    DoNothing,
    OpenPlayer
}

/// <summary>
/// 完整面板里进度条的画法。数值按存盘用，只能追加不能重排。
/// </summary>
public enum TrackToastSeekStyle
{
    /// <summary>细条 + 滑块。</summary>
    Bar,

    /// <summary>一条连续的波浪线，播过的部分亮色。起伏由曲名+歌手定种子生成，同首歌每次一样。</summary>
    Wave
}

/// <summary>主窗口点击右上角关闭按钮时的行为。</summary>
public enum WindowCloseBehavior
{
    Ask,
    MinimizeToTray,
    Exit
}

/// <summary>单个 SMTC 音源应用的独立配置（按规范化应用标识索引）。</summary>
public sealed class SmtcSourceConfig
{
    /// <summary>界面展示用的应用名，首次识别到该应用时自动记录。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>是否启用该应用作为 SMTC 音源；null 表示沿用全局默认策略（受 IgnoreBrowserSmtc 约束）。</summary>
    public bool? Enabled { get; set; }

    /// <summary>独立进度补偿（毫秒）；null 表示沿用全局 ProgressLeadMs。</summary>
    public int? ProgressLeadMs { get; set; }

    /// <summary>是否允许该应用获取在线歌词；null 表示按宿主默认策略判定。</summary>
    public bool? AllowOnlineLyrics { get; set; }

    public SmtcSourceConfig Clone() => new()
    {
        DisplayName = DisplayName,
        Enabled = Enabled,
        ProgressLeadMs = ProgressLeadMs,
        AllowOnlineLyrics = AllowOnlineLyrics
    };
}

/// <summary>
/// 用户设置。只放真正会影响行为的项，不做"设了也没反应"的开关。
/// </summary>
public sealed class RadioSettings
{
    /// <summary>NVIDIA 驱动层视频超分（VSR），需要 RTX 卡且驱动已开启 RTX 视频增强。</summary>
    public bool EnableVsr { get; set; } = false;

    /// <summary>Intel 驱动层视频超分（VSR），需要 Intel 10 代及以上核显或 Arc 独显。</summary>
    public bool EnableIntelVsr { get; set; } = false;

    /// <summary>NVIDIA 驱动层 SDR→HDR，需要 RTX 卡 + HDR10 显示器 + 系统 HDR 已开。</summary>
    public bool EnableRtxHdr { get; set; } = false;

    /// <summary>AMD FidelityFX Super Resolution 1.0 shader（MIT），全显卡可用的空间超分。</summary>
    public bool EnableFsr { get; set; } = false;

    /// <summary>Anime4K 动漫超分预设（MIT），全显卡可用的动漫线条恢复与 2x 超分。</summary>
    public bool EnableAnime4K { get; set; } = false;

    /// <summary>NIS shader（MIT），非 RTX 卡也能用的放大锐化兜底；默认关闭。</summary>
    public bool EnableNis { get; set; } = false;

    /// <summary>mpv 内置画面去色带（deband），消除低码率二次元视频暗部与渐变色块断层。</summary>
    public bool EnableDeband { get; set; } = false;

    /// <summary>ICC 色彩管理：按显示器 ICC 配置文件校正主程序与壁纸引擎色彩，自动避让系统 HDR / ACM。</summary>
    public bool EnableIccColorManagement { get; set; } = true;

    /// <summary>壁纸渲染到哪块显示器，0 是主屏。旧配置的单屏字段，新配置看 <see cref="WallpaperMonitors"/>。</summary>
    public int WallpaperMonitor { get; set; } = 0;

    /// <summary>壁纸同时铺开的显示器编号列表；空列表时沿用 <see cref="WallpaperMonitor"/> 那一块。</summary>
    public List<int> WallpaperMonitors { get; set; } = [];

    /// <summary>识别到场景后是否自动切壁纸。关掉之后只能手动点切换。</summary>
    public bool AutoSwitchEnabled { get; set; } = true;

    /// <summary>匹配置信度低于这个值就不认，宁可显示普通音乐。</summary>
    public double ConfidenceThreshold { get; set; } = 0.7;

    /// <summary>两次自动切换之间的最小间隔，避免连续切歌时壁纸闪个不停。</summary>
    public int CooldownSeconds { get; set; } = 20;

    /// <summary>启动后是否立刻开始监听系统媒体。</summary>
    public bool MonitorOnStartup { get; set; } = true;

    /// <summary>
    /// 是否允许读网易云 / 酷狗的进程内存来补充进度。只影响这两个客户端，别的播放器拿 SMTC 的值。
    /// 关掉之后行为和不支持内存读取时一样。
    /// </summary>
    public bool UsePlaybackSupplement { get; set; } = true;

    /// <summary>封面画质增强：当网易云等播放器经由 SMTC 给出的缩略图偏糊时，自动从内存元数据 URL 拉取高清封面。</summary>
    public bool EnhanceCoverArtwork { get; set; } = true;

    /// <summary>预览播放器的音量，0-100。下次打开选片窗口沿用。</summary>
    public double PreviewVolume { get; set; } = 70;

    /// <summary>预览播放器上次是不是静音状态。</summary>
    public bool PreviewMuted { get; set; }

    /// <summary>预览播放器上次的倍速。</summary>
    public double PreviewSpeed { get; set; } = 1.0;

    /// <summary>壁纸本身带声音的，要不要放出来。默认关，桌面突然出声挺吓人。</summary>
    public bool WallpaperAudioEnabled { get; set; }

    /// <summary>壁纸音量，0-100，只有打开壁纸声音才生效。</summary>
    public double WallpaperVolume { get; set; } = 70;

    /// <summary>壁纸画面填充方式：填充 / 适应 / 拉伸 / 居中。</summary>
    public WallpaperScaleMode WallpaperScaleMode { get; set; } = WallpaperScaleMode.Fill;

    /// <summary>视频壁纸加载方式：内存缓存（按需增长，上限 128 MiB）或直接读磁盘。</summary>
    public WallpaperVideoLoadMode WallpaperVideoLoadMode { get; set; } = WallpaperVideoLoadMode.MemoryCache;

    /// <summary>移除壁纸窗口的 Windows 默认淡入淡出过渡动画。</summary>
    public bool WallpaperDisableWindowsTransition { get; set; } = false;

    /// <summary>切换壁纸时的转场动画样式。</summary>
    public WallpaperTransitionStyle WallpaperTransition { get; set; } = WallpaperTransitionStyle.Fade;

    /// <summary>切壁纸时同步替换 Windows 静态桌面背景图片。</summary>
    public bool WallpaperOverrideDesktop { get; set; } = false;

    /// <summary>切壁纸时同步替换 Windows 锁屏背景图片。</summary>
    public bool WallpaperOverrideLockScreen { get; set; } = false;

    /// <summary>下载的壁纸视频放哪儿。空着就用数据目录下的 videos。</summary>
    public string DownloadDirectory { get; set; } = string.Empty;

    /// <summary>没音乐时也留在桌面上的默认场景。空着就是系统壁纸。</summary>
    public string DefaultScenePath { get; set; } = string.Empty;

    /// <summary>默认场景资源类型，存字符串，后面枚举加值不会把旧设置读崩。</summary>
    public string DefaultSceneType { get; set; } = nameof(SceneResourceType.Video);

    /// <summary>默认场景在壁纸中心显示的名字。</summary>
    public string DefaultSceneTitle { get; set; } = string.Empty;

    /// <summary>启动时清掉下载目录里好几天没用过、也没绑成场景的 B 站视频。壁纸中心视频和网页壁纸不在这项里删。</summary>
    public bool CleanUnusedVideos { get; set; } = true;

    /// <summary>启动时清掉好几天没用过、也没绑成场景的 WE 网页壁纸副本。不包括壁纸中心下载的网页壁纸。默认关闭。</summary>
    public bool CleanUnusedWebWallpapers { get; set; }

    /// <summary>启动时清掉超过 3 天的运行日志，保留最近几天的排查记录。</summary>
    public bool CleanOldLogs { get; set; } = true;

    /// <summary>任务栏缩略图显示正在播的封面。关着就是系统默认的窗口快照。</summary>
    public bool TaskbarCover { get; set; } = true;

    /// <summary>点击主窗口关闭按钮时的默认行为（每次询问 / 收进托盘 / 直接退出）。</summary>
    public WindowCloseBehavior CloseBehavior { get; set; } = WindowCloseBehavior.Ask;

    /// <summary>检测到前台有全屏应用或游戏时自动暂停动态壁纸（兼容旧字段，新配置看 <see cref="WallpaperPauseMode"/>）。</summary>
    public bool PauseOnFullscreen { get; set; } = true;

    /// <summary>自动暂停模式：关闭 / 全屏应用 / 最大化或全屏 / 其他应用获得焦点。</summary>
    public WallpaperPauseMode WallpaperPauseMode { get; set; } = WallpaperPauseMode.Fullscreen;

    /// <summary>笔记本使用电池供电时触发自动节能。</summary>
    public bool PauseOnBattery { get; set; }

    /// <summary>触发自动节能条件后的壁纸动作（暂停画面 / 停止并释放内存）。</summary>
    public WallpaperPauseAction WallpaperPauseAction { get; set; } = WallpaperPauseAction.Pause;

    /// <summary>总开关：允许次元电台接管 RGB 设备。</summary>
    public bool LightingTakeoverEnabled { get; set; } = true;

    /// <summary>允许网页壁纸向已启用的 RGB 提供方推送灯效。</summary>
    public bool WallpaperLightingEnabled { get; set; } = true;

    /// <summary>次元电台内置灯效：没有壁纸灯效帧或开着演出时，按封面主色和音量驱动灯效。</summary>
    public BuiltinLightingMode BuiltinLightingMode { get; set; } = BuiltinLightingMode.AccentPulse;

    /// <summary>RGB 提供方：Corsair iCUE。</summary>
    public bool WallpaperLightingIcue { get; set; } = true;

    /// <summary>RGB 提供方：Razer Chroma。</summary>
    public bool WallpaperLightingChroma { get; set; } = true;

    /// <summary>RGB 提供方：ASUS Aura（经 Armoury Crate 的 aura.sdk.1 COM 接口）。</summary>
    public bool WallpaperLightingAsus { get; set; } = true;

    /// <summary>RGB 提供方：Maxsun Sync（经 MaxsunSyncService 的 5150 本地接口）。</summary>
    public bool WallpaperLightingMaxsun { get; set; } = true;

    /// <summary>RGB 提供方：七彩虹主板（HID 直连，按型号查灯珠数）。</summary>
    public bool WallpaperLightingColorful { get; set; } = true;

    /// <summary>RGB 提供方：精粤主板（HID 灯控，V1 逐灯，V2 整区同色）。</summary>
    public bool WallpaperLightingJginyue { get; set; } = true;

    /// <summary>RGB 提供方：机械键盘（HID 直连，型号表内置）。</summary>
    public bool WallpaperLightingKeyboard { get; set; } = true;

    /// <summary>RGB 提供方：蓝天/同方模具笔记本键盘（WMI 优先，InsydeDCHU.dll 回退）。</summary>
    public bool WallpaperLightingClevo { get; set; } = true;

    /// <summary>RGB 提供方：Windows 动态光效（HID LampArray）。</summary>
    public bool WallpaperLightingWindows { get; set; } = true;

    /// <summary>系统音频静音、锁屏或休眠时自动息灯，恢复后自动重新亮灯。</summary>
    public bool WallpaperLightingAutoOff { get; set; } = true;

    /// <summary>在任务栏上方显示桌面歌词。窗口归主程序画，歌词由各歌词插件供。</summary>
    public bool DesktopLyrics { get; set; } = false;

    /// <summary>桌面歌词副行显示译文。</summary>
    public bool DesktopLyricsTranslation { get; set; } = true;

    /// <summary>桌面歌词副行显示罗马音。</summary>
    public bool DesktopLyricsRomanization { get; set; } = true;

    /// <summary>桌面歌词按逐字时间点亮到当前字，没有逐字数据就整句常亮。</summary>
    public bool DesktopLyricsScan { get; set; } = true;

    /// <summary>桌面歌词按背景亮度自动换深浅字色。</summary>
    public bool DesktopLyricsAutoInverse { get; set; } = true;

    /// <summary>在任务栏空白处常驻显示迷你播放控制条。</summary>
    public bool TaskbarControllerEnabled { get; set; } = false;

    /// <summary>任务栏控制器优先显示当前实时歌词。</summary>
    public bool TaskbarControllerShowLyrics { get; set; } = true;

    /// <summary>任务栏控制器停靠基准（自动避让、靠右贴托盘或靠左）。</summary>
    public TaskbarControllerPosition TaskbarControllerPosition { get; set; } = TaskbarControllerPosition.Auto;

    /// <summary>任务栏控制器相对基准位置的水平拖动偏移（DIP）。</summary>
    public double TaskbarControllerOffsetX { get; set; } = 0;

    /// <summary>锁定任务栏控制器位置，禁止拖动。</summary>
    public bool TaskbarControllerLocked { get; set; } = false;

    /// <summary>任务栏控制器封面边缘的播放进度样式：关闭、细线或注水。</summary>
    public TaskbarCoverProgressStyle TaskbarControllerCoverProgress { get; set; } = TaskbarCoverProgressStyle.Line;

    /// <summary>悬停任务栏控制器封面时的放大方式：轻微放大、原地放大、大图预览或不放大。</summary>
    public TaskbarCoverHoverMode TaskbarControllerCoverHover { get; set; } = TaskbarCoverHoverMode.Slight;

    /// <summary>点击任务栏控制器封面时打开次元电台的正在播放，还是唤起对应播放器。</summary>
    public TrackToastClickAction TaskbarControllerCoverClickAction { get; set; } = TrackToastClickAction.OpenNowPlaying;

    /// <summary>是否把演出铺到桌面。</summary>
    public bool ShowEnabled { get; set; } = false;

    /// <summary>演出铺到哪块显示器，0 是主屏。旧配置的单屏字段，新配置看 <see cref="ShowMonitors"/>。</summary>
    public int ShowMonitor { get; set; } = 0;

    /// <summary>演出同时铺开的显示器编号列表；空列表时沿用 <see cref="ShowMonitor"/> 那一块。</summary>
    public List<int> ShowMonitors { get; set; } = [];

    /// <summary>演出背景怎么来：透出壁纸、封面氛围，或者深色玻璃。</summary>
    public ShowBackgroundSource ShowBackground { get; set; } = ShowBackgroundSource.Wallpaper;

    /// <summary>演出里显示封面。</summary>
    public bool ShowCover { get; set; } = true;

    /// <summary>演出里显示歌词。</summary>
    public bool ShowLyrics { get; set; } = true;

    /// <summary>演出里显示歌词译文。</summary>
    public bool ShowLyricsTranslation { get; set; } = true;

    /// <summary>演出里显示歌词罗马音。</summary>
    public bool ShowLyricsRomanization { get; set; } = true;

    /// <summary>演出里显示进度条。</summary>
    public bool ShowProgress { get; set; } = true;

    /// <summary>演出舞台顶部是否显示演出名与播放状态（PLAYING 等），默认显示。</summary>
    public bool ShowStageHeader { get; set; } = true;

    /// <summary>演出内容整体缩放，1 是原始大小。</summary>
    public double ShowContentScale { get; set; } = 1.0;

    /// <summary>演出整体透明度，1 是不透明。</summary>
    public double ShowOpacity { get; set; } = 1.0;

    /// <summary>只控制演出背景层，不影响封面和文字。</summary>
    public double ShowBackgroundOpacity { get; set; } = 1.0;

    /// <summary>D3D 那层背景和光效的整体透明度。1 是原样，压低就把桌面放出来。</summary>
    public double ShowEffectOpacity { get; set; } = 1.0;

    /// <summary>开启后演出先铺一块实底，桌面底层不再透出来。</summary>
    public bool ShowBlockDesktop { get; set; }

    /// <summary>唱片演出底部频谱的样式名，沿用频谱插件自己的叫法；默认镜像柱（Core 不引用 UI 层的样式表，这里写字面值）。</summary>
    public string ShowSpectrumStyle { get; set; } = "镜像柱";

    /// <summary>唱片演出的盘面颜色。默认白胶；旧设置缺这个字段时也走白胶。</summary>
    public string ShowVinylColor { get; set; } = ShowVinylColors.Default;

    /// <summary>当前在桌面跑的演出套装 id。</summary>
    public string ShowPresetId { get; set; } = ShowCatalog.Default.Id;

    /// <summary>用户自己复制出来的演出套装，内置套装不写进这里。</summary>
    public List<ShowPreset> ShowPresets { get; set; } = [];

    /// <summary>切歌时在屏幕顶部弹出灵动岛气泡通知。</summary>
    public bool TrackToastEnabled { get; set; } = true;

    /// <summary>通知形态：默认切歌才弹，也可以常驻显示当前歌词。</summary>
    public ToastDisplayMode TrackToastDisplayMode { get; set; } = ToastDisplayMode.OnTrackChange;

    /// <summary>点击通知的动作。</summary>
    public TrackToastClickAction TrackToastClickAction { get; set; } = TrackToastClickAction.OpenNowPlaying;

    /// <summary>切歌通知停留时长（秒），外围描边画完一圈的时间即为此值。</summary>
    public double TrackToastDurationSeconds { get; set; } = 4.0;

    /// <summary>切歌通知显示位置，默认屏幕顶部居中。开了"每块屏幕用不同位置"时，这里是没单独设过的屏幕共用的值。</summary>
    public TrackToastPosition TrackToastPosition { get; set; } = TrackToastPosition.TopCenter;

    /// <summary>位置是否按显示器分别设置。关掉就全用上面那个共用位置。</summary>
    public bool TrackToastPerMonitorPosition { get; set; } = false;

    /// <summary>各显示器单独设过的位置（显示器编号 → 位置）。没记的屏幕退回共用位置。</summary>
    public Dictionary<int, TrackToastPosition> TrackToastMonitorPositions { get; set; } = [];

    /// <summary>鼠标悬停在切歌通知上时：切换为播控按钮，或仅暂停倒计时画圈。</summary>
    public TrackToastHoverMode TrackToastHoverMode { get; set; } = TrackToastHoverMode.ShowControls;

    /// <summary>切歌通知显示的显示器编号列表（0 为主屏，空列表默认仅主屏；支持多选同时显示）。</summary>
    public List<int> TrackToastMonitors { get; set; } = [];

    /// <summary>检测到全屏游戏或视频时是否仍弹出切歌通知。</summary>
    public bool TrackToastShowInFullscreen { get; set; } = false;

    /// <summary>完整面板的进度条画法：细条还是波形。</summary>
    public TrackToastSeekStyle TrackToastSeekStyle { get; set; } = TrackToastSeekStyle.Bar;

    /// <summary>忽略 Chrome、Edge、Firefox 等浏览器的 SMTC 媒体信息，避免网页视频抢占正在播放的音乐。</summary>
    public bool IgnoreBrowserSmtc { get; set; } = true;

    /// <summary>
    /// 逐应用 SMTC 音源配置表（键为 <see cref="PlaybackSourceCatalog.NormalizeSourceKey"/> 归并后的应用标识）。
    /// 未单独配置某项字段的应用自动沿用 <see cref="IgnoreBrowserSmtc"/> 与全局 <see cref="ProgressLeadMs"/>。
    /// </summary>
    public Dictionary<string, SmtcSourceConfig> SmtcSources { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>全局快捷键总开关。关闭时不注册任何系统热键。</summary>
    public bool HotkeysEnabled { get; set; } = true;

    /// <summary>全局快捷键映射（动作 id → 按键文本，空串表示禁用）。</summary>
    public Dictionary<string, string> Hotkeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>用户是否已看过左下角封面「展开正在播放」的首次引导气泡。</summary>
    public bool NowPlayingCoverHintSeen { get; set; }

    /// <summary>用户是否已看过导入 Wallpaper Engine 网页壁纸前的兼容性说明。</summary>
    public bool WeImportCompatibilityNoticeSeen { get; set; }

    /// <summary>下载视频实际落在哪个目录。设置里没填就是数据目录下的 videos。</summary>
    [JsonIgnore]
    public string VideoDirectory => string.IsNullOrWhiteSpace(DownloadDirectory)
        ? Path.Combine(AppPaths.Root, "videos")
        : DownloadDirectory.Trim();

    /// <summary>
    /// 拷一份再改。设置页保存的是整份设置，直接改当前这份会把别的字段
    /// （比如预览播放器的音量）当成默认值一起写回去。
    /// </summary>
    public RadioSettings Clone()
    {
        var copy = (RadioSettings)MemberwiseClone();
        copy.PluginValues = new Dictionary<string, string>(PluginValues, StringComparer.OrdinalIgnoreCase);
        copy.Hotkeys = new Dictionary<string, string>(Hotkeys, StringComparer.OrdinalIgnoreCase);
        copy.TrackToastMonitors = [.. TrackToastMonitors];
        copy.WallpaperMonitors = [.. WallpaperMonitors];
        copy.ShowMonitors = [.. ShowMonitors];
        copy.TrackToastMonitorPositions = new Dictionary<int, TrackToastPosition>(TrackToastMonitorPositions);
        copy.ShowPresets = [.. ShowPresets];
        copy.WallpaperPropertyValues = WallpaperPropertyValues.ToDictionary(
            pair => pair.Key,
            pair => new Dictionary<string, string>(pair.Value, StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        copy.SmtcSources = SmtcSources.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Clone(),
            StringComparer.OrdinalIgnoreCase);
        return copy;
    }

    /// <summary>按原始或规范化 SMTC 标识查找逐应用配置。</summary>
    public SmtcSourceConfig? GetSmtcSourceConfig(string? sourceId)
    {
        var key = PlaybackSourceCatalog.NormalizeSourceKey(sourceId);
        if (key.Length == 0) return null;
        return SmtcSources.TryGetValue(key, out var config) ? config : null;
    }

    /// <summary>判定某 SMTC 音源是否启用：优先采用逐应用开关，未单独配置时回退全局 IgnoreBrowserSmtc。</summary>
    public bool IsSmtcSourceEnabled(string? sourceId)
    {
        var config = GetSmtcSourceConfig(sourceId);
        if (config?.Enabled is { } explicitEnabled)
            return explicitEnabled;

        return !IgnoreBrowserSmtc || !PlaybackSourceCatalog.IsBrowserSource(sourceId);
    }

    /// <summary>获取某 SMTC 音源实际生效的进度补偿（毫秒）：优先逐应用覆盖，否则回退全局 ProgressLeadMs。</summary>
    public int GetEffectiveProgressLeadMs(string? sourceId)
    {
        var config = GetSmtcSourceConfig(sourceId);
        return config?.ProgressLeadMs ?? ProgressLeadMs;
    }

    /// <summary>
    /// 宿主统一裁决某 SMTC 音源是否允许获取在线歌词：
    /// 1. 若用户在逐应用配置中显式设置了 AllowOnlineLyrics，直接采用；
    /// 2. 视频应用默认跳过在线取词；
    /// 3. 浏览器只要在主程序里已启用（单独启用或关闭全局忽略浏览器），即默认允许在线取词；
    /// 4. 其余音乐播放器默认允许。
    /// </summary>
    public bool ShouldFetchOnlineLyrics(string? sourceId)
    {
        var config = GetSmtcSourceConfig(sourceId);
        if (config?.AllowOnlineLyrics is { } explicitAllow)
            return explicitAllow;

        if (PlaybackSourceCatalog.IsVideoAppSource(sourceId))
            return false;

        if (PlaybackSourceCatalog.IsBrowserSource(sourceId))
            return IsSmtcSourceEnabled(sourceId);

        return true;
    }

    /// <summary>某块屏实际用的通知贴边：单独设过就用它，否则用共用位置。</summary>
    public TrackToastPosition ToastPositionFor(int monitorIndex) =>
        TrackToastPerMonitorPosition && TrackToastMonitorPositions.TryGetValue(monitorIndex, out var position)
            ? position
            : TrackToastPosition;

    /// <summary>壁纸实际要铺的显示器编号，去重升序；一块都没有就退回旧字段或主屏。</summary>
    public IReadOnlyList<int> EffectiveWallpaperMonitors() => NormalizeMonitors(WallpaperMonitors, WallpaperMonitor);

    /// <summary>演出实际要铺的显示器编号，去重升序；一块都没有就退回旧字段或主屏。</summary>
    public IReadOnlyList<int> EffectiveShowMonitors() => NormalizeMonitors(ShowMonitors, ShowMonitor);

    private static IReadOnlyList<int> NormalizeMonitors(List<int>? monitors, int legacy)
    {
        var list = monitors?.Where(index => index >= 0).Distinct().Order().ToList() ?? [];
        if (list.Count == 0) list.Add(Math.Max(0, legacy));
        return list;
    }

    /// <summary>读插件设置；没存过就返回插件自己声明的默认值。</summary>
    public string GetPluginValue(string pluginId, string key, string fallback) =>
        PluginValues.TryGetValue($"{pluginId}.{key}", out var value) ? value : fallback;

    public void SetPluginValue(string pluginId, string key, string value) =>
        PluginValues[$"{pluginId}.{key}"] = value;

    /// <summary>插件清单走哪条线路。默认官方地址，连不上可以在设置里换 CDN。</summary>
    public PluginMirror PluginMirror { get; set; } = PluginMirror.GitHub;

    /// <summary>配色方案的文件名后缀，对应 Styles/Palette.{值}.xaml。</summary>
    public string ColorScheme { get; set; } = "Dark";

    /// <summary>程序界面强调色是否随当前播放歌曲的封面主色动态变化。</summary>
    public bool FollowCoverAccent { get; set; } = false;

    /// <summary>正在播放页底部实时频谱是否跟随当前歌曲封面主色。</summary>
    public bool NowPlayingSpectrumFollowCover { get; set; } = true;

    /// <summary>正在播放页歌词下方是否轮播显示网易云热评和光玉寄语，默认开启。</summary>
    public bool NowPlayingShowHotComments { get; set; } = true;

    /// <summary>当前随程序发布的隐私政策版本（修改 PRIVACY.md 需要老用户重新确认时同步更新）。</summary>
    public const string CurrentPrivacyPolicyVersion = "2026-12-23";

    /// <summary>是否已完成首次启动引导（同意隐私政策并完成初始偏好）。</summary>
    public bool OnboardingCompleted { get; set; } = false;

    /// <summary>用户最近一次同意的隐私政策版本；与 <see cref="CurrentPrivacyPolicyVersion"/> 不一致时启动弹窗提示重新确认。</summary>
    public string AcceptedPrivacyPolicyVersion { get; set; } = string.Empty;

    /// <summary>是否发送匿名使用统计（仅上报软件版本、语言、匿名启动计数与脱敏崩溃摘要）。</summary>
    public bool TelemetryEnabled { get; set; } = true;

    /// <summary>本地随机生成的统一匿名标识，用于去重统计独立用户，不绑定硬件或账号。</summary>
    public string AnonymousClientId { get; set; } = string.Empty;

    /// <summary>导出作品包（.drpack）时的默认作者署名，留空表示匿名。</summary>
    public string PackAuthor { get; set; } = string.Empty;

    /// <summary>用户选择「忽略此版本」的主程序版本号，启动自动检测时跳过该版本。</summary>
    public string IgnoredUpdateVersion { get; set; } = string.Empty;

    /// <summary>
    /// 开发者模式：跳过插件来源校验，目录里的 DLL 不对 SHA-256 也照常加载。
    /// 只给开发者调试自己编译的插件用，普通用户开了等于给任意代码开门，默认关。
    /// </summary>
    public bool AllowUnverifiedPlugins { get; set; }

    /// <summary>
    /// 播放器上报位置和实际出声之间的补偿，单位毫秒，正数把进度往前推。
    /// 走 SMTC 时间轴的播放器都吃这个值；有内存补充器的播放器位置本来就准，不受影响。
    /// </summary>
    public int ProgressLeadMs { get; set; }

    /// <summary>
    /// 开发者选项：点「高清」角标时把封面参数（增强前后尺寸、专辑 ID）顶到 toast 并写一条日志，
    /// 用来核对增强有没有拿对碟。默认关。
    /// </summary>
    public bool CoverDebugToast { get; set; }

    /// <summary>GPU 持续异常占用检测保护开关，默认开启。</summary>
    public bool GpuOverloadGuardEnabled { get; set; } = true;

    /// <summary>跨卡渲染检测开关：渲染卡和壁纸 / 演出所在显示器的输出卡不一致时提示一次，默认开启。</summary>
    public bool GpuTopologyCheckEnabled { get; set; } = true;

    /// <summary>
    /// 已经提示过跨卡输出的拓扑签名（渲染卡与输出卡的物理标识）。
    /// 拓扑变了说明换了显卡偏好或显示器插口，值得重新提示一次。
    /// </summary>
    public string GpuMismatchNoticeSignature { get; set; } = string.Empty;

    /// <summary>
    /// 插件设置项的值，键是「插件id.设置项key」。
    /// 插件只认自己的键，主程序不解释里面的内容。
    /// </summary>
    public Dictionary<string, string> PluginValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 网页壁纸自定义属性的用户值：外层键是项目目录，内层键是属性名，值是 JSON 字面量。
    /// 没改过的属性不落盘，跟着项目默认值走。
    /// </summary>
    public Dictionary<string, Dictionary<string, string>> WallpaperPropertyValues { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>设置文件读写。坏文件当没设置过，不让程序起不来。</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static readonly object SaveLock = new();

    public RadioSettings Current { get; private set; } = new();

    public void Load()
    {
        try
        {
            if (!File.Exists(AppPaths.SettingsPath)) return;

            var json = File.ReadAllText(AppPaths.SettingsPath);
            Current = JsonSerializer.Deserialize<RadioSettings>(json, Options) ?? new RadioSettings();
            if (!json.Contains("\"WallpaperPauseMode\"", StringComparison.OrdinalIgnoreCase) && !Current.PauseOnFullscreen)
                Current.WallpaperPauseMode = WallpaperPauseMode.Off;
            NormalizeDictionaries(Current);
            MigrateDesktopLyrics(Current);
        }
        catch (Exception exception)
        {
            RadioLog.Warn("设置文件读取失败，改用默认设置", exception);
            Current = new RadioSettings();
        }
    }

    /// <summary>JSON 反序列化出来的字典是区分大小写的，统一换回忽略大小写。</summary>
    private static void NormalizeDictionaries(RadioSettings settings)
    {
        var outer = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, values) in settings.WallpaperPropertyValues ?? [])
        {
            if (string.IsNullOrWhiteSpace(path) || values is null) continue;
            outer[path] = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
        }
        settings.WallpaperPropertyValues = outer;

        settings.PluginValues = new Dictionary<string, string>(
            settings.PluginValues ?? [], StringComparer.OrdinalIgnoreCase);
        settings.Hotkeys = new Dictionary<string, string>(
            settings.Hotkeys ?? [], StringComparer.OrdinalIgnoreCase);

        var normalizedSources = new Dictionary<string, SmtcSourceConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawKey, config) in settings.SmtcSources ?? [])
        {
            if (string.IsNullOrWhiteSpace(rawKey) || config is null) continue;
            var key = PlaybackSourceCatalog.NormalizeSourceKey(rawKey);
            if (key.Length == 0) continue;
            normalizedSources[key] = config.Clone();
        }
        settings.SmtcSources = normalizedSources;

        settings.ShowVinylColor = ShowVinylColors.Normalize(settings.ShowVinylColor);
    }

    /// <summary>
    /// 桌面歌词的开关和显示项以前挂在在线歌词插件名下（lyrics.desktop.*），现在归主程序。
    /// 读到旧键就搬进新字段并删掉，免得以后每次启动又被插件那份旧值盖回去。
    /// </summary>
    private static void MigrateDesktopLyrics(RadioSettings settings)
    {
        var values = settings.PluginValues;

        if (values.Remove("lyrics.desktop", out var desktop))
            settings.DesktopLyrics = desktop is not ("0" or "false" or "False");

        if (values.Remove("lyrics.desktop.translation", out var translation))
            settings.DesktopLyricsTranslation = translation is not ("0" or "false" or "False");

        if (values.Remove("lyrics.desktop.romanization", out var romanization))
            settings.DesktopLyricsRomanization = romanization is not ("0" or "false" or "False");

        if (values.Remove("lyrics.desktop.scan", out var scan))
            settings.DesktopLyricsScan = scan is not ("0" or "false" or "False");

        if (values.Remove("lyrics.desktop.autoInverse", out var autoInverse))
            settings.DesktopLyricsAutoInverse = autoInverse is not ("0" or "false" or "False");
    }

    public void Save(RadioSettings settings)
    {
        lock (SaveLock)
        {
            Current = settings;

            try
            {
                AppPaths.EnsureCreated();
                var temp = $"{AppPaths.SettingsPath}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
                File.Move(temp, AppPaths.SettingsPath, overwrite: true);
            }
            catch (Exception exception)
            {
                RadioLog.Error("设置保存失败", exception);
                throw;
            }
        }
    }
}

public enum WallpaperScaleMode
{
    Fill,
    Fit,
    Stretch,
    Center
}

/// <summary>视频/图片/网页壁纸切换时的转场动画样式。数值按存盘用，只能追加不能重排。</summary>
public enum WallpaperTransitionStyle
{
    None,
    Fade,
    SlideLeft,
    SlideUp,
    ZoomFade,
    WipeRight,
    Random
}

/// <summary>视频壁纸加载方式。数值按存盘用，只能追加不能重排。</summary>
public enum WallpaperVideoLoadMode
{
    MemoryCache,
    Disk
}

/// <summary>任务栏控制器停靠位置。数值按存盘用，只能追加不能重排。</summary>
public enum TaskbarControllerPosition
{
    Right,
    Left,
    Auto
}

/// <summary>内置灯效模式。数值按存盘用，只能追加不能重排。</summary>
public enum BuiltinLightingMode
{
    Off,
    AccentPulse,
    AccentFlow,
    AccentSpectrum,
    RainbowFlow
}

/// <summary>任务栏控制器封面边缘的播放进度样式。数值按存盘用，只能追加不能重排。</summary>
public enum TaskbarCoverProgressStyle
{
    Off,
    Line,
    Fill
}

/// <summary>壁纸/演出自动暂停模式（对齐 Wallpaper Engine 逻辑）。数值按存盘用，只能追加不能重排。</summary>
public enum WallpaperPauseMode
{
    Off,
    Fullscreen,
    Maximized,
    FocusLost
}

/// <summary>触发自动节能条件后的壁纸动作。数值按存盘用，只能追加不能重排。</summary>
public enum WallpaperPauseAction
{
    Pause,
    StopAndFreeMemory
}

/// <summary>悬停任务栏控制器封面时的放大方式。数值按存盘用，只能追加不能重排。</summary>
public enum TaskbarCoverHoverMode
{
    /// <summary>轻微放大：约 1.1 倍，只在栏内变化。</summary>
    Slight,
    /// <summary>原地放大：以封面底边为轴长到 2 倍，顶出任务栏上方，同时推开右侧文字与按钮。</summary>
    Zoom,
    /// <summary>大图预览：在封面上方弹出独立大图卡片。</summary>
    Preview,
    /// <summary>不放大：保持原样，只留悬停高亮。</summary>
    None
}
