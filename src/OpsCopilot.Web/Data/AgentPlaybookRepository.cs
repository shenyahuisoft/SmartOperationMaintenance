using System.Text.Json;
using Dapper;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Data;

/// <summary>
/// 标准排查剧本（SOP）仓储：支持增删改查及按关键词匹配
/// </summary>
public class AgentPlaybookRepository(SqliteConnectionFactory connectionFactory)
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private sealed class Row
    {
        public long Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Keywords { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string StepsJson { get; set; } = "[]";
        public long IsEnabled { get; set; }
        public int UseCount { get; set; }
        public string UpdatedAt { get; set; } = string.Empty;
    }

    public async Task<List<AgentPlaybookDto>> GetAllAsync()
    {
        using var conn = connectionFactory.CreateConnection();
        var rows = await conn.QueryAsync<Row>(
            "SELECT id, title, keywords, description, steps_json, is_enabled, use_count, updated_at FROM agent_playbooks ORDER BY use_count DESC, id DESC;");
        return rows.Select(ToDto).ToList();
    }

    public async Task<AgentPlaybookDto?> GetByIdAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        var row = await conn.QueryFirstOrDefaultAsync<Row>(
            "SELECT id, title, keywords, description, steps_json, is_enabled, use_count, updated_at FROM agent_playbooks WHERE id = @Id;",
            new { Id = id });
        return row is null ? null : ToDto(row);
    }

    public async Task<List<AgentPlaybookDto>> SearchEnabledAsync(string query, string? systemName = null, int topK = 5)
    {
        var all = (await GetAllAsync()).Where(p => p.IsEnabled).ToList();
        if (all.Count == 0) return [];

        var terms = query
            .Split([' ', ',', '，', ';', '、', '\n', '\r', ':', '：'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (terms.Count == 0)
            return all.Take(topK).ToList();

        var scored = all.Select(p =>
        {
            var hay = $"{p.Title} {p.Keywords} {p.Description}";
            var score = 0.0;
            foreach (var t in terms)
            {
                if (p.Title.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 3;
                if (p.Keywords.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 2.5;
                if (p.Description.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 1;
            }
            var pbTokens = p.Keywords
                .Split([',', '，', ' ', ';', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(k => k.Length >= 2);
            foreach (var kw in pbTokens)
            {
                if (query.Contains(kw, StringComparison.OrdinalIgnoreCase)) score += 3;
            }
            if (!string.IsNullOrWhiteSpace(systemName) && hay.Contains(systemName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                score += 5;
            }
            if (score == 0 && hay.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)) score = 1;
            return (Playbook: p, Score: score);
        })
        .Where(x => x.Score > 0)
        .OrderByDescending(x => x.Score)
        .ThenByDescending(x => x.Playbook.UseCount)
        .Take(topK)
        .Select(x => x.Playbook)
        .ToList();

        return scored;
    }

    public async Task<long> CreateAsync(AgentPlaybookUpsertRequest req)
    {
        using var conn = connectionFactory.CreateConnection();
        var now = Now();
        var normalizedSteps = NormalizeSteps(req.Steps);
        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO agent_playbooks (title, keywords, description, steps_json, is_enabled, use_count, created_at, updated_at)
            VALUES (@Title, @Keywords, @Description, @StepsJson, @IsEnabled, 0, @Now, @Now);
            SELECT last_insert_rowid();
            """, new
        {
            Title = req.Title.Trim(),
            Keywords = (req.Keywords ?? string.Empty).Trim(),
            Description = (req.Description ?? string.Empty).Trim(),
            StepsJson = JsonSerializer.Serialize(normalizedSteps, JsonOpts),
            IsEnabled = req.IsEnabled ? 1 : 0,
            Now = now
        });
    }

    public async Task<bool> UpdateAsync(long id, AgentPlaybookUpsertRequest req)
    {
        using var conn = connectionFactory.CreateConnection();
        var normalizedSteps = NormalizeSteps(req.Steps);
        var affected = await conn.ExecuteAsync("""
            UPDATE agent_playbooks SET
                title = @Title,
                keywords = @Keywords,
                description = @Description,
                steps_json = @StepsJson,
                is_enabled = @IsEnabled,
                updated_at = @Now
            WHERE id = @Id;
            """, new
        {
            Id = id,
            Title = req.Title.Trim(),
            Keywords = (req.Keywords ?? string.Empty).Trim(),
            Description = (req.Description ?? string.Empty).Trim(),
            StepsJson = JsonSerializer.Serialize(normalizedSteps, JsonOpts),
            IsEnabled = req.IsEnabled ? 1 : 0,
            Now = Now()
        });
        return affected > 0;
    }

    public async Task DeleteAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync("DELETE FROM agent_playbooks WHERE id = @Id;", new { Id = id });
    }

    public async Task IncrementUseAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync("UPDATE agent_playbooks SET use_count = use_count + 1 WHERE id = @Id;", new { Id = id });
    }

    private static List<PlaybookStepItem> NormalizeSteps(List<PlaybookStepItem>? steps)
    {
        if (steps is null) return [];
        var list = new List<PlaybookStepItem>();
        var idx = 1;
        foreach (var s in steps)
        {
            if (string.IsNullOrWhiteSpace(s.Title) && string.IsNullOrWhiteSpace(s.Instruction) && string.IsNullOrWhiteSpace(s.SqlTemplate))
                continue;
            list.Add(new PlaybookStepItem
            {
                Order = idx++,
                Title = (s.Title ?? string.Empty).Trim(),
                Instruction = (s.Instruction ?? string.Empty).Trim(),
                SqlTemplate = (s.SqlTemplate ?? string.Empty).Trim()
            });
        }
        return list;
    }

    private static AgentPlaybookDto ToDto(Row r)
    {
        List<PlaybookStepItem> steps;
        try
        {
            steps = JsonSerializer.Deserialize<List<PlaybookStepItem>>(r.StepsJson, JsonOpts) ?? [];
        }
        catch
        {
            steps = [];
        }
        return new AgentPlaybookDto
        {
            Id = r.Id,
            Title = r.Title,
            Keywords = r.Keywords,
            Description = r.Description,
            Steps = steps,
            IsEnabled = r.IsEnabled == 1,
            UseCount = r.UseCount,
            UpdatedAt = r.UpdatedAt
        };
    }

    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
}
