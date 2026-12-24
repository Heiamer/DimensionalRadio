using DimensionalRadio.Plugins;
using DimensionalRadio.Plugins.Lyrics;

namespace DimensionalRadio.Plugins.Tests;

public class LyricsSourcePolicyTests
{
    private sealed class StubContext : IPluginContext
    {
        public List<string> Logs { get; } = [];
        public string DataDirectory => Path.GetTempPath();
        public void Log(string message) => Logs.Add(message);
        public string GetSetting(string key) => "0"; // 关闭所有在线源，避免测试触发真实网络请求
        public void SetSetting(string key, string value) { }
        public byte[]? GetCoverImage() => null;
        public string GetThemeAccent() => "#7DD3FC";
    }

    private sealed class StubSink : ILyricsSink
    {
        public void Submit(LyricDocument document) { }
    }

    [Fact]
    public async Task 宿主显式允许浏览器在线取词时跳过旧版浏览器硬编码拦截()
    {
        var context = new StubContext();
        var plugin = new LyricsPlugin();
        plugin.Initialize(context);

        var request = new LyricRequest("Lemon", "米津玄師", "Lemon", 255, "msedge.exe")
        {
            AllowOnlineLyrics = true
        };

        await plugin.OnTrackChangedAsync(request, new StubSink());

        Assert.DoesNotContain(context.Logs, line => line.Contains("跳过取词", StringComparison.Ordinal));
        Assert.Contains(context.Logs, line => line.Contains("歌词源全关着", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 宿主显式关闭在线取词时即使是普通音乐播放器也跳过取词()
    {
        var context = new StubContext();
        var plugin = new LyricsPlugin();
        plugin.Initialize(context);

        var request = new LyricRequest("Lemon", "米津玄師", "Lemon", 255, "Tencent.QQMusic")
        {
            AllowOnlineLyrics = false
        };

        var result = await plugin.OnTrackChangedAsync(request, new StubSink());

        Assert.False(result);
        Assert.Contains(context.Logs, line => line.Contains("已在宿主音源管理中关闭在线取词", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 旧版宿主未传AllowOnlineLyrics时回退至插件默认浏览器过滤规则()
    {
        var context = new StubContext();
        var plugin = new LyricsPlugin();
        plugin.Initialize(context);

        var request = new LyricRequest("Some Video", "Channel", "", 300, "chrome.exe");

        var result = await plugin.OnTrackChangedAsync(request, new StubSink());

        Assert.False(result);
        Assert.Contains(context.Logs, line => line.Contains("按视频/浏览器处理，跳过取词", StringComparison.Ordinal));
    }
}
