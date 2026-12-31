using Dapper;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Data;

/// <summary>
/// 排查 Agent 运行审计仓储：记录每次排查及每一步工具调用、执行过的 SQL，并支持对排查步骤的增删改
/// </summary>
public class AgentRunRepository(SqliteConnectionFactory connectionFactory)
{
    public async Task CreateRunAsync(string runId, string question, long dataSourceId)
    {
        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync("""
            INSERT INTO agent_runs (id, question, datasource_id, status, final_answer, created_at)
            VALUES (@Id, @Question, @DataSourceId, 'running', '', @Now);
            """, new { Id = runId, Question = question, DataSourceId = dataSourceId, Now = Now() });
    }

    public async Task FinishRunAsync(string runId, string status, string finalAnswer)
    {
        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync("""
            UPDATE agent_runs SET status = @Status, final_answer = @Final, finished_at = @Now WHERE id = @Id;
            """, new { Id = runId, Status = status, Final = finalAnswer, Now = Now() });
    }

    public async Task<long> AddStepAsync(
        string runId, string stepId, string toolName, string arguments,
        bool ok, string summary, string? sql, int? rowCount, long? elapsedMs)
    {
        using var conn = connectionFactory.CreateConnection();
        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO agent_steps (run_id, step_id, tool_name, arguments, ok, summary, sql_text, row_count, elapsed_ms, created_at)
            VALUES (@RunId, @StepId, @ToolName, @Arguments, @Ok, @Summary, @Sql, @RowCount, @ElapsedMs, @Now);
            SELECT last_insert_rowid();
            """, new
        {
            RunId = runId,
            StepId = stepId,
            ToolName = toolName,
            Arguments = arguments,
            Ok = ok ? 1 : 0,
            Summary = summary,
            Sql = sql,
            RowCount = rowCount,
            ElapsedMs = elapsedMs,
            Now = Now()
        });
    }

    public async Task<List<AgentRunListItemDto>> GetRunsAsync(int limit = 25)
    {
        using var conn = connectionFactory.CreateConnection();
        var rows = await conn.QueryAsync<AgentRunListItemDto>("""
            SELECT
                r.id AS Id,
                r.question AS Question,
                r.datasource_id AS DataSourceId,
                r.status AS Status,
                r.created_at AS CreatedAt,
                r.finished_at AS FinishedAt,
                (SELECT COUNT(1) FROM agent_steps s WHERE s.run_id = r.id) AS StepCount
            FROM agent_runs r
            ORDER BY r.created_at DESC
            LIMIT @Limit;
            """, new { Limit = limit });
        return rows.ToList();
    }

    public async Task<AgentRunDetailDto?> GetRunDetailAsync(string runId)
    {
        using var conn = connectionFactory.CreateConnection();
        var run = await conn.QueryFirstOrDefaultAsync<AgentRunDetailDto>("""
            SELECT id AS Id, question AS Question, datasource_id AS DataSourceId,
                   status AS Status, final_answer AS FinalAnswer,
                   created_at AS CreatedAt, finished_at AS FinishedAt
            FROM agent_runs
            WHERE id = @RunId;
            """, new { RunId = runId });
        if (run is null) return null;

        var steps = await conn.QueryAsync<AgentStepDto>("""
            SELECT id AS Id, run_id AS RunId, step_id AS StepId, tool_name AS ToolName,
                   arguments AS Arguments, ok AS Ok, summary AS Summary, sql_text AS SqlText,
                   row_count AS RowCount, elapsed_ms AS ElapsedMs, created_at AS CreatedAt
            FROM agent_steps
            WHERE run_id = @RunId
            ORDER BY id ASC;
            """, new { RunId = runId });
        run.Steps = steps.ToList();
        return run;
    }

    public async Task<AgentStepDto?> AddManualStepAsync(string runId, AgentStepUpsertRequest req)
    {
        using var conn = connectionFactory.CreateConnection();
        var exists = await conn.ExecuteScalarAsync<long>(
            "SELECT COUNT(1) FROM agent_runs WHERE id = @RunId;", new { RunId = runId }) > 0;
        if (!exists) return null;

        var count = await conn.ExecuteScalarAsync<long>(
            "SELECT COUNT(1) FROM agent_steps WHERE run_id = @RunId;", new { RunId = runId });
        var stepId = $"manual-{count + 1}";
        var now = Now();

        var id = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO agent_steps (run_id, step_id, tool_name, arguments, ok, summary, sql_text, created_at)
            VALUES (@RunId, @StepId, @ToolName, @Arguments, @Ok, @Summary, @SqlText, @Now);
            SELECT last_insert_rowid();
            """, new
        {
            RunId = runId,
            StepId = stepId,
            ToolName = string.IsNullOrWhiteSpace(req.ToolName) ? "manual" : req.ToolName.Trim(),
            Arguments = (req.Arguments ?? string.Empty).Trim(),
            Ok = req.Ok ? 1 : 0,
            Summary = (req.Summary ?? string.Empty).Trim(),
            SqlText = string.IsNullOrWhiteSpace(req.SqlText) ? null : req.SqlText.Trim(),
            Now = now
        });

