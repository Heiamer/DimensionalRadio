using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DimensionalRadio.App.Views;
using DimensionalRadio.Core;
using DimensionalRadio.Core.Media;
using DimensionalRadio.Core.Media.Comments;
using DimensionalRadio.Core.Media.Notes;
using DimensionalRadio.Core.Models;
using DimensionalRadio.Core.Storage;
using DimensionalRadio.Core.Wallpaper;
using DimensionalRadio.Plugins;
using Microsoft.Win32;

namespace DimensionalRadio.App.ViewModels;

/// <summary>
/// 正在播放：当前曲目的完整信息，外加手动纠正识别结果的入口。
/// 关联错了比没识别更难受，所以这一页必须能改。
/// </summary>
public partial class NowPlayingViewModel : ObservableObject, IRefreshable
{
    private readonly RadioRuntime _runtime;
    private readonly PluginHost _host;
    private readonly LyricsBoard _lyricsBoard;
    private readonly WallpaperCenterViewModel _wallpaperCenter;
    private byte[]? _lastArtworkBytes;
    private string _lastTrackKey = string.Empty;
    private int? _lastMatchedWorkId;

    // 歌词页下方的信息框有两路数据：网易云热评，和麻枝准相关曲目才有的「献给麻枝准先生的光玉」（优先展示）。
    private const int KeyWishBatchSize = 10;
    private string? _noteSongId;
    private CancellationTokenSource? _noteCts;
    private IReadOnlyList<NoteCardItem> _hotNoteItems = [];
    private CancellationTokenSource? _wishCts;
    private IReadOnlyList<NoteCardItem> _wishNoteItems = [];
    private bool _wishMatched;
    // 用户手动切过的来源，只对当前这首歌生效；切歌回到自动（光玉寄语优先）。
    private NoteOrigin? _noteManual;
    // 设置里的「正在播放显示热评」总开关；关掉后两路都不拉、框也不显示。
    private bool _noteEnabled;
    // 系统显示语言：光玉寄语按它选译文，对不上的外语原文会被清洗掉。
    private static readonly string SystemLanguage = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    /// <summary>只在程序集里创建，LyricsBoard 是 internal 的，构造也跟着 internal。</summary>
    internal NowPlayingViewModel(RadioRuntime runtime, PlaybackProgress progress, PluginHost host, LyricsBoard lyricsBoard, WallpaperCenterViewModel wallpaperCenter)
    {
        _runtime = runtime;
        _host = host;
        _lyricsBoard = lyricsBoard;
        _wallpaperCenter = wallpaperCenter;
        Progress = progress;
        _noteEnabled = runtime.Settings.NowPlayingShowHotComments;
        _runtime.SettingsChanged += OnSettingsChanged;
        _lyricsBoard.Updated += OnLyricFrameUpdated;
        _lyricsBoard.SourcesChanged += RefreshLyricSource;
        _lyricsBoard.TrackChanged += ResetNotes;
        _lyricsBoard.NetEaseSongChanged += RefreshNotes;
        _lyricsBoard.KeyWishChanged += RefreshWishNotes;
        RefreshLyricSource();
        RefreshNotes();
        RefreshWishNotes();
        HasLyricsPanelPlugin = CheckHasLyricsPanelPlugin();
    }

    /// <summary>切入/切出正在播放页时开关歌词板订阅需求。</summary>
    public void SetActive(bool active) => _lyricsBoard.SetPageWants(active);

    /// <summary>
    /// 开发者选项开着时，给「高清」角标准备一段封面参数：增强前后尺寸和专辑 ID，用来核对有没有拿对碟。
    /// 开关没开、或者当前封面没增强，返回 null，角标照旧弹默认那句话。
    /// </summary>
    public string? BuildCoverReport()
    {
        if (!_runtime.Settings.CoverDebugToast) return null;

        var playback = _runtime.State.Playback;
        if (!playback.CoverEnhanced) return null;

        var albumId = string.IsNullOrWhiteSpace(playback.CoverAlbumId) ? "—" : playback.CoverAlbumId;
        var source = DescribeCoverSource(playback.CoverUrl);
        return $"增强前 {ImageSize(playback.SourceArtwork)} → 增强后 {ImageSize(playback.Artwork)} · {source} · 专辑 {albumId}";
    }

    private static string DescribeCoverSource(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "其他";
        if (url.Contains("y.gtimg.cn", StringComparison.OrdinalIgnoreCase)) return "QQ 音乐";
        if (url.Contains("music.126.net", StringComparison.OrdinalIgnoreCase)) return "网易云";
        if (url.Contains("kugou.com", StringComparison.OrdinalIgnoreCase)) return "酷狗";
        if (url.Contains("mzstatic.com", StringComparison.OrdinalIgnoreCase)) return "Apple Music";
        if (url.Contains("byteimg.com", StringComparison.OrdinalIgnoreCase) ||
            url.Contains("douyinpic.com", StringComparison.OrdinalIgnoreCase) ||
            url.Contains("qishui", StringComparison.OrdinalIgnoreCase)) return "汽水音乐";
        return "其他";
    }

