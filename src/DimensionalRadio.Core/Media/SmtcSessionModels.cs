namespace DimensionalRadio.Core.Media;

/// <summary>
/// 单个活跃 SMTC 会话的摘要信息，用于「正在播放」页音源切换器与「设置」页音源管理列表。
/// </summary>
public sealed record SmtcSessionSummary(
    string SessionId,
    string SourceId,
    string SourceKey,
    string DisplayName,
    bool IsPlaying,
    string Title,
    string Artist,
    bool IsFocused,
    bool IsEnabled,
    bool IsLocked,
    bool IsSelected);

/// <summary>会话选择结果：选中的索引（-1 表示无可用会话）以及锁定目标是否已失效需要自动解除。</summary>
public readonly record struct SmtcSelectionOutcome(int SelectedIndex, bool ShouldClearLock);

/// <summary>
/// 确定性 SMTC 会话选择策略（纯函数，无 WinRT 依赖，便于直接做单元测试）：
/// 1. 用户手动锁定的已启用会话（若锁定目标已退出或被禁用，则自动解除锁定并回退）；
/// 2. 系统焦点且已启用、正在播放的会话；
/// 3. 其他已启用且正在播放的会话；
/// 4. 系统焦点且已启用、暂停中的会话；
/// 5. 其他已启用会话。
/// </summary>
public static class SmtcSessionSelector
{
    public static SmtcSelectionOutcome Select(
        IReadOnlyList<SmtcSessionSummary> candidates,
        string? lockedSourceKey)
    {
        var hasLock = !string.IsNullOrWhiteSpace(lockedSourceKey);
        var shouldClearLock = false;

        if (hasLock)
        {
            var lockedPlayingIndex = -1;
            var lockedAnyIndex = -1;

            for (var i = 0; i < candidates.Count; i++)
            {
                var item = candidates[i];
                if (!item.IsEnabled) continue;
                if (!string.Equals(item.SourceKey, lockedSourceKey, StringComparison.OrdinalIgnoreCase)) continue;

                if (lockedAnyIndex < 0) lockedAnyIndex = i;
                if (item.IsPlaying && lockedPlayingIndex < 0) lockedPlayingIndex = i;
            }

            var lockedIndex = lockedPlayingIndex >= 0 ? lockedPlayingIndex : lockedAnyIndex;
            if (lockedIndex >= 0)
                return new SmtcSelectionOutcome(lockedIndex, ShouldClearLock: false);

            // 锁定的音源已退出或被用户禁用，自动解除锁定并平滑回退到自动策略。
            shouldClearLock = true;
        }

        // 优先级 2：系统焦点且已启用、正在播放
        for (var i = 0; i < candidates.Count; i++)
        {
            var item = candidates[i];
            if (item.IsEnabled && item.IsFocused && item.IsPlaying)
                return new SmtcSelectionOutcome(i, shouldClearLock);
        }

        // 优先级 3：其他已启用且正在播放
        for (var i = 0; i < candidates.Count; i++)
        {
            var item = candidates[i];
            if (item.IsEnabled && item.IsPlaying)
                return new SmtcSelectionOutcome(i, shouldClearLock);
        }

        // 优先级 4：系统焦点且已启用、暂停中
        for (var i = 0; i < candidates.Count; i++)
        {
            var item = candidates[i];
            if (item.IsEnabled && item.IsFocused)
                return new SmtcSelectionOutcome(i, shouldClearLock);
        }

        // 优先级 5：其他已启用会话
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].IsEnabled)
                return new SmtcSelectionOutcome(i, shouldClearLock);
        }

        return new SmtcSelectionOutcome(-1, shouldClearLock);
    }
}
