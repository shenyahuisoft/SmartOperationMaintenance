using Dapper;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Data;

public class WeComBotRepository(SqliteConnectionFactory connectionFactory)
{
    public async Task<List<WeComBot>> GetAllAsync()
    {
        using var conn = connectionFactory.CreateConnection();
        var list = await conn.QueryAsync<WeComBot>(
            "SELECT id, name, webhook_url, is_default, created_at FROM wecom_bots ORDER BY is_default DESC, id ASC;");
        return list.ToList();
    }

    public async Task<WeComBot?> GetByIdAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<WeComBot>(
            "SELECT id, name, webhook_url, is_default, created_at FROM wecom_bots WHERE id = @Id;",
            new { Id = id });
    }

    public async Task<long> CreateAsync(WeComBotUpsertRequest req)
    {
        using var conn = connectionFactory.CreateConnection();
        using var tx = conn.BeginTransaction();
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        if (req.IsDefault)
        {
            await conn.ExecuteAsync("UPDATE wecom_bots SET is_default = 0;", transaction: tx);
        }

        const string sql = """
            INSERT INTO wecom_bots (name, webhook_url, is_default, created_at)
            VALUES (@Name, @WebhookUrl, @IsDefault, @Now);
            SELECT last_insert_rowid();
            """;

        var id = await conn.ExecuteScalarAsync<long>(sql, new
        {
            Name = req.Name.Trim(),
            WebhookUrl = NormalizeWebhookUrl(req.WebhookUrl),
            IsDefault = req.IsDefault ? 1 : 0,
            Now = now
        }, tx);

        tx.Commit();
        return id;
    }

    public async Task<bool> SetDefaultAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        using var tx = conn.BeginTransaction();
        await conn.ExecuteAsync("UPDATE wecom_bots SET is_default = 0;", transaction: tx);
        var affected = await conn.ExecuteAsync(
            "UPDATE wecom_bots SET is_default = 1 WHERE id = @Id;",
            new { Id = id },
            tx);
        tx.Commit();
        return affected > 0;
    }

    public async Task<bool> DeleteAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        var affected = await conn.ExecuteAsync("DELETE FROM wecom_bots WHERE id = @Id;", new { Id = id });
        return affected > 0;
    }

    public static string NormalizeWebhookUrl(string raw)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        // 如果用户只填了 key / 机器人 ID，自动补全为企业微信标准 Webhook 地址
        return $"https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key={trimmed}";
    }
}
