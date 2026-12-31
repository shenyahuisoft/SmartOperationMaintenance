namespace OpsCopilot.Web.Models;

/// <summary>
/// 排查 Agent 可连接的业务数据源（连接串已解密，仅供后端内部使用，严禁返回前端或发给大模型）
/// </summary>
public class AgentDataSource
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Environment { get; set; } = "生产";
    public string ConnectionString { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string AllowedLinkedServers { get; set; } = string.Empty;
    public bool IsDefault { get; set; }

    public IReadOnlySet<string> GetAllowedLinkedServers() =>
        AllowedLinkedServers
            .Split([',', '，', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.Trim('[', ']'))
            .Where(s => s.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// 数据源列表展示 DTO（只暴露服务器、库名、账号，绝不包含密码）
/// </summary>
public class AgentDataSourceViewDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Environment { get; set; } = string.Empty;
    public string Server { get; set; } = string.Empty;
    public string Database { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string AllowedLinkedServers { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
    public string UpdatedAt { get; set; } = string.Empty;
}

public class AgentDataSourceUpsertRequest
{
    public string Name { get; set; } = string.Empty;
    public string Environment { get; set; } = "生产";
    /// <summary>编辑时留空表示保持原连接串不变</summary>
    public string ConnectionString { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string AllowedLinkedServers { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
}

public class AgentDataSourceTestRequest
{
    /// <summary>已保存数据源的 ID（连接串留空时使用已保存的连接串测试）</summary>
    public long? Id { get; set; }
    public string ConnectionString { get; set; } = string.Empty;
}

public class AgentRunRequest
{
    /// <summary>需要排查的系统名称（必选/必填，用于隔离不同系统的知识库与剧本）</summary>
    public string SystemName { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    public long? DataSourceId { get; set; }
    /// <summary>可选：用户指定强制参考的排查剧本 ID</summary>
    public long? PlaybookId { get; set; }
    /// <summary>可选：基于某次已完成/已停止的排查继续追问</summary>
    public string? ContinueFromRunId { get; set; }
}

public class AgentFollowUpRequest
{
    public string Message { get; set; } = string.Empty;
}

public class PlaybookStepItem
{
    public int Order { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Instruction { get; set; } = string.Empty;
    public string SqlTemplate { get; set; } = string.Empty;
}

public class AgentPlaybookDto
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Keywords { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<PlaybookStepItem> Steps { get; set; } = [];
    public bool IsEnabled { get; set; } = true;
    public int UseCount { get; set; }
    public string UpdatedAt { get; set; } = string.Empty;
}

public class AgentPlaybookUpsertRequest
{
    public string Title { get; set; } = string.Empty;
    public string Keywords { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<PlaybookStepItem> Steps { get; set; } = [];
    public bool IsEnabled { get; set; } = true;
}

public class AgentRunListItemDto
{
    public string Id { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    public long? DataSourceId { get; set; }
    public string Status { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string? FinishedAt { get; set; }
    public int StepCount { get; set; }
}

public class AgentStepDto
{
    public long Id { get; set; }
    public string RunId { get; set; } = string.Empty;
    public string StepId { get; set; } = string.Empty;
    public string ToolName { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public bool Ok { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? SqlText { get; set; }
    public int? RowCount { get; set; }
    public long? ElapsedMs { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}

public class AgentRunDetailDto
{
    public string Id { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    public long? DataSourceId { get; set; }
    public string Status { get; set; } = string.Empty;
    public string FinalAnswer { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string? FinishedAt { get; set; }
    public List<AgentStepDto> Steps { get; set; } = [];
}

public class AgentStepUpsertRequest
{
    public string ToolName { get; set; } = "manual";
    public string Summary { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string? SqlText { get; set; }
    public bool Ok { get; set; } = true;
}

public class AgentStepRerunRequest
{
    public long DataSourceId { get; set; }
    public string? SqlText { get; set; }
}

public class AgentRunsBatchDeleteRequest
{
    public List<string> RunIds { get; set; } = [];
}

public class AgentConfirmRequest
{
    public string StepId { get; set; } = string.Empty;
    public bool Approve { get; set; }
    /// <summary>用户在确认卡片上修改后的 SQL（为空表示沿用 Agent 原始 SQL）</summary>
    public string? Sql { get; set; }
    public string? Reason { get; set; }
}

/// <summary>
/// 用户对一条待执行 SQL 的确认结果
/// </summary>
public record AgentConfirmDecision(bool Approved, string? Sql, string? Reason);

/// <summary>
/// 只读查询结果（单元格统一转成字符串，便于前端表格展示与发送给大模型）
/// </summary>
public class SqlQueryResult
{
    public List<string> Columns { get; set; } = [];
    public List<List<string?>> Rows { get; set; } = [];
    public bool Truncated { get; set; }
    public long ElapsedMs { get; set; }
}

public record SqlConnectionTestResult(bool Success, string Message, long ElapsedMs);
