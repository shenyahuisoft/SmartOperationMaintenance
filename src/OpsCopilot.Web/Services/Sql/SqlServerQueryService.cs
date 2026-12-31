using System.Data;
using System.Diagnostics;
using System.Globalization;
using Dapper;
using Microsoft.Data.SqlClient;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Services.Sql;

public class TableColumnInfo
{
    public int ColumnId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string TypeName { get; set; } = string.Empty;
    public short MaxLength { get; set; }
    public byte Precision { get; set; }
    public byte Scale { get; set; }
    public bool IsNullable { get; set; }
    public bool IsIdentity { get; set; }
    public string? Description { get; set; }

    /// <summary>拼出 nvarchar(50) / decimal(18,2) 这样的完整类型</summary>
    public string FullType => TypeName.ToLowerInvariant() switch
    {
        "nvarchar" or "nchar" => MaxLength == -1 ? $"{TypeName}(max)" : $"{TypeName}({MaxLength / 2})",
        "varchar" or "char" or "varbinary" or "binary" => MaxLength == -1 ? $"{TypeName}(max)" : $"{TypeName}({MaxLength})",
        "decimal" or "numeric" => $"{TypeName}({Precision},{Scale})",
        _ => TypeName
    };
}

public class TableIndexInfo
{
    public string Name { get; set; } = string.Empty;
    public bool IsPrimaryKey { get; set; }
    public bool IsUnique { get; set; }
    public string Columns { get; set; } = string.Empty;
}

public class TableSchemaInfo
{
    public string ObjectName { get; set; } = string.Empty;
    public string TypeDesc { get; set; } = string.Empty;
    public string? Description { get; set; }
    public long? RowCount { get; set; }
    public List<TableColumnInfo> Columns { get; set; } = [];
    public List<TableIndexInfo> Indexes { get; set; } = [];
}

public class DbObjectDefinition
{
    public string TypeDesc { get; set; } = string.Empty;
    public string? Definition { get; set; }
}

public class DbObjectInfo
{
    public string SchemaName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string TypeDesc { get; set; } = string.Empty;
    public string? Description { get; set; }
    public long? RowCount { get; set; }
}

/// <summary>
/// 业务 SQL Server 只读访问服务：所有连接强制 ApplicationIntent=ReadOnly，
/// 查询在 READ UNCOMMITTED 事务中执行并始终回滚，避免阻塞生产业务。
/// </summary>
public class SqlServerQueryService(ILogger<SqlServerQueryService> logger)
{
    public const int CommandTimeoutSeconds = 15;
    public const int DefaultMaxRows = 200;
    private const int MaxCellLength = 2000;

    /// <summary>
    /// 测试连接并检查账号权限（若账号具备写权限会给出警告）
    /// </summary>
    public async Task<SqlConnectionTestResult> TestConnectionAsync(string rawConnectionString, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            await using var conn = new SqlConnection(BuildRuntimeConnectionString(rawConnectionString));
            await conn.OpenAsync(ct);

            var info = await conn.QueryFirstAsync(new CommandDefinition("""
                SELECT
                    CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(50)) AS Version,
                    DB_NAME() AS DbName,
                    SUSER_SNAME() AS LoginName,
                    ISNULL(IS_ROLEMEMBER('db_owner'), 0) AS IsOwner,
                    ISNULL(IS_ROLEMEMBER('db_datawriter'), 0) AS IsWriter,
                    ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'INSERT'), 0)
                      + ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'UPDATE'), 0)
                      + ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'DELETE'), 0) AS WritePerms,
                    ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION'), 0) AS CanViewDefinition
                """, commandTimeout: CommandTimeoutSeconds, cancellationToken: ct));

            sw.Stop();
            var canWrite = (int)info.IsOwner == 1 || (int)info.IsWriter == 1 || (int)info.WritePerms > 0;
            var msg = $"连接成功：数据库 {info.DbName}，账号 {info.LoginName}，SQL Server {info.Version}";
            if ((int)info.CanViewDefinition != 1)
                msg += "；⚠ 账号无 VIEW DEFINITION 权限，将无法读取存储过程/视图定义";
            if (canWrite)
                msg += "；⚠ 警告：该账号具备写权限，强烈建议改用只读账号！";
            else
                msg += "；✓ 已确认账号无写权限";

            return new SqlConnectionTestResult(true, msg, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new SqlConnectionTestResult(false, $"连接失败：{ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// 执行经过 SqlGuard 校验的只读查询，最多返回 maxRows 行
    /// </summary>
    public async Task<SqlQueryResult> ExecuteReadOnlyAsync(
        AgentDataSource ds, string sql, int maxRows = DefaultMaxRows, CancellationToken ct = default)
    {
        var guard = SqlGuard.Validate(sql, ds.GetAllowedLinkedServers());
        if (!guard.IsValid)
            throw new InvalidOperationException($"SQL 未通过安全校验：{guard.Message}");

        var result = new SqlQueryResult();
        var sw = Stopwatch.StartNew();

        await using var conn = new SqlConnection(BuildRuntimeConnectionString(ds.ConnectionString));
        await conn.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(IsolationLevel.ReadUncommitted, ct);

        try
        {
            await using (var pre = new SqlCommand("SET LOCK_TIMEOUT 5000;", conn, tx))
            {
                await pre.ExecuteNonQueryAsync(ct);
            }

            await using var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = CommandTimeoutSeconds };
            var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SingleResult, ct);
            try
            {
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    var name = reader.GetName(i);
                    result.Columns.Add(string.IsNullOrEmpty(name) ? $"(列{i + 1})" : name);
                }

                while (await reader.ReadAsync(ct))
                {
                    if (result.Rows.Count >= maxRows)
                    {
                        result.Truncated = true;
                        cmd.Cancel();
                        break;
                    }

                    var row = new List<string?>(reader.FieldCount);
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        row.Add(ReadCell(reader, i));
                    }
                    result.Rows.Add(row);
                }
            }
            finally
            {
                try { await reader.DisposeAsync(); } catch (SqlException) when (result.Truncated) { /* 主动取消剩余行引发的异常可忽略 */ }
            }
        }
        finally
        {
            try { await tx.RollbackAsync(CancellationToken.None); } catch { /* 连接已断开时忽略 */ }
        }

