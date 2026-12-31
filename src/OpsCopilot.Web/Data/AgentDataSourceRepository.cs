using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Data.SqlClient;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Data;

/// <summary>
/// 排查 Agent 业务数据源仓储：连接串使用 Windows DPAPI（当前用户）加密后存入本地 SQLite
/// </summary>
public class AgentDataSourceRepository(SqliteConnectionFactory connectionFactory)
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OpsCopilot.Agent.DataSource.v1");

    private sealed class Row
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Environment { get; set; } = string.Empty;
        public string ConnEncrypted { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string AllowedLinkedServers { get; set; } = string.Empty;
        public long IsDefault { get; set; }
        public string UpdatedAt { get; set; } = string.Empty;
    }

    private const string SelectColumns =
        "id, name, environment, conn_encrypted, description, allowed_linked_servers, is_default, updated_at";

    /// <summary>
    /// 获取数据源列表（不含密码）
    /// </summary>
    public async Task<List<AgentDataSourceViewDto>> GetAllViewAsync()
    {
        using var conn = connectionFactory.CreateConnection();
        var rows = await conn.QueryAsync<Row>(
            $"SELECT {SelectColumns} FROM agent_datasources ORDER BY is_default DESC, id;");

        return rows.Select(ToView).ToList();
    }

    /// <summary>
    /// 按 ID 获取数据源；ID 为空时返回默认数据源（没有默认则取第一个）
    /// </summary>
    public async Task<AgentDataSource?> GetForUseAsync(long? id)
    {
        using var conn = connectionFactory.CreateConnection();
        var row = id.HasValue
            ? await conn.QueryFirstOrDefaultAsync<Row>(
                $"SELECT {SelectColumns} FROM agent_datasources WHERE id = @Id;", new { Id = id.Value })
            : await conn.QueryFirstOrDefaultAsync<Row>(
                $"SELECT {SelectColumns} FROM agent_datasources ORDER BY is_default DESC, id LIMIT 1;");

        if (row is null) return null;

        return new AgentDataSource
        {
            Id = row.Id,
            Name = row.Name,
            Environment = row.Environment,
            ConnectionString = Decrypt(row.ConnEncrypted),
            Description = row.Description,
            AllowedLinkedServers = row.AllowedLinkedServers,
            IsDefault = row.IsDefault == 1
        };
    }

    public async Task<long> CreateAsync(AgentDataSourceUpsertRequest req)
    {
        using var conn = connectionFactory.CreateConnection();
        var now = Now();
        var hasAny = await conn.ExecuteScalarAsync<long>("SELECT COUNT(1) FROM agent_datasources;") > 0;
        var isDefault = req.IsDefault || !hasAny;

        if (isDefault)
            await conn.ExecuteAsync("UPDATE agent_datasources SET is_default = 0;");

        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO agent_datasources (name, environment, conn_encrypted, description, allowed_linked_servers, is_default, created_at, updated_at)
            VALUES (@Name, @Environment, @Conn, @Description, @AllowedLinkedServers, @IsDefault, @Now, @Now);
            SELECT last_insert_rowid();
            """, new
        {
            Name = req.Name.Trim(),
            Environment = string.IsNullOrWhiteSpace(req.Environment) ? "生产" : req.Environment.Trim(),
            Conn = Encrypt(req.ConnectionString.Trim()),
            Description = (req.Description ?? string.Empty).Trim(),
            AllowedLinkedServers = (req.AllowedLinkedServers ?? string.Empty).Trim(),
            IsDefault = isDefault ? 1 : 0,
            Now = now
        });
    }

    public async Task<bool> UpdateAsync(long id, AgentDataSourceUpsertRequest req)
    {
        using var conn = connectionFactory.CreateConnection();
        var exists = await conn.ExecuteScalarAsync<long>(
            "SELECT COUNT(1) FROM agent_datasources WHERE id = @Id;", new { Id = id }) > 0;
        if (!exists) return false;

        if (req.IsDefault)
            await conn.ExecuteAsync("UPDATE agent_datasources SET is_default = 0;");

        await conn.ExecuteAsync("""
            UPDATE agent_datasources SET
                name = @Name,
                environment = @Environment,
                description = @Description,
                allowed_linked_servers = @AllowedLinkedServers,
                is_default = CASE WHEN @IsDefault = 1 THEN 1 ELSE is_default END,
                updated_at = @Now
            WHERE id = @Id;
            """, new
        {
            Id = id,
            Name = req.Name.Trim(),
            Environment = string.IsNullOrWhiteSpace(req.Environment) ? "生产" : req.Environment.Trim(),
            Description = (req.Description ?? string.Empty).Trim(),
            AllowedLinkedServers = (req.AllowedLinkedServers ?? string.Empty).Trim(),
            IsDefault = req.IsDefault ? 1 : 0,
            Now = Now()
        });

        if (!string.IsNullOrWhiteSpace(req.ConnectionString))
        {
            await conn.ExecuteAsync(
                "UPDATE agent_datasources SET conn_encrypted = @Conn WHERE id = @Id;",
                new { Id = id, Conn = Encrypt(req.ConnectionString.Trim()) });
        }
        return true;
    }

    public async Task DeleteAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync("DELETE FROM agent_datasources WHERE id = @Id;", new { Id = id });
    }

    private static AgentDataSourceViewDto ToView(Row r)
    {
        var view = new AgentDataSourceViewDto
        {
            Id = r.Id,
            Name = r.Name,
            Environment = r.Environment,
            Description = r.Description,
            AllowedLinkedServers = r.AllowedLinkedServers,
            IsDefault = r.IsDefault == 1,
            UpdatedAt = r.UpdatedAt
        };

        try
        {
            var b = new SqlConnectionStringBuilder(Decrypt(r.ConnEncrypted));
            view.Server = b.DataSource;
            view.Database = b.InitialCatalog;
            view.UserId = b.IntegratedSecurity ? "(Windows 集成认证)" : b.UserID;
        }
        catch
        {
            view.Server = "(连接串无法解密，请重新填写)";
        }
        return view;
    }

    private static string Encrypt(string plain)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("数据源连接串加密依赖 Windows DPAPI，仅支持在 Windows 上运行");

        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(bytes);
    }

    private static string Decrypt(string cipher)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("数据源连接串解密依赖 Windows DPAPI，仅支持在 Windows 上运行");

        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(cipher), Entropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }

    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
}