        return await GetStepByIdAsync(conn, id);
    }

    public async Task<AgentStepDto?> UpdateStepAsync(long id, AgentStepUpsertRequest req)
    {
        using var conn = connectionFactory.CreateConnection();
        var affected = await conn.ExecuteAsync("""
            UPDATE agent_steps SET
                tool_name = @ToolName,
                arguments = @Arguments,
                summary = @Summary,
                sql_text = @SqlText,
                ok = @Ok
            WHERE id = @Id;
            """, new
        {
            Id = id,
            ToolName = string.IsNullOrWhiteSpace(req.ToolName) ? "manual" : req.ToolName.Trim(),
            Arguments = (req.Arguments ?? string.Empty).Trim(),
            Summary = (req.Summary ?? string.Empty).Trim(),
            SqlText = string.IsNullOrWhiteSpace(req.SqlText) ? null : req.SqlText.Trim(),
            Ok = req.Ok ? 1 : 0
        });
        if (affected == 0) return null;
        return await GetStepByIdAsync(conn, id);
    }

    public async Task<bool> DeleteStepAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        var affected = await conn.ExecuteAsync("DELETE FROM agent_steps WHERE id = @Id;", new { Id = id });
        return affected > 0;
    }

    public async Task<bool> DeleteRunAsync(string runId)
    {
        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync("DELETE FROM agent_steps WHERE run_id = @RunId;", new { RunId = runId });
        var affected = await conn.ExecuteAsync("DELETE FROM agent_runs WHERE id = @RunId;", new { RunId = runId });
        return affected > 0;
    }

    public async Task<int> DeleteRunsBatchAsync(IEnumerable<string> runIds)
    {
        var ids = runIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToArray();
        if (ids.Length == 0) return 0;

        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync("DELETE FROM agent_steps WHERE run_id IN @Ids;", new { Ids = ids });
        return await conn.ExecuteAsync("DELETE FROM agent_runs WHERE id IN @Ids;", new { Ids = ids });
    }

    public async Task ClearAllRunsAsync()
    {
        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync("DELETE FROM agent_steps; DELETE FROM agent_runs;");
    }

    public async Task<AgentStepDto?> GetStepByIdAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        return await GetStepByIdAsync(conn, id);
    }

    public async Task UpdateStepExecutionResultAsync(long id, bool ok, string summary, string sql, int? rowCount, long elapsedMs)
    {
        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync("""
            UPDATE agent_steps SET
                ok = @Ok,
                summary = @Summary,
                sql_text = @Sql,
                row_count = @RowCount,
                elapsed_ms = @ElapsedMs
            WHERE id = @Id;
            """, new { Id = id, Ok = ok ? 1 : 0, Summary = summary, Sql = sql, RowCount = rowCount, ElapsedMs = elapsedMs });
    }

    private static async Task<AgentStepDto?> GetStepByIdAsync(System.Data.IDbConnection conn, long id)
    {
        return await conn.QueryFirstOrDefaultAsync<AgentStepDto>("""
            SELECT id AS Id, run_id AS RunId, step_id AS StepId, tool_name AS ToolName,
                   arguments AS Arguments, ok AS Ok, summary AS Summary, sql_text AS SqlText,
                   row_count AS RowCount, elapsed_ms AS ElapsedMs, created_at AS CreatedAt
            FROM agent_steps WHERE id = @Id;
            """, new { Id = id });
    }

    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
}
