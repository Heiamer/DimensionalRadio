using System.Globalization;
using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using DimensionalRadio.Core;
using DimensionalRadio.Core.Media.Notes;
using DimensionalRadio.Core.Media.Playback;
using DimensionalRadio.Core.Models;
using DimensionalRadio.Plugins;

namespace DimensionalRadio.App;

/// <summary>一句的逐字扫描表：相对句首的起止秒和字符数，窗口拿它把"已唱"的部分裁出来。</summary>
internal sealed record ScanWord(double Start, double End, int Chars);

/// <summary>
/// 某一刻桌面歌词该显示什么。Playing=false 时窗口缩成一条，不显示内容。
/// 正文、译文、罗马音各占一行，副行为 null 就不显示那一行。
/// Words 是逐字扫描表，没有逐字数据就是 null（整句常亮）；Elapsed 是句内已唱秒数。
/// </summary>
internal sealed record LyricFrame(bool Playing, string Text, string? Translation, string? Romanization,
    IReadOnlyList<ScanWord>? Words, double Elapsed, double Duration = 0);

/// <summary>
/// 桌面歌词的数据这半边：跟着系统媒体会话走，换歌时向所有歌词源广播一次，
/// 谁总分最高谁上屏，分数相同先到先用；平时每 16 毫秒算一次当前该显示哪行。窗口只管把字画出来。
///
/// 词只留一首在内存里，切歌直接换，不做磁盘缓存 —— 桌面歌词断网时安静地不显示就行。
/// </summary>
internal sealed class LyricsBoard
{
    // 逐字扫描要跟着帧走，200 毫秒一跳看着像卡带，按 60 帧来。
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(16);

    private readonly RadioRuntime _runtime;
    private readonly PluginHost _host;
    private readonly DispatcherTimer _timer;

    // 各来源交来的词连总分收着，一首歌最多几个源，线性找就够。
    // "自动"挑总分最高的一份；用户手动选源只对当前这首歌生效，切歌后回自动。
    private readonly List<RankedLyric> _documents = [];
    private string? _activeSource;
    private LyricDocument? _current;
    // 异步晚到的更高分歌词源不强行顶掉正在唱的这一句，先暂存到这里，等下一句切入时平滑替换。
    private LyricDocument? _pendingCurrent;
    private int _pendingSwitchAfterIndex = -1;
    private double _pendingSwitchAt;

    private sealed record RankedLyric(LyricDocument Document, LyricScore Score);

    private void ClearPendingSwitch()
    {
        _pendingCurrent = null;
        _pendingSwitchAfterIndex = -1;
        _pendingSwitchAt = 0;
    }
    private string _trackKey = string.Empty;
    // 当前曲目的网易云歌曲 ID：网易云播放时来自播放器内存，其他播放器来自网易云歌词源的搜索匹配。
    // 歌词页下方的信息框按它直查对应评论区；切歌时随新一轮广播换掉。
    private string? _netEaseSongId;
    // 当前曲目是否和麻枝准相关（歌名 / 歌手 / 歌词里出现 Jun Maeda、麻枝准），
    // 对上了播放页就优先展示光玉寄语。
    private bool _keyWishMatched;
    private double _broadcastDuration;
    private bool _durationRetried;
    private string _status = string.Empty;
    private string? _lastShown;
    private LyricLine? _scanLine;
    private IReadOnlyList<ScanWord>? _scanWords;
    private int _serial;
    private CancellationTokenSource? _broadcastCts;

    // 手上的词都已平移到这个偏移。入库平移到它，偏移插件改数后按差量整体重平移，不会叠加。
    private double _appliedOffset;

    // 最近一次收到提交的那轮广播，用来区分"没人交词"和"已经有人交了"。
    private int _acceptedSerial = -1;

    // 想在桌面上画歌词的面板插件。宿主重载插件时换一批，每帧推之前读这个字段，不现扫 Loaded。
    private IReadOnlyList<ILyricsPanelPlugin> _panels = [];

    // 桌面歌词卡要不要这份数据（窗口可见时开、藏起来时关）。
    // 但只要桌面上还有歌词面板插件、正在播放页开着、或者通知正显示歌词，节拍就不能停。
    private bool _windowWants;
    private bool _pageWants;
    private bool _stageWants;
    private bool _toastWants;
    private bool _taskbarWants;
    private bool _webWallpaperWants;