    /// <summary>只读图片头拿像素尺寸，不把整张图解出来。</summary>
    private static string ImageSize(byte[]? bytes)
    {
        if (bytes is not { Length: > 0 }) return "—";

        try
        {
            using var stream = new MemoryStream(bytes);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            return $"{frame.PixelWidth}×{frame.PixelHeight}";
        }
        catch (Exception)
        {
            return "—";
        }
    }

    /// <summary>读取当前音频频谱能量（复用宿主共享 WASAPI+FFT 引擎）。</summary>
    internal bool ReadAudioSpectrum(Span<float> destination) => _host.ReadAudioSpectrum(destination);

    /// <summary>正在播放页底部频谱是否跟随当前歌曲封面主色。</summary>
    internal bool SpectrumFollowsCover => _runtime.Settings.NowPlayingSpectrumFollowCover;

    /// <summary>提取当前封面主强调色，供页面底部的沉浸式面积频谱跟随配色。</summary>
    internal Color? GetCoverAccentColor()
    {
        var hex = CoverAccentExtractor.ExtractHex(_runtime.State.Playback.Artwork);
        if (string.IsNullOrWhiteSpace(hex)) return null;

        try
        {
            return ColorConverter.ConvertFromString(hex) is Color color ? color : null;
        }
        catch
        {
            return null;
        }
    }

    private void OnLyricFrameUpdated(LyricFrame frame)
    {
        // 没有安装任何歌词插件时，正在播放页静默不显示歌词区，不弹提示文案。
        var hasLyricsPlugin = _host.LyricsPlugins.Count > 0;
        var line1 = hasLyricsPlugin && frame.Playing ? frame.Text : string.Empty;
        var line2 = hasLyricsPlugin && frame.Playing
            ? (!string.IsNullOrWhiteSpace(frame.Translation) ? frame.Translation : frame.Romanization ?? string.Empty)
            : string.Empty;

        if (LyricLine1 != line1)
        {
            LyricLine1 = line1;
            HasLyricLine = !string.IsNullOrWhiteSpace(line1);
        }

        if (LyricLine2 != line2)
        {
            LyricLine2 = line2;
            HasLyricLine2 = !string.IsNullOrWhiteSpace(line2);
        }

        PanelFrameUpdated?.Invoke(_lyricsBoard.CurrentPanelFrame);
    }

    /// <summary>和底部条共用同一个进度对象，两处显示不会打架。</summary>
    public PlaybackProgress Progress { get; }

    /// <summary>正在播放页点进度条：把目标秒数交给当前播放器。</summary>
    public Task<bool> SeekToAsync(double seconds) => _runtime.TrySeekAsync(seconds);

    public event EventHandler<int>? LibraryRequested;
    public event EventHandler<string>? OpenLyricsSettingsRequested;
    public event EventHandler? InstallOnlineLyricsRequested;
    public event EventHandler? InstallLyricsPanelRequested;
    internal event Action<LyricsPanelFrame?>? PanelFrameUpdated;

    [ObservableProperty] private ImageSource? _cover;
    [ObservableProperty] private bool _hasCover;
    [ObservableProperty] private bool _coverEnhanced;

    [ObservableProperty] private string _title = "没有正在播放的音乐";
    [ObservableProperty] private string _artist = string.Empty;
    [ObservableProperty] private string _album = string.Empty;
    [ObservableProperty] private string _sourceName = string.Empty;
    [ObservableProperty] private bool _isSourceLocked;
    [ObservableProperty] private string _sourceTooltip = "点击切换或锁定音源";
    [ObservableProperty] private string _playbackText = "无媒体";
    [ObservableProperty] private bool _hasSession;
    [ObservableProperty] private bool _isPlaying;

    [ObservableProperty] private string _workName = "未识别";
    [ObservableProperty] private bool _hasMatchedWork;
    [ObservableProperty] private string _matchText = "未识别";
    [ObservableProperty] private string _confidenceText = string.Empty;

    [ObservableProperty] private string _sceneName = "无";
    [ObservableProperty] private bool _hasCurrentWallpaperProperties;
    [ObservableProperty] private string _suggestedScene = string.Empty;
    [ObservableProperty] private string _decisionReason = string.Empty;

