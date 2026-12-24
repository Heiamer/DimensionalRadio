using System.Collections.Concurrent;
using DimensionalRadio.Core.Media.Playback;
using DimensionalRadio.Core.Models;
using Windows.Media.Control;
using Windows.Storage.Streams;
using WindowsMediaController;

namespace DimensionalRadio.Core.Media;

/// <summary>
/// 系统媒体会话监听。
///
/// 底层使用 Dubya.WindowsMediaController 管理 SMTC 会话与事件订阅，
/// 这里只做三件事：挑出当前该看的会话、把属性读成自己的模型、把"可能有变化"通知出去。
/// 没有自己写 WinRT 封装。
///
/// 读会话必须容忍失败：播放器随时可能退出，COM 对象随时可能失效。
/// </summary>
public sealed class SmtcMediaMonitor : IDisposable
{
    private readonly MediaManager _manager = new();
    private readonly object _artworkLock = new();
    private readonly ConcurrentDictionary<string, (string Title, string Artist)> _metadataCache = new(StringComparer.OrdinalIgnoreCase);
    private byte[]? _lastArtworkBytes;
    private string _lastTrackKey = string.Empty;
    private CancellationTokenSource? _staleArtworkProbeCts;
    private string? _focusedSessionId;
    private string? _lockedSourceKey;
    private bool _started;
    private bool _disposed;

    /// <summary>是否过滤掉浏览器的 SMTC 会话（未提供 <see cref="SourceEnabledEvaluator"/> 时的兜底开关）。</summary>
    public bool IgnoreBrowserSessions { get; set; } = true;

    /// <summary>逐应用音源启用判定回调；由宿主按设置表注入，返回 false 表示忽略该会话。</summary>
    public Func<string, bool>? SourceEnabledEvaluator { get; set; }

    /// <summary>当前用户手动锁定的规范化音源键；null 表示自动选择（系统焦点优先）。</summary>
    public string? LockedSourceKey => Volatile.Read(ref _lockedSourceKey);

    /// <summary>会话开、关、切歌、播放状态变化都会触发。事件在 WinRT 线程上，订阅方自己封送。</summary>
    public event EventHandler? Changed;

    /// <summary>过滤条件变化时手动触发一次重新选会话。</summary>
    public void Refresh() => Raise();

    /// <summary>手动锁定到指定 SMTC 音源（传入原始 AUMID 或规范化键均可）；目标退出时自动解除锁定。</summary>
    public void LockSource(string? sourceIdOrKey)
    {
        var normalized = PlaybackSourceCatalog.NormalizeSourceKey(sourceIdOrKey);
        Volatile.Write(ref _lockedSourceKey, normalized.Length > 0 ? normalized : null);
        Raise();
    }

    /// <summary>解除手动锁定，回到系统焦点优先的自动选择策略。</summary>
    public void UnlockSource()
    {
        if (Interlocked.Exchange(ref _lockedSourceKey, null) is not null)
            Raise();
    }

    public void Start()
    {
        if (_started || _disposed) return;

        _manager.OnAnySessionOpened += OnSessionOpened;
        _manager.OnAnySessionClosed += OnSessionClosed;
        _manager.OnFocusedSessionChanged += OnFocusedSessionChanged;
        _manager.OnAnyMediaPropertyChanged += OnMediaPropertyChanged;
        _manager.OnAnyPlaybackStateChanged += OnPlaybackStateChanged;
        _manager.Start();
        _started = true;

        // MediaManager.Start 内部异步枚举已存在的 SMTC 会话，启动后补探两次确保正在播的歌立刻被认出来。
        _ = Task.Run(async () =>
        {
            await Task.Delay(350);
            Raise();
            await Task.Delay(900);
            Raise();
        });
    }

    /// <summary>系统里当前是否存在任何可用的 SMTC 会话（供运行时在冷启动未命中时补刷）。</summary>
    public bool HasAnySession() => _started && !_disposed && SelectSession() is not null;

