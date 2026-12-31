using System.Text.Json;
using System.Text.Json.Nodes;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Services.Agent;

/// <summary>
/// 单次工具调用的上下文
/// </summary>
public record AgentToolContext(
    string RunId,
    string StepId,
    string SystemName,
    AgentDataSource DataSource,
    Func<object, Task> Emit);

/// <summary>
/// 工具执行结果：ModelContent 回填给大模型，Summary/Display 推送给前端时间线展示
/// </summary>
public record AgentToolResult(
    bool Ok,
    string ModelContent,
    string Summary,
    object? Display = null,
    string? Sql = null,
    int? RowCount = null,
    long? ElapsedMs = null)
{
    public static AgentToolResult Fail(string message) => new(false, message, message);
}

/// <summary>
/// 排查 Agent 工具接口（对应 DeepSeek Function Calling 的一个 function）
/// </summary>
public interface IAgentTool
{
    /// <summary>函数名（英文，供模型调用）</summary>
    string Name { get; }

    /// <summary>前端时间线展示用的中文标题</summary>
    string Title { get; }

    /// <summary>给模型看的功能说明</summary>
    string Description { get; }

    /// <summary>参数 JSON Schema</summary>
    JsonObject Parameters { get; }

    Task<AgentToolResult> ExecuteAsync(JsonElement args, AgentToolContext ctx, CancellationToken ct);
}

public static class AgentToolExtensions
{
    /// <summary>
    /// 转换为 OpenAI / DeepSeek tools 数组中的一项
    /// </summary>
    public static JsonObject ToToolDefinition(this IAgentTool tool) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = tool.Name,
            ["description"] = tool.Description,
            ["parameters"] = tool.Parameters.DeepClone()
        }
    };

    public static string GetString(this JsonElement args, string name)
    {
        if (args.ValueKind == JsonValueKind.Object &&
            args.TryGetProperty(name, out var v) &&
            v.ValueKind == JsonValueKind.String)
        {
            return v.GetString()?.Trim() ?? string.Empty;
        }
        return string.Empty;
    }

    public static string Truncate(this string? s, int max) =>
        string.IsNullOrEmpty(s) ? string.Empty : s.Length <= max ? s : s[..max] + "…(已截断)";
}