    private List<Work> _allWorks = [];
    [ObservableProperty] private string _workSearchQuery = string.Empty;
    [ObservableProperty] private ObservableCollection<Work> _works = [];
    [ObservableProperty] private Work? _selectedWork;
    [ObservableProperty] private ObservableCollection<Scene> _workScenes = [];
    [ObservableProperty] private Scene? _selectedScene;
    [ObservableProperty] private bool _hasWorkScenes;

    partial void OnWorkSearchQueryChanged(string value) => ApplyWorkFilter();

    partial void OnSelectedWorkChanged(Work? value) => RefreshWorkScenes(value);

    [ObservableProperty] private bool _hasLyricsImporter;
    [ObservableProperty] private string _lyricSourceLabel = "歌词源：自动";
    [ObservableProperty] private bool _hasLyricSources;
    [ObservableProperty] private bool _isLyricsView;
    [ObservableProperty] private bool _hasLyricsPanelPlugin;

    /// <summary>歌词页下方信息框的来源标识；当前显示的是哪一路（光玉寄语或网易云热评）。</summary>
    [ObservableProperty] private NoteCardSource _noteSource = NoteCardSources.NetEaseHot;

    /// <summary>歌词页下方信息框的条目，整批替换；空列表时框自动收起。</summary>
    [ObservableProperty] private IReadOnlyList<NoteCardItem> _noteItems = [];

    public bool IsWorkbenchView => !IsLyricsView;
    public bool ShowLyricsModeSource => IsLyricsView && HasLyricSources;

    partial void OnIsLyricsViewChanged(bool value)
    {
        OnPropertyChanged(nameof(IsWorkbenchView));
        OnPropertyChanged(nameof(ShowLyricsModeSource));
    }

    [ObservableProperty] private string _lyricLine1 = string.Empty;
    [ObservableProperty] private string _lyricLine2 = string.Empty;
    [ObservableProperty] private bool _hasLyricLine;
    [ObservableProperty] private bool _hasLyricLine2;

    internal LyricsPanelFrame? CurrentPanelFrame => _lyricsBoard.CurrentPanelFrame;

    internal ILyricsShowPanel? CreateLyricsPanel()
    {
        var plugin = _host.Loaded
            .OfType<IShowPanelPlugin>()
            .FirstOrDefault(p => string.Equals(p.Id, "lyrics-panel", StringComparison.OrdinalIgnoreCase));
        if (plugin is null) return null;

        try
        {
            return plugin.CreateShowPanel() as ILyricsShowPanel;
        }
        catch (Exception ex)
        {
            if (!_host.ReportPluginException(plugin, ex, "创建内嵌歌词面板"))
                RadioLog.Warn("[正在播放] 创建嵌入式歌词面板失败", ex);
            return null;
        }
    }

    private bool CheckHasLyricsPanelPlugin() =>
        _host.Loaded.OfType<IShowPanelPlugin>()
            .Any(p => string.Equals(p.Id, "lyrics-panel", StringComparison.OrdinalIgnoreCase));

    [RelayCommand]
    private void ShowWorkbenchView() => IsLyricsView = false;

    [RelayCommand]
    private void ShowLyricsView() => IsLyricsView = true;

    [RelayCommand]
    private void OpenLyricsPanelStore() => InstallLyricsPanelRequested?.Invoke(this, EventArgs.Empty);

    internal void OpenLyricsSettingsOrStore() => AutoMatchLyrics();

    internal void PopulateLyricSourceMenu(ItemCollection items) => _lyricsBoard.PopulateSourceMenu(items);

    internal Task<IReadOnlyList<SmtcSessionSummary>> GetActiveSmtcSessionsAsync() =>
        _runtime.GetActiveSmtcSessionsAsync();