    /// <summary>
    /// 只读时间轴，不解码封面、不读属性 —— 供界面定期校准进度用。
    ///
    /// 播放器报的时间轴才是真值，界面那边的插值只是补平滑。暂停、拖动、恢复播放这些动作
    /// 靠插值算不准，隔一两秒拿这个真值纠一次，漂移就不会累积。
    /// </summary>
    public (double Position, double Duration, DateTimeOffset ReportedAt)? ReadTimeline()
    {
        if (!_started || _disposed) return null;

        var control = SelectSession()?.ControlSession;
        if (control is null) return null;

        try
        {
            var timeline = control.GetTimelineProperties();
            var start = timeline.StartTime;
            var rawDuration = Math.Max(0, (timeline.EndTime - start).TotalSeconds);
            var rawPosition = Math.Max(0, (timeline.Position - start).TotalSeconds);
            var duration = PlaybackClock.SanitizeDuration(rawDuration, rawPosition);
            if (duration <= 0) return null;

            var position = Math.Clamp(rawPosition, 0, duration);
            return (position, duration, timeline.LastUpdatedTime);
        }
        catch
        {
            // 会话正在关闭之类的情况，这一轮拿不到就算了，下一轮再试。
            return null;
        }
    }

    /// <summary>向当前选中的 SMTC 会话发播控指令：播放/暂停、切歌或定位进度。</summary>
    public async Task<bool> TryPlayPauseAsync() => await SendAsync(c => c.TryTogglePlayPauseAsync().AsTask());

    public async Task<bool> TryPreviousAsync() => await SendAsync(c => c.TrySkipPreviousAsync().AsTask());

    public async Task<bool> TryNextAsync() => await SendAsync(c => c.TrySkipNextAsync().AsTask());

    public async Task<bool> TrySeekAsync(double seconds) => await SendAsync(c =>
    {
        var start = c.GetTimelineProperties().StartTime;
        var target = start + TimeSpan.FromSeconds(Math.Max(0, seconds));
        return c.TryChangePlaybackPositionAsync(target.Ticks).AsTask();
    });

    private async Task<bool> SendAsync(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action)
    {
        if (!_started || _disposed) return false;

        var control = SelectSession()?.ControlSession;
        if (control is null) return false;

        try
        {
            var ok = await action(control);
            if (ok) Raise();
            return ok;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>读取当前会话的快照。没有会话就返回 <see cref="PlaybackSnapshot.None"/>。</summary>
    public async Task<PlaybackSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!_started || _disposed) return PlaybackSnapshot.None;

        var session = SelectSession();
        var control = session?.ControlSession;
        if (session is null || control is null) return PlaybackSnapshot.None;

        try
        {
            var properties = await control.TryGetMediaPropertiesAsync();
            if (properties is null) return PlaybackSnapshot.None;

            var playback = control.GetPlaybackInfo();
            var timeline = control.GetTimelineProperties();
            var sourceId = control.SourceAppUserModelId ?? session.Id ?? string.Empty;
            var title = properties.Title ?? string.Empty;
            var artist = properties.Artist ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(session.Id))
                _metadataCache[session.Id] = (title, artist);
            var profile = PlaybackSourceCatalog.Resolve(sourceId, DescribeSource(sourceId));

            // 有的播放器把起点设成非零（直播、切片），位置要减掉起点才是"从头算起"。
            var start = timeline.StartTime;
            var duration = Math.Max(0, (timeline.EndTime - start).TotalSeconds);
            var position = Math.Max(0, (timeline.Position - start).TotalSeconds);

            // 位置超过时长说明播放器把时长报错了，按未知处理，别拿 0:19 去夹播放位置。
            duration = PlaybackClock.SanitizeDuration(duration, position);

            // 跳转能力由播放器自己报：三项全 false 的（QQ 音乐）根本吃不下改位置的请求。
            var capabilities = playback.Controls;
            var canSeek = capabilities.IsPlaybackPositionEnabled || capabilities.IsFastForwardEnabled || capabilities.IsRewindEnabled;
            var canSeekBackward = capabilities.IsPlaybackPositionEnabled || capabilities.IsRewindEnabled;
            LogCapabilities(sourceId, capabilities, canSeek, canSeekBackward);

            return new PlaybackSnapshot
            {
                HasSession = true,
                IsPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                Title = properties.Title ?? string.Empty,
                Artist = properties.Artist ?? string.Empty,
                Album = properties.AlbumTitle ?? string.Empty,
                SourceId = sourceId,
                SourceName = profile.DisplayName,
                Profile = profile,
                Artwork = await ReadArtworkAsync(sourceId, properties.Title, properties.Artist, properties.Thumbnail, cancellationToken),
                PositionSeconds = duration > 0 ? Math.Min(position, duration) : position,
                DurationSeconds = duration,
                CanSeek = canSeek,
                CanSeekBackward = canSeekBackward,
                TimelineUpdatedAt = timeline.LastUpdatedTime
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 播放器刚好退出、或 COM 对象已失效：当作没有会话，下一轮事件会重新读。
            return PlaybackSnapshot.None;
        }
    }