    public LyricsBoard(RadioRuntime runtime, PluginHost host)
    {
        _runtime = runtime;
        _host = host;
        _panels = host.LyricsPanels;
        host.Changed += OnPluginsChanged;
        runtime.SettingsChanged += OnSettingsChanged;

        _timer = new DispatcherTimer { Interval = Interval };
        _timer.Tick += (_, _) => Tick();
    }

    private void OnSettingsChanged(object? sender, DimensionalRadio.Core.Storage.RadioSettings settings)
    {
        _timer.Dispatcher.BeginInvoke(() =>
        {
            var playback = _runtime.State.Playback;
            if (!playback.HasSession || string.IsNullOrWhiteSpace(playback.Title)) return;

            var allowed = settings.ShouldFetchOnlineLyrics(playback.SourceId);
            if (allowed && _current is null && _documents.Count == 0)
                RescanLyrics();
        });
    }

    private void OnPluginsChanged()
    {
        _panels = _host.LyricsPanels;
        RefreshTimer();
    }

    /// <summary>每次算出来的东西都推给窗口，窗口自己决定展开还是缩回去。</summary>
    public event Action<LyricFrame>? Updated;

    /// <summary>可用歌词源或当前生效源发生变化时通知菜单/页面刷新。</summary>
    public event Action? SourcesChanged;

    /// <summary>当前曲目的网易云 ID 变了（切歌、网易云歌词源交来匹配结果）时通知页面。</summary>
    public event Action? NetEaseSongChanged;

    /// <summary>切歌（歌名 / 歌手变了）时通知：页面据此清掉上一首的附加数据。</summary>
    public event Action? TrackChanged;

    /// <summary>当前曲目是否命中麻枝准关键词发生变化时通知页面。</summary>
    public event Action? KeyWishChanged;

    /// <summary>当前曲目的网易云歌曲 ID；不知道对应哪首网易云歌曲时为 null。</summary>
    public string? NetEaseSongId => _netEaseSongId;

    /// <summary>当前曲目是否和麻枝准相关；命中时优先展示光玉寄语。</summary>
    public bool KeyWishMatched => _keyWishMatched;

    /// <summary>按当前曲目信息和手头的歌词重算麻枝准关键词命中；结果变了才通知。</summary>
    private void RefreshKeyWish(PlaybackSnapshot? playback = null)
    {
        var matched = KeyWishPolicy.Matches(playback ?? _runtime.State.Playback, _documents.Select(item => item.Document));
        if (matched == _keyWishMatched) return;

        _keyWishMatched = matched;
        KeyWishChanged?.Invoke();
    }

    /// <summary>换掉当前曲目的网易云 ID；只在真的变了时通知，同一首重复交来的不动。</summary>
    private void SetNetEaseSongId(string? songId)
    {
        var normalized = string.IsNullOrWhiteSpace(songId) ? null : songId.Trim();
        if (string.Equals(normalized, _netEaseSongId, StringComparison.Ordinal)) return;

        _netEaseSongId = normalized;
        NetEaseSongChanged?.Invoke();
    }

    /// <summary>交来词的来源名，总分高的排前面，右键菜单拿它列表。</summary>
    public IReadOnlyList<string> Sources => _documents
        .OrderByDescending(item => item.Score.Total)
        .Select(item => item.Document.Source)
        .ToArray();

    /// <summary>用户锁定的来源；null = 自动（挑总分最高的一份）。</summary>
    public string? ActiveSource => _activeSource;

    /// <summary>当前实际生效的来源名（含自动模式选中的源）。</summary>
    public string? CurrentSource => _current?.Source;

    private LyricScore ScoreOf(string source) =>
        _documents.FirstOrDefault(item => string.Equals(item.Document.Source, source, StringComparison.Ordinal))?.Score
        ?? default;

    private double? ScoreDuration()
    {
        var duration = _broadcastDuration > 0 ? _broadcastDuration : _runtime.State.Playback.DurationSeconds;
        return duration > 0 ? duration : null;
    }

    /// <summary>切歌词来源：null 回自动（挑总分最高的一份），其余按名字认。</summary>
    public void SetSource(string? source)
    {
        _activeSource = source;
        _current = source is null
            ? _documents.OrderByDescending(item => item.Score.Total).FirstOrDefault()?.Document
            : _documents.FirstOrDefault(item => string.Equals(item.Document.Source, source, StringComparison.Ordinal))?.Document;
        ClearPendingSwitch();
        _scanLine = null;
        _lastShown = null;
        SourcesChanged?.Invoke();
    }