    internal void PopulateSmtcSourceMenu(ItemCollection items, IReadOnlyList<SmtcSessionSummary> sessions)
    {
        var lockedKey = _runtime.LockedSmtcSourceKey;
        var isLocked = !string.IsNullOrWhiteSpace(lockedKey);

        var autoItem = new MenuItem
        {
            Header = "自动选择（焦点优先）",
            IsChecked = !isLocked
        };
        autoItem.Click += (_, _) =>
        {
            _runtime.UnlockSmtcSource();
            RefreshSourceLockState();
            ShowFeedback("已恢复自动选择音源");
        };
        items.Add(autoItem);
        items.Add(new Separator());

        if (sessions.Count == 0)
        {
            items.Add(new MenuItem { Header = "当前无活跃媒体会话", IsEnabled = false });
        }
        else
        {
            foreach (var session in sessions)
            {
                var status = session.IsPlaying ? "播放中" : "已暂停";
                var title = string.IsNullOrWhiteSpace(session.Title)
                    ? string.Empty
                    : session.Title.Length > 24 ? $" · {session.Title[..24]}…" : $" · {session.Title}";
                var tags = new List<string>(2);
                if (session.IsFocused) tags.Add("焦点");
                if (!session.IsEnabled) tags.Add("已屏蔽");
                var suffix = tags.Count > 0 ? $"（{string.Join(" / ", tags)}）" : string.Empty;

                var item = new MenuItem
                {
                    Header = $"{session.DisplayName} · {status}{title}{suffix}",
                    IsChecked = session.IsSelected
                };
                var captured = session;
                item.Click += (_, _) =>
                {
                    _runtime.LockSmtcSource(captured.SourceId, captured.DisplayName);
                    RefreshSourceLockState();
                    ShowFeedback($"已锁定音源「{captured.DisplayName}」");
                };
                items.Add(item);
            }
        }

        var playback = _runtime.State.Playback;
        if (playback.HasSession && !string.IsNullOrWhiteSpace(playback.SourceId))
        {
            items.Add(new Separator());
            var currentSourceId = playback.SourceId;
            var currentSourceName = string.IsNullOrWhiteSpace(playback.SourceName) ? SourceName : playback.SourceName;

            var lockItem = new MenuItem
            {
                Header = isLocked ? "解除音源锁定" : $"锁定当前音源（{currentSourceName}）"
            };
            lockItem.Click += (_, _) =>
            {
                if (isLocked)
                {
                    _runtime.UnlockSmtcSource();
                    ShowFeedback("已解除音源锁定");
                }
                else
                {
                    _runtime.LockSmtcSource(currentSourceId, currentSourceName);
                    ShowFeedback($"已锁定音源「{currentSourceName}」");
                }
                RefreshSourceLockState();
            };
            items.Add(lockItem);

            var disableItem = new MenuItem { Header = $"屏蔽当前音源（{currentSourceName}）" };
            disableItem.Click += (_, _) =>
            {
                _runtime.SetSmtcSourceEnabled(currentSourceId, currentSourceName, enabled: false);
                RefreshSourceLockState();
                ShowFeedback($"已屏蔽音源「{currentSourceName}」");
            };
            items.Add(disableItem);
        }
    }

    private void RefreshSourceLockState()
    {
        IsSourceLocked = !string.IsNullOrWhiteSpace(_runtime.LockedSmtcSourceKey);
        SourceTooltip = IsSourceLocked
            ? $"已锁定音源：{SourceName}（点击切换或解除锁定）"
            : "点击切换或锁定音源";
    }

    private void RefreshLyricSource()
    {
        HasLyricSources = _host.LyricsPlugins.Count > 0;
        OnPropertyChanged(nameof(ShowLyricsModeSource));
        if (!HasLyricSources)
            LyricSourceLabel = "安装歌词扩展";
        else if (!string.IsNullOrWhiteSpace(_lyricsBoard.ActiveSource))
            LyricSourceLabel = $"歌词源：{_lyricsBoard.ActiveSource}";
        else if (!string.IsNullOrWhiteSpace(_lyricsBoard.CurrentSource))
            LyricSourceLabel = $"歌词源：自动（{_lyricsBoard.CurrentSource}）";
        else
            LyricSourceLabel = "歌词源：自动";
    }

    /// <summary>设置页改了「正在播放显示热评」：关掉就撤掉请求和数据收框，打开再按当前曲目重新拉。</summary>
    private void OnSettingsChanged(object? sender, RadioSettings settings) =>
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            var enabled = settings.NowPlayingShowHotComments;
            if (enabled == _noteEnabled) return;

            _noteEnabled = enabled;
            _noteSongId = null;
            CancelHotNotes();
            CancelWishNotes();
            _wishMatched = false;
            _hotNoteItems = [];
            _wishNoteItems = [];
            _noteManual = null;
            ApplyNoteDisplay();