    private string? _capabilityLoggedSource;

    /// <summary>每个音源只记一次能力，排查"这条进度条为什么拖不动"直接看日志。</summary>
    private void LogCapabilities(string sourceId,
        GlobalSystemMediaTransportControlsSessionPlaybackControls capabilities, bool canSeek, bool canSeekBackward)
    {
        if (string.Equals(_capabilityLoggedSource, sourceId, StringComparison.OrdinalIgnoreCase)) return;

        _capabilityLoggedSource = sourceId;
        RadioLog.Info($"[音源能力] {sourceId} 位置={capabilities.IsPlaybackPositionEnabled} 前进={capabilities.IsFastForwardEnabled} " +
            $"后退={capabilities.IsRewindEnabled} → 可跳转={canSeek} 可回跳={canSeekBackward}");
    }

    /// <summary>
    /// 枚举当前系统中所有活跃 SMTC 会话（含已禁用的），用于音源切换器与音源管理列表。
    /// </summary>
    public IReadOnlyList<SmtcSessionSummary> GetActiveSessions()
    {
        if (!_started || _disposed) return [];
        var (entries, _) = BuildSessionSnapshot(updateLockState: false);
        return entries.Select(item => item.Summary).ToArray();
    }

    /// <summary>
    /// 异步枚举当前活跃 SMTC 会话，并为尚未缓存曲目标题的会话补读一次媒体属性。
    /// </summary>
    public async Task<IReadOnlyList<SmtcSessionSummary>> GetActiveSessionsAsync(CancellationToken cancellationToken = default)
    {
        if (!_started || _disposed) return [];

        foreach (var session in _manager.CurrentMediaSessions.Values.ToArray())
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (session.ControlSession is null || string.IsNullOrWhiteSpace(session.Id)) continue;
            if (_metadataCache.TryGetValue(session.Id, out var cached) && !string.IsNullOrWhiteSpace(cached.Title)) continue;

            try
            {
                var props = await session.ControlSession.TryGetMediaPropertiesAsync().AsTask(cancellationToken);
                if (props is not null)
                    _metadataCache[session.Id] = (props.Title ?? string.Empty, props.Artist ?? string.Empty);
            }
            catch
            {
                // 单个会话读取失败不影响枚举其余会话。
            }
        }

