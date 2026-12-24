namespace DimensionalRadio.Core.Media.Playback;

/// <summary>时间轴由谁提供。SMTC 是默认通道，内存补充和 Apple 时钟只给少数客户端用。</summary>
public enum PlaybackTimelineKind
{
    Smtc,
    MemorySupplement,
    AppleMusicClock
}

/// <summary>
/// 一个播放器来源的稳定能力描述。宿主、播放器唤起、歌词源都从这里取名字和特征，
/// 不再各自对着 SourceId 写 Contains。
/// </summary>
public sealed record PlaybackSourceProfile(
    string Key,
    string DisplayName,
    PlaybackTimelineKind Timeline,
    bool PreciseDuration,
    bool Packaged,
    IReadOnlyList<string> ProcessNames,
    IReadOnlyList<string> ExecutableNames)
{
    public static PlaybackSourceProfile Generic { get; } =
        new("generic", "播放器", PlaybackTimelineKind.Smtc, false, false, [], []);
}

/// <summary>
/// SourceId → 播放器画像。SMTC 的 SourceAppUserModelId 各家写法不统一：
/// 网易云是 cloudmusic.exe，QQ 音乐是 Tencent.QQMusic，Apple Music 是打包 AUMID。
/// 统一在这里认一次，后面都读画像。
/// </summary>
public static class PlaybackSourceCatalog
{
    private sealed record KnownSource(
        string Key,
        string DisplayName,
        PlaybackTimelineKind Timeline,
        bool PreciseDuration,
        string? ExecutableName,
        string[] ProcessNames,
        string[] Markers);

    private static readonly KnownSource[] Known =
    [
        new("netease", "网易云音乐", PlaybackTimelineKind.MemorySupplement, false,
            "cloudmusic.exe", ["cloudmusic"], ["cloudmusic", "netease", "163music"]),
        new("qqmusic", "QQ 音乐", PlaybackTimelineKind.Smtc, true,
            "QQMusic.exe", ["QQMusic"], ["qqmusic"]),
        new("kugou", "酷狗音乐", PlaybackTimelineKind.MemorySupplement, false,
            "KuGou.exe", ["KuGou", "KuGouMusic"], ["kugou"]),
        new("apple", "Apple Music", PlaybackTimelineKind.AppleMusicClock, false,
            null, ["AppleMusic"], ["AppleInc.AppleMusic"]),
        new("spotify", "Spotify", PlaybackTimelineKind.Smtc, false,
            "Spotify.exe", ["Spotify"], ["SpotifyAB.SpotifyMusic", "spotify"]),
        new("soda", "汽水音乐", PlaybackTimelineKind.Smtc, false,
            null, ["SodaMusic", "LunaMusic", "QishuiMusic"], ["soda", "luna", "qishui"]),
        new("msedge", "Microsoft Edge", PlaybackTimelineKind.Smtc, false,
            "msedge.exe", ["msedge"], ["msedge", "microsoftedge"]),
        new("chrome", "Google Chrome", PlaybackTimelineKind.Smtc, false,
            "chrome.exe", ["chrome"], ["chrome", "chromium"]),
        new("firefox", "Firefox", PlaybackTimelineKind.Smtc, false,
            "firefox.exe", ["firefox"], ["firefox"]),
        new("brave", "Brave", PlaybackTimelineKind.Smtc, false,
            "brave.exe", ["brave"], ["brave"]),
        new("opera", "Opera", PlaybackTimelineKind.Smtc, false,
            "opera.exe", ["opera"], ["opera"]),
        new("vivaldi", "Vivaldi", PlaybackTimelineKind.Smtc, false,
            "vivaldi.exe", ["vivaldi"], ["vivaldi"]),
        new("arc", "Arc", PlaybackTimelineKind.Smtc, false,
            "Arc.exe", ["Arc"], ["thebrowsercompany.arc"])
    ];

    private static readonly string[] BrowserContainsTokens =
    [
        "chrome", "msedge", "microsoftedge", "firefox", "brave", "opera", "vivaldi",
        "360chrome", "360se", "qqbrowser", "quark", "centbrowser", "sogouexplorer",
        "liebao", "ucbrowser", "floorp", "waterfox", "chromium", "yandex", "maxthon",
        "thebrowsercompany.arc"
    ];

    private static readonly string[] BrowserExactTokens =
    [
        "edge", "arc", "zen", "tor"
    ];

    private static readonly string[] VideoAppTokens =
    [
        "bilibili", "哔哩哔哩", "嗶哩嗶哩", "douyin", "抖音", "tiktok", "youtube",
        "iqiyi", "爱奇艺", "愛奇藝", "qqlive", "腾讯视频", "騰訊視頻", "youku", "优酷", "優酷",
        "mangotv", "mgtv", "netflix", "potplayer", "vlc", "mpv", "mpc-hc", "mpc-be"
    ];