            if (!enabled) return;
            RefreshNotes();
            RefreshWishNotes();
        });

    /// <summary>切歌了：两路数据一起清掉，手动选过的来源也回到自动。</summary>
    private void ResetNotes()
    {
        _noteSongId = null;
        CancelHotNotes();
        CancelWishNotes();
        _wishMatched = false;
        _hotNoteItems = [];
        _wishNoteItems = [];
        _noteManual = null;
        ApplyNoteDisplay();
    }

    /// <summary>当前曲目的网易云 ID 变了：撤掉旧热评，按新 ID 重新拉；显示哪一路交给统一裁决。</summary>
    private void RefreshNotes()
    {
        if (!_noteEnabled) return;

        var songId = _lyricsBoard.NetEaseSongId;
        if (string.Equals(songId, _noteSongId, StringComparison.Ordinal)) return;

        _noteSongId = songId;
        CancelHotNotes();

        // 切歌先把上一首的摘掉，新歌的回来再上，别挂着别人的评论。
        if (_hotNoteItems.Count > 0) _hotNoteItems = [];
        ApplyNoteDisplay();

        if (string.IsNullOrWhiteSpace(songId)) return;

        var cts = new CancellationTokenSource();
        _noteCts = cts;
        _ = LoadHotNotesAsync(songId, cts);
    }

    private async Task LoadHotNotesAsync(string songId, CancellationTokenSource cts)
    {
        try
        {
            var comments = await _runtime.NetEaseComments.GetHotAsync(songId, cts.Token);
            if (cts.IsCancellationRequested || !string.Equals(_noteSongId, songId, StringComparison.Ordinal)) return;

            _hotNoteItems = comments
                .Select(comment => new NoteCardItem(CompactComment(comment.Content), CommentByline(comment), comment.Content))
                .ToArray();
            ApplyNoteDisplay();
            RadioLog.Info($"[网易云热评] {songId} 拿到 {comments.Count} 条热评");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            RadioLog.Warn($"[网易云热评] {songId} 加载失败", exception);
        }
    }

    /// <summary>当前曲目是不是麻枝准相关的变了：命中就拉一批光玉寄语，不命中撤掉。</summary>
    private void RefreshWishNotes()
    {
        if (!_noteEnabled) return;

        var matched = _lyricsBoard.KeyWishMatched;
        if (matched == _wishMatched) return;

        _wishMatched = matched;
        CancelWishNotes();
        if (_wishNoteItems.Count > 0) _wishNoteItems = [];
        ApplyNoteDisplay();

        if (!matched) return;

        var cts = new CancellationTokenSource();
        _wishCts = cts;
        _ = LoadWishNotesAsync(cts);
    }

    private async Task LoadWishNotesAsync(CancellationTokenSource cts)
    {
        try
        {
            // 接口每次随机给一批，本地轮换展示，省得每 15 秒都去敲一次接口，也不会永远只看到最新那几条。
            var wishes = await _runtime.KeyWishes.GetRandomAsync(KeyWishBatchSize, cts.Token);
            if (cts.IsCancellationRequested) return;

            // 按系统语言选译文；既没有对应译文、原文又不是系统语言的条目直接清洗掉不展示。
            _wishNoteItems = wishes
                .Select(wish => (Wish: wish, Text: KeyWishText.Pick(wish, SystemLanguage)))
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Text))
                .Select(pair => ToWishNote(pair.Wish, pair.Text!))
                .ToArray();
            ApplyNoteDisplay();
            RadioLog.Info($"[光玉寄语] 拿到 {wishes.Count} 条，保留 {_wishNoteItems.Count} 条（{SystemLanguage}）");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            RadioLog.Warn("[光玉寄语] 加载失败", exception);
        }
    }

    /// <summary>
    /// 裁决框里现在显示哪一路：用户手动切过就听用户的（那一路有内容才算），
    /// 否则光玉寄语优先，其次网易云热评；两路都没内容就收起。
    /// </summary>
    private void ApplyNoteDisplay()
    {
        var origin = _noteEnabled ? ChooseNoteOrigin() : null;
        switch (origin)
        {
            case NoteOrigin.KeyWish:
                NoteSource = NoteCardSources.KeyMemorial;
                NoteItems = _wishNoteItems;
                break;
            case NoteOrigin.NetEaseHot:
                NoteSource = NoteCardSources.NetEaseHot;
                NoteItems = _hotNoteItems;
                break;
            default:
                NoteSource = NoteCardSources.NetEaseHot;
                NoteItems = [];
                break;
        }

        SwitchNoteSourceCommand.NotifyCanExecuteChanged();
    }

    private NoteOrigin? ChooseNoteOrigin()
    {
        var hasWish = _wishNoteItems.Count > 0;
        var hasHot = _hotNoteItems.Count > 0;

        if (_noteManual == NoteOrigin.KeyWish && hasWish) return NoteOrigin.KeyWish;
        if (_noteManual == NoteOrigin.NetEaseHot && hasHot) return NoteOrigin.NetEaseHot;
        if (hasWish) return NoteOrigin.KeyWish;
        return hasHot ? NoteOrigin.NetEaseHot : null;
    }

    /// <summary>两路都有内容时框上才出现来源切换。</summary>
    private bool CanSwitchNoteSource() => _wishNoteItems.Count > 0 && _hotNoteItems.Count > 0;

    [RelayCommand(CanExecute = nameof(CanSwitchNoteSource))]
    private void SwitchNoteSource()
    {
        var current = ChooseNoteOrigin() ?? NoteOrigin.NetEaseHot;
        _noteManual = current == NoteOrigin.KeyWish ? NoteOrigin.NetEaseHot : NoteOrigin.KeyWish;
        ApplyNoteDisplay();
    }

    private void CancelHotNotes()
    {
        _noteCts?.Cancel();
        _noteCts?.Dispose();
        _noteCts = null;
    }

    private void CancelWishNotes()
    {
        _wishCts?.Cancel();
        _wishCts?.Dispose();
        _wishCts = null;
    }

    /// <summary>把一条按系统语言清洗过文本的留言转成框里的一条；弹层保留原文的换行格式。</summary>
    private static NoteCardItem ToWishNote(KeyWishItem wish, string text)
    {
        var byline = string.Join(" · ", new[] { wish.Author, wish.Language }.Where(value => !string.IsNullOrWhiteSpace(value)));
        return new NoteCardItem(CompactComment(text), byline, text);
    }

    /// <summary>评论里的换行和连续空白折成一个空格，框里按自然换行排。</summary>
    private static string CompactComment(string content) =>
        string.Join(' ', content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>署名行：昵称 · 82.3万赞。</summary>
    private static string CommentByline(NetEaseHotComment comment)
    {
        var likes = comment.Likes switch
        {
            >= 100_000_000 => $"{FormatLikes(comment.Likes / 100_000_000.0)}亿赞",
            >= 10_000 => $"{FormatLikes(comment.Likes / 10_000.0)}万赞",
            _ => $"{Math.Max(0, comment.Likes)}赞"
        };

        return string.IsNullOrWhiteSpace(comment.Author) ? likes : $"{comment.Author} · {likes}";
    }

    private static string FormatLikes(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    [RelayCommand]
    private void AutoMatchLyrics()
    {
        var onlineLyrics = _host.Loaded
            .OfType<ILyricsPlugin>()
            .FirstOrDefault(p => string.Equals(p.Id, "lyrics", StringComparison.OrdinalIgnoreCase))
            ?? _host.Loaded.OfType<ILyricsPlugin>()
                .FirstOrDefault(p => !string.Equals(p.Id, "local-lyrics", StringComparison.OrdinalIgnoreCase));

        if (onlineLyrics is not null)
            OpenLyricsSettingsRequested?.Invoke(this, onlineLyrics.Id);
        else
            InstallOnlineLyricsRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private Task PlayPauseAsync() => _runtime.TryPlayPauseAsync();

    [RelayCommand]
    private Task PreviousTrackAsync() => _runtime.TryPreviousAsync();

    [RelayCommand]
    private Task NextTrackAsync() => _runtime.TryNextAsync();

    [RelayCommand]
    private void LinkWork()
    {
        if (_runtime.State.TrackId is null)
        {
            ShowFeedback("当前没有可关联的歌曲");
            return;
        }

        if (SelectedWork is null)
        {
            ShowFeedback("先在下拉里选一个作品");
            return;
        }

        _runtime.LinkCurrentTrackToWork(SelectedWork.Id);
        ShowFeedback($"已关联到「{SelectedWork.Name}」");
    }

    [RelayCommand]
    private void UnlinkWork()
    {
        if (_runtime.State.TrackId is null) return;

        _runtime.UnlinkCurrentTrack();
        ShowFeedback("已解除关联");
    }

    [RelayCommand]
    private async Task ApplySelectedSceneAsync()
    {
        if (SelectedScene is null)
        {
            ShowFeedback("先在下拉里选一个场景");
            return;
        }

        var error = await _runtime.ApplySceneAsync(SelectedScene.Id);
        ShowFeedback(error is null ? $"已切换到场景「{SelectedScene.Name}」" : error);
    }

    [RelayCommand]
    private void OpenCurrentWallpaperProperties()
    {
        var scene = _runtime.State.CurrentScene;
        if (scene is null || !HasCurrentWallpaperProperties) return;
        WallpaperPropertiesWindow.Show(Application.Current.MainWindow, _runtime, scene.ResourcePath);
    }

    [RelayCommand]
    private void OpenLibrary()
    {
        if (_runtime.State.Match.Work is { } work) LibraryRequested?.Invoke(this, work.Id);
    }

    /// <summary>设置壁纸：弹出二选一通道（B 站视频源 / 壁纸中心），选完直接挂到当前这首歌上。</summary>
    [RelayCommand]
    private async Task AssignWallpaperAsync()
    {
        if (_runtime.State.TrackId is null)
        {
            ShowFeedback("先播放一首歌，再配壁纸");
            return;
        }

        var owner = Application.Current.MainWindow;
        var hasVideoSource = _host.VideoSources.Count > 0;
        var choiceWindow = new VideoSourceChoiceWindow(hasVideoSource);
        if (owner is not null) choiceWindow.Owner = owner;
        else choiceWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        if (choiceWindow.ShowDialog() != true) return;

        if (choiceWindow.Choice == VideoSourceChoice.WallpaperCenter)
        {
            var picker = new WallpaperPickerWindow(_runtime, _host, _wallpaperCenter);
            if (owner is not null) picker.Owner = owner;
            else picker.WindowStartupLocation = WindowStartupLocation.CenterScreen;

            if (picker.ShowDialog() == true && !string.IsNullOrEmpty(picker.SelectedPath))
            {
                var (type, resolvedPath, _) = WallpaperSource.ResolveSelection(picker.SelectedPath);
                if (type == SceneResourceType.Video && !MpvLibrary.IsAvailable())
                {
                    ShowFeedback("视频引擎缺失，请重新安装次元电台。");
                    return;
                }
                await AssignAsync(resolvedPath, type);
            }
            return;
        }

        if (choiceWindow.Choice != VideoSourceChoice.Bili) return;

        var source = _host.VideoSources.FirstOrDefault();
        if (source is null)
        {
            ShowFeedback("没有视频源插件，去扩展中心装一个");
            return;
        }

        if (!MpvLibrary.IsAvailable())
        {
            ShowFeedback("视频引擎缺失，请重新安装次元电台。");
            return;
        }

        var window = new BiliVideoPickerWindow(source, MpvLibrary.ResolvePath(), _runtime,
            nowPlayingTitle: _runtime.State.Playback.Title);
        if (owner is not null) window.Owner = owner;

        if (window.ShowDialog() == true && !string.IsNullOrEmpty(window.SelectedPath))
            await AssignAsync(window.SelectedPath, SceneResourceType.Video);
    }

    private async Task AssignAsync(string path, SceneResourceType type)
    {
        try
        {
            var workName = await _runtime.AssignWallpaperToCurrentTrackAsync(path, type);
            ShowFeedback($"已配到「{workName}」");
        }
        catch (Exception exception)
        {
            ShowFeedback(exception.Message);
        }
    }

    /// <summary>
    /// 导入字幕文件当歌词：文件类型按插件声明拼，解析结果交给桌面歌词，
    /// 来源是啥主程序不管。没有认领扩展名的插件时按钮根本不出现。
    /// </summary>
    [RelayCommand]
    private async Task ImportSubtitleAsync()
    {
        var extensions = _host.LyricsImporters
            .SelectMany(plugin => plugin.Extensions)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (extensions.Count == 0)
        {
            ShowFeedback("没有插件能解析字幕文件");
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "选一个字幕文件",
            Filter = $"字幕文件|{string.Join(';', extensions)}|所有文件|*.*"
        };

        if (dialog.ShowDialog() != true) return;

        ShowFeedback(await _lyricsBoard.ImportAsync(dialog.FileName));
    }

    public void Refresh()
    {
        _allWorks = _runtime.Library.GetWorks().ToList();
        ApplyWorkFilter();

        // 切到这一页时状态可能早就定了，没有新的状态事件，得自己把下拉同步一次。
        SyncSelectedWork(_runtime.State.Match.Work);

        // 插件装卸过后有没有字幕导入跟着变，按钮只在有插件认领时出现。
        HasLyricsImporter = _host.LyricsImporters.Any();
        HasLyricsPanelPlugin = CheckHasLyricsPanelPlugin();
        RefreshLyricSource();
        RefreshNotes();

        if (_host.LyricsPlugins.Count == 0)
        {
            LyricLine1 = string.Empty;
            LyricLine2 = string.Empty;
            HasLyricLine = false;
            HasLyricLine2 = false;
        }
    }

    private void ApplyWorkFilter()
    {
        var keyword = WorkSearchQuery.Trim();
        var filtered = string.IsNullOrEmpty(keyword)
            ? _allWorks
            : _allWorks.Where(w =>
                w.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (w.Aliases?.Any(a => a.Contains(keyword, StringComparison.OrdinalIgnoreCase)) ?? false))
                .ToList();

        var previousId = SelectedWork?.Id;
        Works = new ObservableCollection<Work>(filtered);

        if (previousId is not null)
        {
            var keep = Works.FirstOrDefault(w => w.Id == previousId);
            if (keep is not null)
            {
                SelectedWork = keep;
                return;
            }
        }

        // 输入搜索词后自动选中第一条匹配作品，顺手把它的场景也拉出来。
        SelectedWork = string.IsNullOrEmpty(keyword) ? null : Works.FirstOrDefault();
    }

    private void RefreshWorkScenes(Work? work)
    {
        if (work is null)
        {
            WorkScenes = [];
            SelectedScene = null;
            HasWorkScenes = false;
            return;
        }

        var scenes = _runtime.Library.GetScenes(work.Id);
        WorkScenes = new ObservableCollection<Scene>(scenes);
        HasWorkScenes = scenes.Count > 0;

        var currentSceneId = _runtime.State.CurrentScene?.Id;
        SelectedScene = scenes.FirstOrDefault(s => s.Id == currentSceneId)
            ?? scenes.FirstOrDefault(s => s.IsDefault)
            ?? scenes.FirstOrDefault();
    }

    public void ApplyState(RadioState state)
    {        var playback = state.Playback;

        Title = playback.HasSession && !string.IsNullOrWhiteSpace(playback.Title)
            ? playback.Title
            : "没有正在播放的音乐";
        Artist = string.IsNullOrWhiteSpace(playback.Artist) ? "—" : playback.Artist;
        Album = string.IsNullOrWhiteSpace(playback.Album) ? "—" : playback.Album;
        SourceName = string.IsNullOrWhiteSpace(playback.SourceName) ? "—" : playback.SourceName;
        RefreshSourceLockState();
        var playing = playback.HasSession && playback.IsPlaying;
        HasSession = playback.HasSession;
        IsPlaying = playing;
        PlaybackText = !playback.HasSession ? "无媒体" : playing ? "播放中" : "已暂停";

        // 封面字节没变就不重建 BitmapImage，避免普通状态刷新重复触发淡入动画。
        if (!ReferenceEquals(_lastArtworkBytes, playback.Artwork))
        {
            _lastArtworkBytes = playback.Artwork;
            // 封面舞台 316px、背景虚化 640px，统一按 640 解码。
            Cover = ArtworkImage.Create(playback.Artwork, 640);
            HasCover = Cover is not null;
        }

        CoverEnhanced = playback.CoverEnhanced;

        HasMatchedWork = state.Match.Work is not null;
        WorkName = state.Match.Work?.Name ?? "未识别";
        MatchText = state.Match.Kind switch
        {
            MatchKind.Manual => "手动关联",
            MatchKind.Exact => "曲库命中",
            MatchKind.Alias => "别名命中",
            _ => "未识别"
        };
        ConfidenceText = state.Match.Matched ? $"{state.Match.Confidence:P0}" : "—";

        SceneName = state.CurrentScene is null ? "未应用" : $"{state.CurrentScene.WorkName} / {state.CurrentScene.Name}";
        HasCurrentWallpaperProperties = CheckCurrentWallpaperProperties(state.CurrentScene);
        SuggestedScene = state.SuggestedScene is null || state.SuggestedScene.Id == state.CurrentScene?.Id
            ? "—"
            : state.SuggestedScene.Name;
        DecisionReason = state.DecisionReason;

        var trackKey = $"{playback.Title}\u001F{playback.Artist}";
        var trackChanged = !string.Equals(trackKey, _lastTrackKey, StringComparison.Ordinal);
        if (trackChanged)
        {
            _lastTrackKey = trackKey;
        }

        var matchedWorkId = state.Match.Work?.Id;
        var matchChanged = matchedWorkId != _lastMatchedWorkId;
        _lastMatchedWorkId = matchedWorkId;

        if (trackChanged || matchChanged)
            SyncSelectedWork(state.Match.Work);
    }

    private string? _lastPropertyScenePath;
    private bool _lastPropertySceneSupported;

    private bool CheckCurrentWallpaperProperties(Scene? scene)
    {
        if (scene is null || scene.ResourceType != SceneResourceType.Web || !File.Exists(scene.ResourcePath))
        {
            _lastPropertyScenePath = null;
            _lastPropertySceneSupported = false;
            return false;
        }

        if (string.Equals(_lastPropertyScenePath, scene.ResourcePath, StringComparison.OrdinalIgnoreCase))
            return _lastPropertySceneSupported;

        _lastPropertyScenePath = scene.ResourcePath;
        _lastPropertySceneSupported = WeWebProject.TryLoad(scene.ResourcePath)?.HasEditableProperties == true;
        return _lastPropertySceneSupported;
    }

    /// <summary>切歌或识别结果变化时同步下拉框：命中就切过去，未识别则清空，绝不残留上一首歌的作品。</summary>
    private void SyncSelectedWork(Work? work)
    {
        if (work is null)
        {
            SelectedWork = null;
            return;
        }

        var found = Works.FirstOrDefault(item => item.Id == work.Id);
        if (found is null)
        {
            _allWorks = _runtime.Library.GetWorks().ToList();
            if (!string.IsNullOrWhiteSpace(WorkSearchQuery))
                WorkSearchQuery = string.Empty;
            else
                ApplyWorkFilter();
            found = Works.FirstOrDefault(item => item.Id == work.Id);
        }

        SelectedWork = found;
        RefreshWorkScenes(found);
    }

    private static void ShowFeedback(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        Application.Current?.Dispatcher.InvokeAsync(() =>
            (Application.Current.MainWindow as MainWindow)?.ShowToast(message));
    }
}