    /// <summary>向任意右键/下拉菜单填充「自动」与各可用歌词源。</summary>
    public void PopulateSourceMenu(ItemCollection items)
    {
        var autoLabel = _activeSource is null && _current is not null
            ? $"自动（{_current.Source}）"
            : "自动（最高分）";

        var autoItem = new MenuItem { Header = autoLabel, IsChecked = _activeSource is null };
        autoItem.Click += (_, _) => SetSource(null);
        items.Add(autoItem);

        foreach (var source in Sources)
        {
            var item = new MenuItem
            {
                Header = source,
                IsChecked = string.Equals(_activeSource, source, StringComparison.Ordinal)
            };
            item.Click += (_, _) => SetSource(source);
            items.Add(item);
        }

        items.Add(new Separator());
        var rescan = new MenuItem { Header = "重新搜索歌词" };
        rescan.Click += (_, _) => RescanLyrics();
        items.Add(rescan);
    }

    /// <summary>手动清空当前曲目的歌词并向所有已启用歌词源重新广播搜索一次。</summary>
    public void RescanLyrics()
    {
        var playback = _runtime.State.Playback;
        if (!playback.HasSession || string.IsNullOrWhiteSpace(playback.Title)) return;

        _documents.Clear();
        _current = null;
        ClearPendingSwitch();
        _activeSource = null;
        _scanLine = null;
        _lastShown = null;
        _durationRetried = false;
        _broadcastDuration = playback.DurationSeconds;

        RadioLog.Info($"[歌词换歌] 手动重新搜索 “{playback.Title}”");
        SourcesChanged?.Invoke();
        Broadcast(playback);
    }

    public void Start()
    {
        _windowWants = true;
        RefreshTimer();
    }

    public void Stop()
    {
        _windowWants = false;
        RefreshTimer();
    }

    public void SetPageWants(bool wants)
    {
        if (_pageWants == wants) return;
        _pageWants = wants;
        RefreshTimer();
    }

    /// <summary>桌面演出开着时，歌词板也得一直算词。</summary>
    public void SetStageWants(bool wants)
    {
        if (_stageWants == wants) return;
        _stageWants = wants;
        RefreshTimer();
    }

    /// <summary>通知窗口要显示歌词（常驻条、切歌弹窗）时也得算词，不然它只拿得到歌名。</summary>
    public void SetToastWants(bool wants)
    {
        if (_toastWants == wants) return;
        _toastWants = wants;
        RefreshTimer();
    }

    /// <summary>任务栏控制器开启且显示实时歌词时保持歌词板计时器运转。</summary>
    public void SetTaskbarWants(bool wants)
    {
        if (_taskbarWants == wants) return;
        _taskbarWants = wants;
        RefreshTimer();
    }

    /// <summary>网页壁纸订阅了 dradio.onLyrics 时保持歌词板计时器运转。</summary>
    public void SetWebWallpaperWants(bool wants)
    {
        if (_webWallpaperWants == wants) return;
        _webWallpaperWants = wants;
        RefreshTimer();
    }