    /// <summary>
    /// 把格式各异的 SMTC SourceAppUserModelId（打包 UWP AUMID、Win32 路径或进程名）
    /// 归并成稳定的小写配置键，避免同一播放器反复生成重复配置项。
    /// </summary>
    public static string NormalizeSourceKey(string? sourceId)
    {
        var raw = sourceId?.Trim() ?? string.Empty;
        if (raw.Length == 0) return string.Empty;

        var known = Known.FirstOrDefault(item =>
            item.Markers.Any(marker => raw.Contains(marker, StringComparison.OrdinalIgnoreCase)));
        if (known is not null) return known.Key;

        // Win32 路径统一取文件名（同时兼容反斜杠与正斜杠）
        var lastSlash = raw.LastIndexOfAny(['\\', '/']);
        if (lastSlash >= 0 && lastSlash < raw.Length - 1)
            raw = raw[(lastSlash + 1)..];

        if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            raw = raw[..^4];

        // 打包 UWP AUMID 形如 PackageName_PublisherHash!AppId，去掉中间随机发布者哈希保留稳定包名+应用段。
        var bang = raw.IndexOf('!');
        if (bang > 0)
        {
            var packagePart = raw[..bang];
            var appPart = raw[(bang + 1)..];
            var underscore = packagePart.LastIndexOf('_');
            if (underscore > 0)
                packagePart = packagePart[..underscore];

            raw = appPart.Length > 0 ? $"{packagePart}!{appPart}" : packagePart;
        }

        return raw.Trim().ToLowerInvariant();
    }

    /// <summary>判断给定 SMTC 来源标识是否属于浏览器。</summary>
    public static bool IsBrowserSource(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId)) return false;

        foreach (var token in BrowserContainsTokens)
        {
            if (sourceId.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var normalized = NormalizeSourceKey(sourceId);
        foreach (var token in BrowserExactTokens)
        {
            if (string.Equals(normalized, token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>判断给定 SMTC 来源标识是否属于常见视频播放器或视频客户端。</summary>
    public static bool IsVideoAppSource(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId)) return false;

        var normalized = NormalizeSourceKey(sourceId);
        foreach (var token in VideoAppTokens)
        {
            if (sourceId.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>按 SourceId 认播放器；认不出就给通用画像，并尽量从 SourceId 里拆出进程名。</summary>
    public static PlaybackSourceProfile Resolve(string? sourceId)
    {
        var raw = sourceId?.Trim() ?? string.Empty;
        if (raw.Length == 0) return PlaybackSourceProfile.Generic;

        var packaged = raw.Contains('!');
        var known = Known.FirstOrDefault(item =>
            item.Markers.Any(marker => raw.Contains(marker, StringComparison.OrdinalIgnoreCase)));

        if (known is not null)
        {
            var processes = MergeNames(known.ProcessNames, DeriveProcessNames(raw));
            var executables = MergeNames(
                known.ExecutableName is null ? [] : [known.ExecutableName],
                processes.Select(name => name + ".exe"));
            return new PlaybackSourceProfile(
                known.Key,
                known.DisplayName,
                known.Timeline,
                known.PreciseDuration,
                packaged,
                processes,
                executables);
        }

        var derived = DeriveProcessNames(raw);
        return new PlaybackSourceProfile(
            "generic",
            DescribeUnknown(raw),
            PlaybackTimelineKind.Smtc,
            false,
            packaged,
            derived,
            derived.Select(name => name + ".exe").ToArray());
    }

    public static PlaybackSourceProfile Resolve(string? sourceId, string? sourceName) =>
        string.IsNullOrWhiteSpace(sourceId)
            ? PlaybackSourceProfile.Generic with { DisplayName = string.IsNullOrWhiteSpace(sourceName) ? "未知来源" : sourceName }
            : Resolve(sourceId);

    /// <summary>AUMID 形如 "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"，取包名部分当显示名。</summary>
    public static string DescribeUnknown(string sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId)) return "未知来源";

        var name = sourceId.Split('!')[0];
        var dot = name.IndexOf('.');
        if (dot > 0) name = name[..dot];

        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    /// <summary>从 SourceId 推导可能的进程名：原名、去包名后的末段、按点拆出来的段。</summary>
    public static IReadOnlyList<string> DeriveProcessNames(string? sourceId)
    {
        var result = new List<string>();
        var raw = Path.GetFileName((sourceId ?? string.Empty).Trim());
        if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) raw = raw[..^4];
        if (raw.Length == 0) return result;

        AddDistinct(result, raw);

        var lastDot = raw.LastIndexOf('.');
        if (lastDot > 0 && lastDot < raw.Length - 1) AddDistinct(result, raw[(lastDot + 1)..]);

        foreach (var part in raw.Split('.', StringSplitOptions.RemoveEmptyEntries))
            if (part.Length > 2) AddDistinct(result, part);

        return result;
    }

    private static IReadOnlyList<string> MergeNames(IEnumerable<string> first, IEnumerable<string> second)
    {
        var result = new List<string>();
        foreach (var name in first.Concat(second))
        {
            var trimmed = name.Trim();
            if (trimmed.Length > 0) AddDistinct(result, trimmed);
        }
        return result;
    }

    private static void AddDistinct(List<string> list, string value)
    {
        if (!list.Contains(value, StringComparer.OrdinalIgnoreCase)) list.Add(value);
    }
}