using System.Collections.Concurrent;

namespace OpsCopilot.Web.Services.Agent;

/// <summary>
/// 排查过程中用户实时补充条件的消息队列（按 runId 隔离）
/// </summary>
public class AgentFollowUpHub
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _queues = new();

    public void Enqueue(string runId, string message)
    {
        var q = _queues.GetOrAdd(runId, _ => new ConcurrentQueue<string>());
        q.Enqueue(message);
    }

    public List<string> Drain(string runId)
    {
        if (!_queues.TryGetValue(runId, out var q)) return [];
        var list = new List<string>();
        while (q.TryDequeue(out var msg))
            list.Add(msg);
        return list;
    }

    public void Clear(string runId) => _queues.TryRemove(runId, out _);
}
