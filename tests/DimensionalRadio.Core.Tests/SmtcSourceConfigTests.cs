using System.Text.Json;
using DimensionalRadio.Core.Media;
using DimensionalRadio.Core.Media.Playback;
using DimensionalRadio.Core.Storage;
using DimensionalRadio.Plugins;

namespace DimensionalRadio.Core.Tests;

public class SmtcSourceConfigTests
{
    [Theory]
    [InlineData(@"C:\Program Files (x86)\Netease\CloudMusic\cloudmusic.exe", "netease")]
    [InlineData("cloudmusic.exe", "netease")]
    [InlineData("Tencent.QQMusic", "qqmusic")]
    [InlineData("QQMusic.exe", "qqmusic")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "spotify")]
    [InlineData("Spotify.exe", "spotify")]
    [InlineData("msedge.exe", "msedge")]
    [InlineData("Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!App", "msedge")]
    [InlineData("chrome.exe", "chrome")]
    [InlineData("firefox.exe", "firefox")]
    [InlineData("Contoso.MediaPlayer_8wekyb3d8bbwe!App", "contoso.mediaplayer!app")]
    [InlineData(@"D:\Tools\Foobar2000\foobar2000.exe", "foobar2000")]
    public void 规范化应用标识把不同格式稳定归并为唯一配置键(string rawSourceId, string expectedKey)
    {
        Assert.Equal(expectedKey, PlaybackSourceCatalog.NormalizeSourceKey(rawSourceId));
    }

    [Fact]
    public void 不同浏览器归并后各自独立且均可识别为浏览器()
    {
        Assert.True(PlaybackSourceCatalog.IsBrowserSource("msedge.exe"));
        Assert.True(PlaybackSourceCatalog.IsBrowserSource("chrome.exe"));
        Assert.True(PlaybackSourceCatalog.IsBrowserSource("firefox.exe"));
        Assert.False(PlaybackSourceCatalog.IsBrowserSource("Tencent.QQMusic"));

        Assert.NotEqual(
            PlaybackSourceCatalog.NormalizeSourceKey("msedge.exe"),
            PlaybackSourceCatalog.NormalizeSourceKey("chrome.exe"));
    }

    [Fact]
    public void 旧版配置无逐应用表时保留全局忽略浏览器与全局进度补偿行为()
    {
        var legacyJson = """
            {
              "IgnoreBrowserSmtc": true,
              "ProgressLeadMs": 250
            }
            """;

        var restored = JsonSerializer.Deserialize<RadioSettings>(legacyJson);
        Assert.NotNull(restored);

        Assert.False(restored.IsSmtcSourceEnabled("msedge.exe"));
        Assert.True(restored.IsSmtcSourceEnabled("Tencent.QQMusic"));
        Assert.Equal(250, restored.GetEffectiveProgressLeadMs("Tencent.QQMusic"));
        Assert.Equal(250, restored.GetEffectiveProgressLeadMs("Spotify.exe"));
    }

    [Fact]
    public void 逐应用配置支持独立启用独立进度补偿与克隆序列化隔离()
    {
        var settings = new RadioSettings
        {
            IgnoreBrowserSmtc = true,
            ProgressLeadMs = 100
        };
        settings.SmtcSources["msedge"] = new SmtcSourceConfig
        {
            DisplayName = "Microsoft Edge",
            Enabled = true,
            ProgressLeadMs = 350,
            AllowOnlineLyrics = true
        };
        settings.SmtcSources["qqmusic"] = new SmtcSourceConfig
        {
            DisplayName = "QQ 音乐",
            ProgressLeadMs = -150
        };

        // Edge 单独启用后不受全局 IgnoreBrowserSmtc=true 限制，Chrome 仍遵循全局忽略
        Assert.True(settings.IsSmtcSourceEnabled("msedge.exe"));
        Assert.False(settings.IsSmtcSourceEnabled("chrome.exe"));

        // 两个 SMTC 播放器各自生效独立进度补偿，未配置的播放器回退全局 100ms
        Assert.Equal(350, settings.GetEffectiveProgressLeadMs("msedge.exe"));
        Assert.Equal(-150, settings.GetEffectiveProgressLeadMs("Tencent.QQMusic"));
        Assert.Equal(100, settings.GetEffectiveProgressLeadMs("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"));

        // 克隆深拷贝互不污染
        var copy = settings.Clone();
        copy.SmtcSources["msedge"].ProgressLeadMs = 500;
        Assert.Equal(350, settings.SmtcSources["msedge"].ProgressLeadMs);

        // JSON 往返完整保留
        var json = JsonSerializer.Serialize(settings);
        var restored = JsonSerializer.Deserialize<RadioSettings>(json);
        Assert.NotNull(restored);
        Assert.True(restored.IsSmtcSourceEnabled("msedge.exe"));
        Assert.Equal(350, restored.GetEffectiveProgressLeadMs("msedge.exe"));
        Assert.Equal(-150, restored.GetEffectiveProgressLeadMs("Tencent.QQMusic"));
    }

    [Fact]
    public void 宿主在线取词许可与音源启用策略一致并支持逐应用覆写()
    {
        var settings = new RadioSettings { IgnoreBrowserSmtc = true };

        // 默认状态：音乐播放器允许，被忽略的浏览器与视频软件默认跳过
        Assert.True(settings.ShouldFetchOnlineLyrics("Tencent.QQMusic"));
        Assert.False(settings.ShouldFetchOnlineLyrics("msedge.exe"));
        Assert.False(settings.ShouldFetchOnlineLyrics("vlc.exe"));

        // 单独启用 Edge 后，即使未显式写 AllowOnlineLyrics 也允许在线取词
        settings.SmtcSources["msedge"] = new SmtcSourceConfig { Enabled = true };
        Assert.True(settings.ShouldFetchOnlineLyrics("msedge.exe"));

        // 显式关闭某应用在线取词时立刻生效
        settings.SmtcSources["msedge"].AllowOnlineLyrics = false;
        Assert.False(settings.ShouldFetchOnlineLyrics("msedge.exe"));

        // 全局关闭忽略浏览器时，未单独配置的 Chrome 也允许在线取词
        settings.IgnoreBrowserSmtc = false;
        Assert.True(settings.ShouldFetchOnlineLyrics("chrome.exe"));

        // 视频应用显式开启在线取词后放行
        settings.SmtcSources["vlc"] = new SmtcSourceConfig { AllowOnlineLyrics = true };
        Assert.True(settings.ShouldFetchOnlineLyrics("vlc.exe"));
    }

    [Fact]
    public void 会话选择遵循锁定优先于焦点播放优先于其他播放优先于焦点暂停优先于其他暂停()
    {
        var pausedOther = Session("s1", "spotify", isPlaying: false, isFocused: false, isEnabled: true);
        var pausedFocused = Session("s2", "qqmusic", isPlaying: false, isFocused: true, isEnabled: true);
        var playingOther = Session("s3", "netease", isPlaying: true, isFocused: false, isEnabled: true);
        var playingFocused = Session("s4", "msedge", isPlaying: true, isFocused: true, isEnabled: true);

        // 1. 锁定且已启用会话最高优先（即使处于暂停态，仍高于正在播放的焦点会话）
        var locked = SmtcSessionSelector.Select([pausedOther, playingFocused, playingOther], lockedSourceKey: "spotify");
        Assert.Equal(0, locked.SelectedIndex);
        Assert.False(locked.ShouldClearLock);

        // 2. 无锁定时，系统焦点且已启用正在播放优先于其他正在播放
        var focusedPlaying = SmtcSessionSelector.Select([playingOther, playingFocused], lockedSourceKey: null);
        Assert.Equal(1, focusedPlaying.SelectedIndex);

        // 3. 系统焦点未在播时，其他已启用正在播放优先于系统焦点暂停
        var otherPlaying = SmtcSessionSelector.Select([pausedFocused, playingOther], lockedSourceKey: null);
        Assert.Equal(1, otherPlaying.SelectedIndex);

        // 4. 都在暂停时，系统焦点暂停优先于其他暂停
        var focusedPaused = SmtcSessionSelector.Select([pausedOther, pausedFocused], lockedSourceKey: null);
        Assert.Equal(1, focusedPaused.SelectedIndex);

        // 5. 仅有其他已启用暂停会话时返回它
        var fallbackPaused = SmtcSessionSelector.Select([pausedOther], lockedSourceKey: null);
        Assert.Equal(0, fallbackPaused.SelectedIndex);
    }

    [Fact]
    public void 禁用系统焦点会话时自动平滑回退到其他已启用且正在播放的音源()
    {
        var disabledFocusedBrowser = Session("edge", "msedge", isPlaying: true, isFocused: true, isEnabled: false);
        var enabledPlayingPlayer = Session("qq", "qqmusic", isPlaying: true, isFocused: false, isEnabled: true);

        var outcome = SmtcSessionSelector.Select([disabledFocusedBrowser, enabledPlayingPlayer], lockedSourceKey: null);
        Assert.Equal(1, outcome.SelectedIndex);
        Assert.False(outcome.ShouldClearLock);
    }

    [Fact]
    public void 锁定目标退出或被禁用时自动解除锁定并回退到自动策略()
    {
        var activePlayer = Session("qq", "qqmusic", isPlaying: true, isFocused: false, isEnabled: true);

        // 锁定目标 spotify 已退出
        var exited = SmtcSessionSelector.Select([activePlayer], lockedSourceKey: "spotify");
        Assert.Equal(0, exited.SelectedIndex);
        Assert.True(exited.ShouldClearLock);

        // 锁定目标 spotify 被禁用
        var disabledLocked = Session("sp", "spotify", isPlaying: true, isFocused: true, isEnabled: false);
        var disabled = SmtcSessionSelector.Select([disabledLocked, activePlayer], lockedSourceKey: "spotify");
        Assert.Equal(1, disabled.SelectedIndex);
        Assert.True(disabled.ShouldClearLock);
    }

    [Fact]
    public void LyricRequest新增AllowOnlineLyrics保持旧构造签名兼容且默认空()
    {
        var legacyStyle = new LyricRequest("Song", "Artist", "Album", 200, "msedge.exe");
        Assert.Null(legacyStyle.AllowOnlineLyrics);

        var hostDecided = new LyricRequest("Song", "Artist", "Album", 200, "msedge.exe")
        {
            AllowOnlineLyrics = true
        };
        Assert.True(hostDecided.AllowOnlineLyrics);
    }

    private static SmtcSessionSummary Session(
        string id,
        string sourceKey,
        bool isPlaying,
        bool isFocused,
        bool isEnabled) =>
        new(
            SessionId: id,
            SourceId: sourceKey,
            SourceKey: sourceKey,
            DisplayName: sourceKey,
            IsPlaying: isPlaying,
            Title: "Test Track",
            Artist: "Test Artist",
            IsFocused: isFocused,
            IsEnabled: isEnabled,
            IsLocked: false,
            IsSelected: false);
}
