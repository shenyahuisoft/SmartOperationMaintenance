using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace OpsCopilot.Web.Services.Sql;

/// <summary>
/// SQL 安全校验结果
/// </summary>
public record SqlGuardResult(bool IsValid, string Message)
{
    public static SqlGuardResult Ok() => new(true, "校验通过");
    public static SqlGuardResult Fail(string msg) => new(false, msg);
}

/// <summary>
/// 基于微软官方 T-SQL 解析器的 SQL 安全护栏：只放行单条只读 SELECT（可带 CTE）。
/// 这是只读账号之外的第二道防线，不能替代数据库层面的只读权限。
/// </summary>
public static class SqlGuard
{
    public const int MaxSqlLength = 20000;

    /// <summary>
    /// 校验 SQL 是否为允许执行的单条只读查询（可按数据源白名单放行指定链接服务器的只读查询）
    /// </summary>
    public static SqlGuardResult Validate(string? sql, IReadOnlySet<string>? allowedLinkedServers = null)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return SqlGuardResult.Fail("SQL 为空");

        if (sql.Length > MaxSqlLength)
            return SqlGuardResult.Fail($"SQL 过长（超过 {MaxSqlLength} 字符）");

        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        TSqlFragment fragment;
        IList<ParseError> errors;
        using (var reader = new StringReader(sql))
        {
            fragment = parser.Parse(reader, out errors);
        }

        if (errors.Count > 0)
        {
            var e = errors[0];
            return SqlGuardResult.Fail($"SQL 语法错误（第 {e.Line} 行第 {e.Column} 列）：{e.Message}");
        }

        if (fragment is not TSqlScript script)
            return SqlGuardResult.Fail("无法识别的 SQL 结构");

        var statements = script.Batches.SelectMany(b => b.Statements).ToList();
        if (statements.Count == 0)
            return SqlGuardResult.Fail("未包含任何 SQL 语句");
        if (statements.Count > 1)
            return SqlGuardResult.Fail($"只允许执行单条语句，当前包含 {statements.Count} 条");

        if (statements[0] is not SelectStatement select)
            return SqlGuardResult.Fail($"只允许执行 SELECT 查询，当前语句类型为 {statements[0].GetType().Name.Replace("Statement", "")}");

        if (select.Into is not null)
            return SqlGuardResult.Fail("禁止使用 SELECT ... INTO（会创建新表）");

        var visitor = new DangerousNodeVisitor(allowedLinkedServers);
        fragment.Accept(visitor);
        if (visitor.Violation is not null)
            return SqlGuardResult.Fail(visitor.Violation);

        return SqlGuardResult.Ok();
    }

    /// <summary>
    /// 遍历语法树，拦截 SELECT 中可能产生副作用或越权访问的写法
    /// </summary>
    private sealed class DangerousNodeVisitor(IReadOnlySet<string>? allowedLinkedServers) : TSqlFragmentVisitor
    {
        public string? Violation { get; private set; }

        private void Flag(string msg) => Violation ??= msg;

        public override void Visit(OpenRowsetTableReference node) => Flag("禁止使用 OPENROWSET");
        public override void Visit(BulkOpenRowset node) => Flag("禁止使用 OPENROWSET(BULK ...)");
        public override void Visit(InternalOpenRowset node) => Flag("禁止使用 OPENROWSET");
        public override void Visit(OpenQueryTableReference node) => Flag("禁止使用 OPENQUERY");
        public override void Visit(AdHocTableReference node) => Flag("禁止使用 OPENDATASOURCE");
        public override void Visit(NextValueForExpression node) => Flag("禁止使用 NEXT VALUE FOR（会推进序列值）");

        public override void Visit(SchemaObjectName node)
        {
            if (node.ServerIdentifier is not null)
            {
                var server = node.ServerIdentifier.Value;
                if (allowedLinkedServers is null || !allowedLinkedServers.Contains(server))
                    Flag($"禁止通过未授权的链接服务器（{server}）访问其他服务器");
            }
        }

        public override void Visit(FunctionCall node)
        {
            var name = node.FunctionName?.Value ?? string.Empty;
            if (IsSystemProc(name))
                Flag($"禁止调用系统过程/扩展过程：{name}");
        }

        public override void Visit(SchemaObjectFunctionTableReference node)
        {
            var name = node.SchemaObject?.BaseIdentifier?.Value ?? string.Empty;
            if (IsSystemProc(name))
                Flag($"禁止调用系统过程/扩展过程：{name}");
        }

        private static bool IsSystemProc(string name) =>
            name.StartsWith("xp_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("sp_", StringComparison.OrdinalIgnoreCase);
    }
}
