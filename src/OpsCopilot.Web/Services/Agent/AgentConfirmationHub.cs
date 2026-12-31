using System.Collections.Concurrent;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Services.Agent;

/// <summary>
/// 待确认 SQL 的挂起中心：Agent 循环在此等待，前端通过确认接口提交决定后唤醒
/// </summary>
public class AgentConfirmationHub
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<AgentConfirmDecision>> _pending = new();

    /// <summary>
    /// 挂起等待用户确认；超时视为拒绝，请求被取消（如前端点击停止/断开）则抛出取消异常
    /// </summary>
    public async Task<AgentConfirmDecision> WaitAsync(string runId, string stepId, TimeSpan timeout, CancellationToken ct)
    {
        var key = Key(runId, stepId);
        var tcs = new TaskCompletionSource<AgentConfirmDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[key] = tcs;

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var timeoutReg = timeoutCts.Token.Register(() =>
            tcs.TrySetResult(new AgentConfirmDecision(false, null, $"等待人工确认超时（{timeout.TotalMinutes:0} 分钟）")));
        using var cancelReg = ct.Register(() => tcs.TrySetCanceled(ct));

        try
        {
            return await tcs.Task;
        }
        finally
        {
            _pending.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// 提交用户确认结果，返回是否找到对应的待确认步骤
    /// </summary>
    public bool Submit(string runId, string stepId, AgentConfirmDecision decision) =>
        _pending.TryGetValue(Key(runId, stepId), out var tcs) && tcs.TrySetResult(decision);

    /// <summary>
    /// 当用户在等待 SQL 确认期间发送了补充条件时，自动跳过当前挂起的旧 SQL，立即唤醒 Agent 按新条件重新生成
    /// </summary>
    public int SkipPendingForRun(string runId, string reason)
    {
        var prefix = $"{runId}:";
        var count = 0;
        foreach (var kv in _pending)
        {
            if (kv.Key.StartsWith(prefix, StringComparison.Ordinal) &&
                kv.Value.TrySetResult(new AgentConfirmDecision(false, null, reason)))
            {
                count++;
            }
        }
        return count;
    }

    private static string Key(string runId, string stepId) => $"{runId}:{stepId}";
}