        return GetActiveSessions();
    }

    /// <summary>
    /// 按确定性优先级挑选当前生效会话：
    /// 用户锁定（且已启用）> 系统焦点且已启用正在播放 > 其他已启用正在播放 > 系统焦点且已启用暂停 > 其他已启用会话。
    /// 锁定目标退出或被禁用时自动解除锁定并回退。
    /// </summary>
    private MediaManager.MediaSession? SelectSession()
    {
        var (entries, selectedIndex) = BuildSessionSnapshot(updateLockState: true);
        return selectedIndex >= 0 ? entries[selectedIndex].Session : null;
    }

    private (List<(MediaManager.MediaSession Session, SmtcSessionSummary Summary)> Entries, int SelectedIndex)
        BuildSessionSnapshot(bool updateLockState)
    {
        var rawSessions = _manager.CurrentMediaSessions.Values
            .Where(session => session.ControlSession is not null)
            .ToArray();

        if (rawSessions.Length == 0)
        {
            if (updateLockState)
                Interlocked.Exchange(ref _lockedSourceKey, null);
            return ([], -1);
        }

        var focusedId = ResolveFocusedSessionId();
        var lockedKey = Volatile.Read(ref _lockedSourceKey);
        var entries = new List<(MediaManager.MediaSession Session, SmtcSessionSummary Summary)>(rawSessions.Length);

        foreach (var session in rawSessions)
        {
            var control = session.ControlSession;
            if (control is null) continue;

            string sourceId;
            bool isPlaying;
            try
            {
                sourceId = control.SourceAppUserModelId ?? session.Id ?? string.Empty;
                isPlaying = control.GetPlaybackInfo().PlaybackStatus ==
                            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            }
            catch
            {
                // 单个会话失效跳过，不影响其他会话。
                continue;
            }

            var sessionId = session.Id ?? sourceId;
            var sourceKey = PlaybackSourceCatalog.NormalizeSourceKey(sourceId);
            var profile = PlaybackSourceCatalog.Resolve(sourceId, DescribeSource(sourceId));
            var isFocused = !string.IsNullOrWhiteSpace(focusedId) &&
                            (string.Equals(sessionId, focusedId, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(sourceId, focusedId, StringComparison.OrdinalIgnoreCase));
            var isEnabled = IsSourceEnabled(sourceId);
            var isLocked = !string.IsNullOrWhiteSpace(lockedKey) &&
                           string.Equals(sourceKey, lockedKey, StringComparison.OrdinalIgnoreCase);

            _metadataCache.TryGetValue(sessionId, out var meta);

            entries.Add((session, new SmtcSessionSummary(
                SessionId: sessionId,
                SourceId: sourceId,
                SourceKey: sourceKey,
                DisplayName: profile.DisplayName,
                IsPlaying: isPlaying,
                Title: meta.Title ?? string.Empty,
                Artist: meta.Artist ?? string.Empty,
                IsFocused: isFocused,
                IsEnabled: isEnabled,
                IsLocked: isLocked,
                IsSelected: false)));
        }

        var summaries = entries.Select(item => item.Summary).ToArray();
        var outcome = SmtcSessionSelector.Select(summaries, lockedKey);

        if (outcome.ShouldClearLock && updateLockState)
            Interlocked.CompareExchange(ref _lockedSourceKey, null, lockedKey);

        if (outcome.SelectedIndex >= 0)
        {
            var chosen = entries[outcome.SelectedIndex];
            entries[outcome.SelectedIndex] = (chosen.Session, chosen.Summary with
            {
                IsSelected = true,
                IsLocked = !outcome.ShouldClearLock && chosen.Summary.IsLocked
            });
        }

        return (entries, outcome.SelectedIndex);
    }

    private string? ResolveFocusedSessionId()
    {
        var tracked = Volatile.Read(ref _focusedSessionId);
        if (!string.IsNullOrWhiteSpace(tracked)) return tracked;

        try
        {
            var focused = _manager.GetFocusedSession();
            return focused?.Id ?? focused?.ControlSession?.SourceAppUserModelId;
        }
        catch
        {
            return null;
        }
    }

    private bool IsSourceEnabled(string sourceId)
    {
        if (SourceEnabledEvaluator is { } evaluator)
            return evaluator(sourceId);

        return !IgnoreBrowserSessions || !PlaybackSourceCatalog.IsBrowserSource(sourceId);
    }

    private async Task<byte[]?> ReadArtworkAsync(
        string sourceId,
        string? title,
        string? artist,
        IRandomAccessStreamReference? thumbnail,
        CancellationToken cancellationToken)
    {
        var key = $"{sourceId}\u0001{title}\u0001{artist}";

        if (thumbnail is null)
        {
            lock (_artworkLock)
            {
                if (!string.Equals(key, _lastTrackKey, StringComparison.Ordinal))
                {
                    _lastTrackKey = key;
                    _lastArtworkBytes = null;
                    CancelStaleArtworkProbeLocked();
                }
            }
            return null;
        }

        // 每次事件都实时读 SMTC Thumbnail，绝不按歌名把首次读到的旧图锁死进缓存：
        // 网易云等播放器切歌瞬间会先改歌名再异步下载新封面，首次事件里的 Thumbnail 往往仍是上一首的封面。
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var winrtStream = await thumbnail.OpenReadAsync().AsTask(cancellationToken);
                using var netStream = winrtStream.AsStreamForRead();
                using var buffer = new MemoryStream(winrtStream.Size is > 0 and <= 16 * 1024 * 1024 ? (int)winrtStream.Size : 0);
                await netStream.CopyToAsync(buffer, cancellationToken);

                var bytes = buffer.ToArray();
                if (LooksLikeCompleteImage(bytes))
                {
                    return CommitArtworkBytes(key, bytes);
                }

                // 播放器刚切歌时封面可能还在落盘，半截流不采用，稍等重读。
                if (attempt < 2)
                {
                    await Task.Delay(attempt == 0 ? 180 : 320, cancellationToken);
                    continue;
                }

                return null;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                if (attempt < 2)
                {
                    try { await Task.Delay(attempt == 0 ? 180 : 320, cancellationToken); } catch { return null; }
                    continue;
                }
                // 封面读不到不是错误，界面显示占位图就行。
                return null;
            }
        }

        return null;
    }

    /// <summary>
    /// 对比新读到的封面字节与上一张封面：
    /// - 字节完全一致时复用旧引用（下游 ReferenceEquals 跳过重复解码）；若刚好换了新歌却仍读到上一首的图，
    ///   安排两次轻量延迟复探，防止播放器原地替换封面但不补发 MediaPropertiesChanged 事件；
    /// - 字节变化时立刻更新引用并取消复探。
    /// </summary>
    private byte[] CommitArtworkBytes(string key, byte[] bytes)
    {
        lock (_artworkLock)
        {
            var trackChanged = !string.Equals(key, _lastTrackKey, StringComparison.Ordinal);
            var sameAsLast = _lastArtworkBytes is { Length: > 0 } prev && bytes.AsSpan().SequenceEqual(prev);

            if (sameAsLast)
            {
                if (trackChanged)
                {
                    _lastTrackKey = key;
                    ScheduleStaleArtworkProbeLocked(key);
                }
                return _lastArtworkBytes!;
            }

            _lastTrackKey = key;
            _lastArtworkBytes = bytes;
            CancelStaleArtworkProbeLocked();
            return bytes;
        }
    }

    private void ScheduleStaleArtworkProbeLocked(string trackKey)
    {
        CancelStaleArtworkProbeLocked();
        var cts = new CancellationTokenSource();
        _staleArtworkProbeCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                int[] delaysMs = [450, 900];
                foreach (var delay in delaysMs)
                {
                    await Task.Delay(delay, token);
                    lock (_artworkLock)
                    {
                        if (token.IsCancellationRequested || !string.Equals(_lastTrackKey, trackKey, StringComparison.Ordinal))
                            return;
                    }
                    Raise();
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private void CancelStaleArtworkProbeLocked()
    {
        _staleArtworkProbeCts?.Cancel();
        _staleArtworkProbeCts?.Dispose();
        _staleArtworkProbeCts = null;
    }

    /// <summary>
    /// 粗检封面字节是否完整，拦住播放器写到一半的半截文件（常见于切歌瞬间，进了缓存就会整首歌都没图）。
    /// </summary>
    private static bool LooksLikeCompleteImage(byte[] bytes)
    {
        if (bytes.Length < 16) return false;

        // JPEG：FF D8 开头，末尾附近应有 EOI (FF D9)
        if (bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            var start = Math.Max(2, bytes.Length - 32);
            for (var i = bytes.Length - 2; i >= start; i--)
            {
                if (bytes[i] == 0xFF && bytes[i + 1] == 0xD9) return true;
            }
            return false;
        }

        // PNG：89 50 4E 47 开头，末尾附近应有 IEND 块
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            var start = Math.Max(8, bytes.Length - 20);
            for (var i = bytes.Length - 4; i >= start; i--)
            {
                if (bytes[i] == 0x49 && bytes[i + 1] == 0x45 && bytes[i + 2] == 0x4E && bytes[i + 3] == 0x44)
                    return true;
            }
            return false;
        }

        // WebP：RIFF <size> WEBP
        if (bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            var riffSize = BitConverter.ToUInt32(bytes, 4);
            return bytes.Length >= riffSize + 8;
        }

        // BMP：BM <fileSize>
        if (bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            var bmpSize = BitConverter.ToUInt32(bytes, 2);
            return bmpSize > 0 && bytes.Length >= bmpSize;
        }

        // GIF：GIF87a / GIF89a，末尾 0x3B
        if (bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
            return bytes[^1] == 0x3B;

        return true;
    }

    /// <summary>AUMID 形如 "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"，取包名部分当显示名。</summary>
    private static string DescribeSource(string sourceId) => PlaybackSourceCatalog.DescribeUnknown(sourceId);

    private void OnSessionOpened(MediaManager.MediaSession session) => Raise();

    private void OnSessionClosed(MediaManager.MediaSession session)
    {
        if (!string.IsNullOrWhiteSpace(session.Id))
        {
            _metadataCache.TryRemove(session.Id, out _);
            var focused = Volatile.Read(ref _focusedSessionId);
            if (string.Equals(focused, session.Id, StringComparison.OrdinalIgnoreCase))
                Interlocked.CompareExchange(ref _focusedSessionId, null, focused);
        }

        Raise();
    }

    private void OnFocusedSessionChanged(MediaManager.MediaSession? session)
    {
        var id = session?.Id;
        if (string.IsNullOrWhiteSpace(id))
        {
            try { id = session?.ControlSession?.SourceAppUserModelId; } catch { }
        }
        Volatile.Write(ref _focusedSessionId, string.IsNullOrWhiteSpace(id) ? null : id);
        Raise();
    }

    private void OnMediaPropertyChanged(
        MediaManager.MediaSession session,
        GlobalSystemMediaTransportControlsSessionMediaProperties properties)
    {
        if (!string.IsNullOrWhiteSpace(session.Id) && properties is not null)
            _metadataCache[session.Id] = (properties.Title ?? string.Empty, properties.Artist ?? string.Empty);
        Raise();
    }

    private void OnPlaybackStateChanged(
        MediaManager.MediaSession session,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo) => Raise();

    private void Raise()
    {
        if (!_disposed) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_started)
        {
            _manager.OnAnySessionOpened -= OnSessionOpened;
            _manager.OnAnySessionClosed -= OnSessionClosed;
            _manager.OnFocusedSessionChanged -= OnFocusedSessionChanged;
            _manager.OnAnyMediaPropertyChanged -= OnMediaPropertyChanged;
            _manager.OnAnyPlaybackStateChanged -= OnPlaybackStateChanged;
            _started = false;
        }

        lock (_artworkLock)
        {
            CancelStaleArtworkProbeLocked();
            _lastArtworkBytes = null;
        }
    }
}