        sw.Stop();
        result.ElapsedMs = sw.ElapsedMilliseconds;
        logger.LogInformation("Agent 只读查询完成：数据源 {Ds}，返回 {Rows} 行，耗时 {Ms} ms，SQL：{Sql}",
            ds.Name, result.Rows.Count, result.ElapsedMs, sql);
        return result;
    }

    /// <summary>
    /// 按关键词模糊查找表、视图、存储过程、函数（匹配对象名或 MS_Description 说明）
    /// </summary>
    public async Task<List<DbObjectInfo>> ListObjectsAsync(AgentDataSource ds, string keyword, CancellationToken ct = default)
    {
        var terms = keyword
            .Split([' ', ',', '，', ';', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(5)
            .ToList();

        var p = new DynamicParameters();
        var conditions = new List<string>();
        for (var i = 0; i < terms.Count; i++)
        {
            conditions.Add($"(o.name LIKE @k{i} OR CAST(ep.value AS nvarchar(500)) LIKE @k{i})");
            p.Add($"k{i}", $"%{EscapeLike(terms[i])}%");
        }
        var where = conditions.Count > 0 ? "AND (" + string.Join(" OR ", conditions) + ")" : string.Empty;

        var sql = $"""
            SELECT TOP 60
                s.name AS SchemaName,
                o.name AS Name,
                o.type_desc AS TypeDesc,
                CAST(ep.value AS nvarchar(500)) AS Description,
                (SELECT SUM(pt.rows) FROM sys.partitions pt WHERE pt.object_id = o.object_id AND pt.index_id IN (0, 1)) AS [RowCount]
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            LEFT JOIN sys.extended_properties ep
                ON ep.class = 1 AND ep.major_id = o.object_id AND ep.minor_id = 0 AND ep.name = 'MS_Description'
            WHERE o.type IN ('U', 'V', 'P', 'FN', 'IF', 'TF') AND o.is_ms_shipped = 0 {where}
            ORDER BY CASE o.type WHEN 'U' THEN 0 WHEN 'V' THEN 1 ELSE 2 END, o.name
            """;

        await using var conn = await OpenAsync(ds, ct);
        var rows = await conn.QueryAsync<DbObjectInfo>(
            new CommandDefinition(sql, p, commandTimeout: CommandTimeoutSeconds, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>
    /// 读取表/视图结构：字段、类型、MS_Description 说明、索引、行数
    /// </summary>
    public async Task<TableSchemaInfo?> GetTableSchemaAsync(AgentDataSource ds, string objectName, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ds, ct);
        var args = new { Name = objectName.Trim() };

        var head = await conn.QueryFirstOrDefaultAsync<TableSchemaInfo>(new CommandDefinition("""
            SELECT
                s.name + '.' + o.name AS ObjectName,
                o.type_desc AS TypeDesc,
                CAST(ep.value AS nvarchar(500)) AS Description,
                (SELECT SUM(pt.rows) FROM sys.partitions pt WHERE pt.object_id = o.object_id AND pt.index_id IN (0, 1)) AS [RowCount]
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            LEFT JOIN sys.extended_properties ep
                ON ep.class = 1 AND ep.major_id = o.object_id AND ep.minor_id = 0 AND ep.name = 'MS_Description'
            WHERE o.object_id = OBJECT_ID(@Name);
            """, args, commandTimeout: CommandTimeoutSeconds, cancellationToken: ct));

        if (head is null) return null;

        head.Columns = (await conn.QueryAsync<TableColumnInfo>(new CommandDefinition("""
            SELECT
                c.column_id AS ColumnId,
                c.name AS Name,
                t.name AS TypeName,
                c.max_length AS MaxLength,
                c.precision AS Precision,
                c.scale AS Scale,
                c.is_nullable AS IsNullable,
                c.is_identity AS IsIdentity,
                CAST(ep.value AS nvarchar(500)) AS Description
            FROM sys.columns c
            JOIN sys.types t ON t.user_type_id = c.user_type_id
            LEFT JOIN sys.extended_properties ep
                ON ep.class = 1 AND ep.major_id = c.object_id AND ep.minor_id = c.column_id AND ep.name = 'MS_Description'
            WHERE c.object_id = OBJECT_ID(@Name)
            ORDER BY c.column_id;
            """, args, commandTimeout: CommandTimeoutSeconds, cancellationToken: ct))).ToList();

        head.Indexes = (await conn.QueryAsync<TableIndexInfo>(new CommandDefinition("""
            SELECT
                i.name AS Name,
                i.is_primary_key AS IsPrimaryKey,
                i.is_unique AS IsUnique,
                STUFF((
                    SELECT ',' + c.name
                    FROM sys.index_columns ic
                    JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                    WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
                    ORDER BY ic.key_ordinal
                    FOR XML PATH('')), 1, 1, '') AS Columns
            FROM sys.indexes i
            WHERE i.object_id = OBJECT_ID(@Name) AND i.type > 0 AND i.name IS NOT NULL
            ORDER BY i.is_primary_key DESC, i.name;
            """, args, commandTimeout: CommandTimeoutSeconds, cancellationToken: ct))).ToList();

        return head;
    }

    /// <summary>
    /// 读取存储过程、函数、视图、触发器的定义源码
    /// </summary>
    public async Task<DbObjectDefinition?> GetObjectDefinitionAsync(
        AgentDataSource ds, string objectName, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ds, ct);
        var row = await conn.QueryFirstOrDefaultAsync<DbObjectDefinition>(new CommandDefinition("""
            SELECT o.type_desc AS TypeDesc, OBJECT_DEFINITION(o.object_id) AS Definition
            FROM sys.objects o
            WHERE o.object_id = OBJECT_ID(@Name);
            """, new { Name = objectName.Trim() }, commandTimeout: CommandTimeoutSeconds, cancellationToken: ct));
        return row;
    }

    /// <summary>
    /// 规范化连接串：强制只读意图、标记应用名，未显式配置时信任服务器证书并缩短连接超时
    /// </summary>
    public static string BuildRuntimeConnectionString(string raw)
    {
        var b = new SqlConnectionStringBuilder(raw)
        {
            ApplicationIntent = ApplicationIntent.ReadOnly,
            ApplicationName = "OpsCopilot-Agent",
            MultipleActiveResultSets = false
        };

        if (!ContainsKey(raw, "TrustServerCertificate", "Trust Server Certificate"))
            b.TrustServerCertificate = true;
        if (!ContainsKey(raw, "Connect Timeout", "Connection Timeout", "Timeout"))
            b.ConnectTimeout = 10;

        return b.ConnectionString;
    }

    private static async Task<SqlConnection> OpenAsync(AgentDataSource ds, CancellationToken ct)
    {
        var conn = new SqlConnection(BuildRuntimeConnectionString(ds.ConnectionString));
        await conn.OpenAsync(ct);
        return conn;
    }

    private static bool ContainsKey(string raw, params string[] keys) =>
        keys.Any(k => raw.Contains(k, StringComparison.OrdinalIgnoreCase));

    private static string EscapeLike(string s) =>
        s.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");

    private static string? ReadCell(SqlDataReader reader, int i)
    {
        try
        {
            if (reader.IsDBNull(i)) return null;
            var v = reader.GetValue(i);
            return v switch
            {
                DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                DateTimeOffset o => o.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture),
                bool b => b ? "1" : "0",
                byte[] bytes => $"0x{Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 16)))}{(bytes.Length > 16 ? "…" : "")} ({bytes.Length} bytes)",
                string s => s.Length > MaxCellLength ? s[..MaxCellLength] + "…(已截断)" : s,
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => v.ToString()
            };
        }
        catch (Exception ex)
        {
            return $"<无法读取：{ex.GetType().Name}>";
        }
    }
}