    /// <summary>桌面歌词卡要就开；卡不要但还有歌词面板插件或正在播放页在用，也得开着喂它们。</summary>
    private void RefreshTimer()
    {
        if (_windowWants || _pageWants || _stageWants || _toastWants || _taskbarWants || _webWallpaperWants || _panels.Count > 0)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    private void Tick()
    {
        var playback = _runtime.State.Playback;

        ApplyOffsetIfChanged();

        var trackPresent = playback.HasSession && !string.IsNullOrWhiteSpace(playback.Title);
        var playing = trackPresent && playback.IsPlaying;
        var position = PlaybackClock.EstimatePosition(playback, DateTimeOffset.Now);

        if (!playing)
        {
            // 暂停不算在播：桌面卡缩回去，词留着，按播放键回来还能接着用。
            // 桌面歌词面板不缩：暂停时把字冻在原地，跟苹果那边一个待遇。
            PushPanels(false, trackPresent, position);
            Emit(new LyricFrame(false, string.Empty, null, null, null, 0));
            return;
        }

        var key = playback.Title + "\u0001" + playback.Artist;

        if (!string.Equals(key, _trackKey, StringComparison.Ordinal))
        {
            // 元数据一变就扔词重找，这里把变化本身记下来：歌名闪不闪、怎么变的，一抓一个准。
            RadioLog.Info($"[歌词换歌] 键变 旧“{Describe(_trackKey)}” → 新“{Describe(key)}”，位置 {position:0.#}s，时长 {playback.DurationSeconds:0.#}s");
            _trackKey = key;
            _activeSource = null;
            _documents.Clear();
            _current = null;
            ClearPendingSwitch();
            // 旧歌的关键词命中跟着一起作废，新歌由随后的 Broadcast 重算；两首都是麻枝准也得重新通知一次。
            _keyWishMatched = false;
            SourcesChanged?.Invoke();
            TrackChanged?.Invoke();
            _broadcastDuration = playback.DurationSeconds;
            _durationRetried = false;
            Broadcast(playback);
        }
        else if (!_durationRetried && playback.DurationSeconds > 0 &&
                 (_broadcastDuration <= 0 ||
                  Math.Abs(playback.DurationSeconds - _broadcastDuration) >= 15))
        {
            // 切歌首帧时长可能是 0（网易云内存补充还没来得及读、QQ 切歌瞬间先报新歌名），
            // 也可能错拿了上一首歌的时长；等真实时长回来补搜一次，时长不对的版本靠它筛掉（每首最多一次）。
            var change = _broadcastDuration > 0
                ? $"校准 {_broadcastDuration:0.#}s → {playback.DurationSeconds:0.#}s"
                : $"补齐 0s → {playback.DurationSeconds:0.#}s";
            RadioLog.Info($"[歌词换歌] 真实时长{change}，用新时长重搜");
            _broadcastDuration = playback.DurationSeconds;
            _durationRetried = true;
            _documents.Clear();
            _current = null;
            ClearPendingSwitch();
            SourcesChanged?.Invoke();
            Broadcast(playback);
        }

        var (lineIndex, line) = LineAt(position);

        if (_pendingCurrent is not null && (lineIndex != _pendingSwitchAfterIndex || position >= _pendingSwitchAt))
        {
            var nextSource = _pendingCurrent.Source;
            _current = _pendingCurrent;
            ClearPendingSwitch();
            _scanLine = null;
            _lastShown = null;
            SourcesChanged?.Invoke();
            (lineIndex, line) = LineAt(position);
            RadioLog.Info($"[歌词换歌] 已在下一句平滑切换至 {nextSource}");
        }

        if (line is null)
        {
            // 还没有词可显示，正文放歌名，找词状态放译文那行。
            // 这条路径 16ms 跑一次，显示内容没变就不记日志。
            var shown = $"{playback.Title}\u0001{(_current is null ? "词没在手" : "词在手")}\u0001{_status}";
            if (!string.Equals(shown, _lastShown, StringComparison.Ordinal))
            {
                _lastShown = shown;
                RadioLog.Info($"[歌词换歌] 歌名显示 “{playback.Title}”，{_status}（{(_current is null ? "词没在手" : "词在手，还没进第一行")}），位置 {position:0.#}s");
            }

            PushPanels(true, true, position);
            Emit(new LyricFrame(true, playback.Title, _status, null, null, 0));
            return;
        }

        _lastShown = null;

        var (translation, romanization) = SubtitlesOf(line);

        // 扫描表按行缓存：行没变就复用同一份引用，窗口靠引用相等跳过重复提交。
        if (!ReferenceEquals(line, _scanLine))
        {
            _scanLine = line;
            _scanWords = BuildScanWords(line);
        }

        var lineDuration = line.End > line.Start
            ? line.End - line.Start
            : (_current is not null && lineIndex >= 0 && lineIndex + 1 < _current.Lines.Count
                ? Math.Max(0, _current.Lines[lineIndex + 1].Start - line.Start)
                : 0);

        PushPanels(true, true, position);
        Emit(new LyricFrame(true, WithBackground(line), translation, romanization,
            _runtime.Settings.DesktopLyricsScan ? _scanWords : null, Math.Max(0, position - line.Start), lineDuration));
    }

    /// <summary>
    /// 给桌面上画歌词的插件推一帧。词、行号、位置、句内进度都在这里算好；
    /// 暂停/没歌也推，插件自己看 Playing / HasTrack 决定冻住还是收起来。
    /// </summary>
    /// <summary>最近一帧完整歌词状态，演出里的嵌入式歌词面板也读这一份。</summary>
    public LyricsPanelFrame? CurrentPanelFrame { get; private set; }

    private void PushPanels(bool playing, bool hasTrack, double position)
    {
        var lines = _current?.Lines;
        var index = lines is { Count: > 0 } ? LineIndexAt(lines, position) : -1;
        var elapsed = index >= 0 ? Math.Max(0, position - lines![index].Start) : 0;

        var frame = new LyricsPanelFrame(playing, hasTrack, _current, index, position, elapsed);
        CurrentPanelFrame = frame;

        foreach (var panel in _panels)
        {
            if (!_host.IsPluginEnabled(panel.Id)) continue;

            try
            {
                panel.OnLyricsFrame(frame);
            }
            catch (Exception exception)
            {
                _host.ReportPluginException(panel, exception, "绘制歌词帧");
            }
        }
    }

    /// <summary>副行按设置各看各的开关，一行一个，不往一起拼。</summary>
    private (string? Translation, string? Romanization) SubtitlesOf(LyricLine line)
    {
        var translation = _runtime.Settings.DesktopLyricsTranslation && !string.IsNullOrWhiteSpace(line.Translation)
            ? line.Translation
            : null;
        var romanization = _runtime.Settings.DesktopLyricsRomanization && !string.IsNullOrWhiteSpace(line.Romanization)
            ? line.Romanization
            : null;

        return (translation, romanization);
    }

    /// <summary>
    /// 偏移插件改了数就把手上的词整体重平移。数据层偏移：入库前就平移好，
    /// 之后任何消费方拿到的都是偏移后的时间轴。插件卸载时 OffsetSeconds 归零，这里自然把手上的词退回原轴。
    /// </summary>
    private void ApplyOffsetIfChanged()
    {
        var offset = _host.LyricsTiming?.OffsetSeconds ?? 0;
        if (offset == _appliedOffset) return;

        var delta = offset - _appliedOffset;
        _appliedOffset = offset;

        for (var index = 0; index < _documents.Count; index++)
            _documents[index] = _documents[index] with { Document = Shift(_documents[index].Document, delta) };

        if (_current is not null)
        {
            var currentSource = _current.Source;
            _current = _documents.FirstOrDefault(item =>
                string.Equals(item.Document.Source, currentSource, StringComparison.Ordinal))?.Document;
        }

        if (_pendingCurrent is not null)
        {
            var pendingSource = _pendingCurrent.Source;
            _pendingCurrent = _documents.FirstOrDefault(item =>
                string.Equals(item.Document.Source, pendingSource, StringComparison.Ordinal))?.Document;
            _pendingSwitchAt += delta;
        }

        _scanLine = null;
        _lastShown = null;

        // 首行位置一起打出来：偏移到底动没动到显示的那根轴，一眼可查。
        var firstLine = _current?.Lines.Count > 0 ? _current.Lines[0].Start : -1;
        RadioLog.Info($"[歌词偏移] 时间轴整体{(delta >= 0 ? "延后" : "提前")} {Math.Abs(delta):0.##}s → 当前偏移 {_appliedOffset:+0.##;-0.##;0}s，" +
            $"{_documents.Count} 个来源在手{( _current is null ? "" : $"，上屏 {_current.Source} 首行 {firstLine:0.#}s" )}");
    }

    /// <summary>整份歌词按 delta 平移（秒）。逐字的起止跟行一起走，句内相对关系不动；和声自带的那套也一起挪。</summary>
    private static LyricDocument Shift(LyricDocument document, double delta)
    {
        if (delta == 0 || document.Lines.Count == 0) return document;

        var lines = new LyricLine[document.Lines.Count];
        for (var index = 0; index < lines.Length; index++)
        {
            var line = document.Lines[index];

            lines[index] = line with
            {
                Start = line.Start + delta,
                End = line.End + delta,
                Words = ShiftWords(line.Words, delta),
                Background = line.Background is { } background
                    ? background with { Words = ShiftWords(background.Words, delta) }
                    : null
            };
        }

        return document with { Lines = lines };
    }

    private static IReadOnlyList<LyricWord> ShiftWords(IReadOnlyList<LyricWord> words, double delta)
    {
        if (words.Count == 0) return words;

        var shifted = new LyricWord[words.Count];
        for (var index = 0; index < shifted.Length; index++)
            shifted[index] = words[index] with { Start = words[index].Start + delta, End = words[index].End + delta };

        return shifted;
    }

    /// <summary>单行歌词窗没有副行的位置，和声就拼回正文里，括号原样留着。</summary>
    private static string WithBackground(LyricLine line) =>
        line.Background is { } background ? $"{line.Text} {background.Text}" : line.Text;

    /// <summary>把逐字时间折成相对句首的秒数表，没有逐字数据就返回 null（整句常亮）。</summary>
    private static IReadOnlyList<ScanWord>? BuildScanWords(LyricLine line)
    {
        if (line.Words.Count == 0) return null;

        var words = new List<ScanWord>();
        foreach (var word in line.Words)
        {
            if (word.Text.Length == 0) continue;
            words.Add(new ScanWord(word.Start - line.Start, word.End - line.Start, word.Text.Length));
        }

        return words.Count == 0 ? null : words;
    }

    /// <summary>在线歌词插件自己的开关（如 Apple 原名解析），没配过就按默认开着算。</summary>
    private bool On(string key) => _host.GetSetting("lyrics", key) != "0";

    /// <summary>键是"歌名␁艺人"拼的，日志里换成人话。</summary>
    private static string Describe(string key) => key.Replace("\u0001", " | ");

    /// <summary>
    /// 停掉进行中的搜词：序号自增拦住迟到的提交，取消令牌把插件里挂着 HTTP 的任务打断。
    /// 插件的 Shutdown 只能退订以后的事件，管不了正在执行的调用 —— 那些调用不结束，
    /// 插件程序集就被任务栈钉住，GC 收不掉，文件句柄放不开，覆盖安装必占用。
    /// </summary>
    public void StopBroadcast()
    {
        _serial++;
        _broadcastCts?.Cancel();
        _broadcastCts?.Dispose();
        _broadcastCts = null;
        _status = string.Empty;
    }

    /// <summary>
    /// 换歌就去插件要词。请求带序号，切得快时旧结果直接丢掉，上一轮的搜索随切歌取消。
    /// Apple Music 优先去曲库还原原名（约一秒），成功用原名广播一轮，
    /// 失败才用译名直接广播 —— 不跑译名抢答，译名和罗马字歌手在中文歌词源基本是白搜。
    /// </summary>
    private void Broadcast(PlaybackSnapshot playback, bool allowOriginal = true)
    {
        // 网易云在播时内存里直接有这首的 ID；没装歌词插件也能凭它拉评论，所以放在插件判断前面。
        SetNetEaseSongId(playback.NetEaseSongId);

        // 有些歌的歌手字段就写着麻枝准，不必等歌词到；歌词到齐后 Accept 里还会再算一次。
        RefreshKeyWish(playback);

        var plugins = _host.LyricsPlugins;

        if (plugins.Count == 0)
        {
            _status = "没有装歌词插件";
            return;
        }

        if (allowOriginal && AppleMusicOriginalResolver.IsAppleMusic(playback.SourceId) &&
            On("apple.original") && !string.IsNullOrWhiteSpace(playback.Artist))
        {
            // 占住新序号作废上一轮的迟到提交；解析期间切歌的话，完成回调会按曲目键丢弃结果。
            ++_serial;
            _status = "正在找歌词…";
            _ = ResolveThenBroadcastAsync(playback);
            return;
        }

        var serial = ++_serial;

        // 上一轮还没找完的随切歌取消；插件就算不理会，提交也会被序号拦下。
        _broadcastCts?.Cancel();
        _broadcastCts?.Dispose();
        _broadcastCts = new CancellationTokenSource();

        _status = "正在找歌词…";
        var requested = DateTimeOffset.Now;
        var allowOnlineLyrics = _runtime.Settings.ShouldFetchOnlineLyrics(playback.SourceId);
        var request = new LyricRequest(playback.Title, playback.Artist, playback.Album,
            playback.DurationSeconds > 0 ? playback.DurationSeconds : null,
            playback.SourceId, playback.CanonicalTitle, playback.CanonicalArtist, playback.CanonicalAlbum,
            playback.AppleSongId)
        {
            NetEaseSongId = playback.NetEaseSongId,
            AllowOnlineLyrics = allowOnlineLyrics
        };

        // 广播给每个歌词源，源之间互不认识、互不等待：谁先交词谁先上屏，后交的顶先交的。
        var tasks = plugins.Select(plugin =>
            ProbeAsync(plugin, request, serial, playback.Title, requested, _broadcastCts.Token)).ToArray();
        _ = Task.WhenAll(tasks).ContinueWith(_ => _timer.Dispatcher.BeginInvoke(() => AllSourcesDone(serial, playback.Title)));
    }

    /// <summary>Apple 曲库还原原名和原名歌手；还原出来才播原名轮。解析期间切歌就整体作废。</summary>
    private async Task ResolveThenBroadcastAsync(PlaybackSnapshot playback)
    {
        var original = await _runtime.AppleMusicResolver.ResolveAsync(playback.Title, playback.Artist, playback.Album,
            playback.DurationSeconds > 0 ? playback.DurationSeconds : null, CancellationToken.None);

        await _timer.Dispatcher.BeginInvoke(() =>
        {
            // 解析期间切歌了：当前键已经不是这首歌，结果整个丢掉。
            var key = playback.Title + "\u0001" + playback.Artist;
            if (!string.Equals(key, _trackKey, StringComparison.Ordinal)) return;

            if (original is not null)
            {
                RadioLog.Info($"[歌词换歌] “{playback.Title}” 还原出原名“{original.Title}” / {original.Artist}，用原名找词（{original.Region} 区）");
                Broadcast(playback with
                {
                    Title = original.Title,
                    Artist = original.Artist,
                    Album = original.Album.Length > 0 ? original.Album : playback.Album,
                    DurationSeconds = original.DurationSeconds ?? playback.DurationSeconds,
                    AppleSongId = original.TrackId?.ToString(CultureInfo.InvariantCulture)
                }, allowOriginal: false);
                return;
            }

            RadioLog.Info($"[歌词换歌] “{playback.Title}” 没还原出原名，按译名直接找");
            Broadcast(playback, allowOriginal: false);
        });
    }

    /// <summary>这一轮的源全找完了。没人交过词才说这首歌没词，交了就不打扰。</summary>
    private void AllSourcesDone(int serial, string title)
    {
        if (serial != _serial || serial == _acceptedSerial) return;

        _status = "这首歌没有歌词";
        RadioLog.Info($"[歌词换歌] “{title}” 所有歌词源都说没有");
    }

    /// <summary>一个歌词源跑一轮。挂了只算它没找到，不能连累别的源。</summary>
    private async Task<bool> ProbeAsync(ILyricsPlugin plugin, LyricRequest request,
        int serial, string title, DateTimeOffset requested, CancellationToken cancellationToken)
    {
        try
        {
            return await plugin.OnTrackChangedAsync(request, new LyricsSink(this, serial, title, requested), cancellationToken);
        }
        catch (Exception exception)
        {
            if (!_host.ReportPluginException(plugin, exception, "歌词找词"))
                RadioLog.Warn($"[歌词广播] {plugin.Id} 找词出错：{title}", exception);
            return false;
        }
    }

    /// <summary>
    /// 收到一份提交：按来源收进列表，右键菜单才有得选；上屏的只有"当前源"那一份。
    /// 自动 = 挑总分最高的一份，分数相同先到先用；锁了源就只认锁的那家。切歌后交到的直接丢弃。
    /// </summary>
    private void Accept(int serial, string title, LyricDocument document, DateTimeOffset requested)
    {
        if (serial != _serial) return;

        // 总评分按交来的原始时间轴算，偏移插件挪的那点时间不算进时长贴合里。
        var score = LyricQuality.Evaluate(document, ScoreDuration());

        // 入库即偏移：交来的词是原始时间轴，先平移到当前偏移，和手上的词保持同一根轴。
        document = Shift(document, _appliedOffset);

        // 同一来源重新交词（重试、重新解析）就顶掉自己那份旧的。
        _documents.RemoveAll(item => string.Equals(item.Document.Source, document.Source, StringComparison.Ordinal));
        _documents.Add(new RankedLyric(document, score));

        var shouldAdopt = _activeSource is null
            ? _current is null ||
              string.Equals(_current.Source, document.Source, StringComparison.Ordinal) ||
              score.Total > ScoreOf(_current.Source).Total
            : string.Equals(_activeSource, document.Source, StringComparison.Ordinal);

        var deferred = false;
        if (shouldAdopt)
        {
            var position = PlaybackClock.EstimatePosition(_runtime.State.Playback, DateTimeOffset.Now);
            var (currentIndex, currentLine) = LineAt(position);

            if (_activeSource is null && _current is not null && currentLine is not null)
            {
                if (_pendingCurrent is null ||
                    score.Total >= ScoreOf(_pendingCurrent.Source).Total)
                {
                    _pendingCurrent = document;
                    _pendingSwitchAfterIndex = currentIndex;
                    _pendingSwitchAt = currentLine.End > currentLine.Start
                        ? currentLine.End
                        : (currentIndex >= 0 && currentIndex + 1 < _current.Lines.Count
                            ? _current.Lines[currentIndex + 1].Start
                            : double.PositiveInfinity);
                    deferred = true;
                }
            }
            else
            {
                _current = document;
                ClearPendingSwitch();
                _scanLine = null;
                _lastShown = null;
            }
        }

        _status = string.Empty;
        _acceptedSerial = serial;

        // 其他播放器播放时，网易云源搜索匹配到的歌 ID 随词一起交上来，记下来给热评框用。
        if (!string.IsNullOrWhiteSpace(document.NetEaseSongId))
            SetNetEaseSongId(document.NetEaseSongId);

        // 歌词文本里可能写着「作词：麻枝准」，到词后再核一次。
        RefreshKeyWish();
        SourcesChanged?.Invoke();

        RadioLog.Info($"[歌词换歌] “{title}” ← {document.Source} 交来 {document.Lines.Count} 行，总分 {score.Total}" +
            $"（身份 {score.Match}→{score.MatchContribution} · 逐字 {score.Words} · 译文 {score.Translation} · 罗马音 {score.Romanization} · 时长 {score.Timeline}），" +
            $"耗时 {(DateTimeOffset.Now - requested).TotalMilliseconds:0} ms（{_documents.Count} 个来源在手）" +
            (deferred ? "（将在下一句平滑切换）" : string.Empty));
    }

    /// <summary>广播时发给每个歌词源的提交通道，投递回 UI 线程落地。</summary>
    private sealed class LyricsSink(LyricsBoard board, int serial, string title, DateTimeOffset requested)
        : ILyricsSink
    {
        public void Submit(LyricDocument document) =>
            board._timer.Dispatcher.BeginInvoke(() => board.Accept(serial, title, document, requested));
    }

    /// <summary>
    /// 手动导入一份字幕文件。按扩展名找认领的插件，解析成词就顶掉现在这份；
    /// 换歌键不动，同一首歌里一直用它，切歌自动回到在线找词。
    /// 导入失败不动现有的词。返回给页面看的消息；卡片状态行同步更新。
    /// </summary>
    public async Task<string> ImportAsync(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var importer = _host.LyricsImporters.FirstOrDefault(plugin =>
            plugin.Extensions.Any(item => string.Equals(item, extension, StringComparison.OrdinalIgnoreCase)));

        if (importer is null)
        {
            _status = $"没有插件支持 {extension} 字幕";
            RadioLog.Warn($"[歌词导入] 扩展名 {extension} 没有插件认领：{Path.GetFileName(path)}");
            return _status;
        }

        try
        {
            var requested = DateTimeOffset.Now;
            var parsed = await importer.ParseAsync(path);
            var score = LyricQuality.Evaluate(parsed, ScoreDuration());
            var document = Shift(parsed, _appliedOffset);

            // 导入的这份直接顶上屏并锁定在当前曲目内（切歌自动恢复自动选源），避免被迟到的在线源顶掉。
            _documents.RemoveAll(item => string.Equals(item.Document.Source, document.Source, StringComparison.Ordinal));
            _documents.Add(new RankedLyric(document, score));
            _activeSource = document.Source;
            _current = document;
            ClearPendingSwitch();
            _scanLine = null;
            _lastShown = null;
            _status = string.Empty;
            SourcesChanged?.Invoke();

            RadioLog.Info($"[歌词导入] {Path.GetFileName(path)} → {document.Lines.Count} 行（{document.Source}），" +
                $"耗时 {(DateTimeOffset.Now - requested).TotalMilliseconds:0} ms");

            return $"已导入 {Path.GetFileName(path)}（{document.Lines.Count} 行）";
        }
        catch (Exception exception)
        {
            _status = "字幕导入失败";
            if (!_host.ReportPluginException(importer, exception, "解析字幕"))
                RadioLog.Warn($"[歌词导入] {Path.GetFileName(path)} 解析失败", exception);

            return $"字幕导入失败：{exception.Message}";
        }
    }

    /// <summary>行是按时间排好的，二分找最后一句已经开始的。只看当前源那份词。</summary>
    private (int Index, LyricLine? Line) LineAt(double position)
    {
        var lines = _current?.Lines;

        if (lines is null || lines.Count == 0) return (-1, null);

        var index = LineIndexAt(lines, position);
        return (index, index < 0 ? null : lines[index]);
    }

    /// <summary>最后一句已经开始的行下标；还没进第一行就是 -1。</summary>
    private static int LineIndexAt(IReadOnlyList<LyricLine> lines, double position)
    {
        var candidate = -1;
        var low = 0;
        var high = lines.Count - 1;

        while (low <= high)
        {
            var middle = (low + high) >> 1;

            if (lines[middle].Start <= position)
            {
                candidate = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return candidate;
    }

    private void Emit(LyricFrame frame) => Updated?.Invoke(frame);
}
