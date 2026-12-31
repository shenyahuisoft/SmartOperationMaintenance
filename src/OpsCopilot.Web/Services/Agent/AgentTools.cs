using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;
using OpsCopilot.Web.Services.Sql;

namespace OpsCopilot.Web.Services.Agent;

/// <summary>
/// 检索预设排查剧本（SOP）
/// </summary>
public class SearchPlaybooksTool(AgentPlaybookRepository playbookRepository) : IAgentTool
{
    public string Name => "search_playbooks";
    public string Title => "检索排查剧本";
    public string Description =>
        "在运维工程师维护的标准排查剧本（SOP）中检索匹配场景与固定排查步骤（含顺序和 SQL 模板）。命中后应优先按剧本步骤逐项排查。";

    public JsonObject Parameters => JsonNode.Parse("""
        {
          "type": "object",
          "properties": {
            "query": { "type": "string", "description": "故障关键词或业务场景描述" }
          },
          "required": ["query"]
        }
        """)!.AsObject();

    public async Task<AgentToolResult> ExecuteAsync(JsonElement args, AgentToolContext ctx, CancellationToken ct)
    {
        var query = args.GetString("query");
        if (string.IsNullOrWhiteSpace(query))
            return AgentToolResult.Fail("参数 query 不能为空");

        var list = await playbookRepository.SearchEnabledAsync(query, ctx.SystemName, topK: 3);
        if (list.Count == 0)
            return new AgentToolResult(true, "未命中标准排查剧本，请继续按常规工具排查。", "未命中排查剧本");

        var sb = new StringBuilder();
        foreach (var pb in list)
        {
            sb.AppendLine($"[剧本 ID:{pb.Id}] {pb.Title}（关键词：{pb.Keywords}）");
            if (!string.IsNullOrWhiteSpace(pb.Description))
                sb.AppendLine($"适用场景：{pb.Description}");
            foreach (var st in pb.Steps)
            {
                sb.AppendLine($"  步骤 {st.Order}：{st.Title}");
                if (!string.IsNullOrWhiteSpace(st.Instruction))
                    sb.AppendLine($"    说明：{st.Instruction}");
                if (!string.IsNullOrWhiteSpace(st.SqlTemplate))
                    sb.AppendLine($"    参考 SQL：{st.SqlTemplate}");
            }
            sb.AppendLine("---");
        }

        var display = new
        {
            kind = "cards",
            items = list.Select(p => new { id = p.Id, title = $"{p.Title}（{p.Steps.Count} 步）", category = "排查剧本", score = p.UseCount })
        };
        return new AgentToolResult(true, sb.ToString().Truncate(10000), $"命中 {list.Count} 个排查剧本", display);
    }
}

/// <summary>
/// 检索本地运维知识库（按目标系统分类隔离检索历史经验与排查 SQL）
/// </summary>
public class SearchKnowledgeTool(
    KnowledgeSearchService searchService,
    KnowledgeRepository knowledgeRepository) : IAgentTool
{
    public string Name => "search_knowledge";
    public string Title => "检索知识库";
    public string Description =>
        "在当前排查系统对应的本地知识库中检索相似问题，返回根因备忘（常含排查 SQL、涉及的表）和标准处理方案。排查开始时应优先调用。";

    public JsonObject Parameters => JsonNode.Parse("""
        {
          "type": "object",
          "properties": {
            "query": { "type": "string", "description": "检索关键词或问题描述，如报错原文、业务名词" }
          },
          "required": ["query"]
        }
        """)!.AsObject();

    public async Task<AgentToolResult> ExecuteAsync(JsonElement args, AgentToolContext ctx, CancellationToken ct)
    {
        var query = args.GetString("query");
        if (string.IsNullOrWhiteSpace(query))
            return AgentToolResult.Fail("参数 query 不能为空");

        var results = new List<KnowledgeSearchResult>();
        if (!string.IsNullOrWhiteSpace(ctx.SystemName))
        {
            var cats = await knowledgeRepository.GetDistinctCategoriesAsync();
            var matchedCats = cats
                .Where(c => c.Equals(ctx.SystemName, StringComparison.OrdinalIgnoreCase)
                         || c.Contains(ctx.SystemName, StringComparison.OrdinalIgnoreCase)
                         || ctx.SystemName.Contains(c, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var cat in matchedCats)
            {
                results.AddRange(await searchService.SearchAsync(query, cat, topK: 5));
            }
            results = results
                .GroupBy(r => r.Item.Id)
                .Select(g => g.OrderByDescending(x => x.Score).First())
                .OrderByDescending(r => r.Score)
                .Take(5)
                .ToList();

            if (results.Count == 0)
            {
                return new AgentToolResult(true,
                    $"在「{ctx.SystemName}」系统对应的知识库分类中未找到相关记录（已按系统隔离，未混用其他系统资料），请直接从该系统的数据库排查。",
                    $"「{ctx.SystemName}」知识库未命中");
            }
        }
        else
        {
            results = await searchService.SearchAsync(query, null, topK: 5);
            if (results.Count == 0)
                return new AgentToolResult(true, "知识库中没有找到相关记录，请直接从数据库排查。", "未命中知识卡");
        }

        var sb = new StringBuilder();
        foreach (var r in results)
        {
            var it = r.Item;
            sb.AppendLine($"[知识卡 ID:{it.Id}] 【{it.Category}】{it.Title}（匹配度 {r.Score:0.0}）");
            if (!string.IsNullOrWhiteSpace(it.Keywords)) sb.AppendLine($"关键词：{it.Keywords.Truncate(200)}");
            if (!string.IsNullOrWhiteSpace(it.RootCauseNotes)) sb.AppendLine($"内部根因/排查备忘：{it.RootCauseNotes.Truncate(1500)}");
            sb.AppendLine($"标准处理方案：{it.StandardReply.Truncate(600)}");
            sb.AppendLine("---");
        }

        var display = new
        {
            kind = "cards",
            items = results.Select(r => new { id = r.Item.Id, title = r.Item.Title, category = r.Item.Category, score = Math.Round(r.Score, 1) })
        };
        return new AgentToolResult(true, sb.ToString(), $"命中 {results.Count} 张知识卡", display);
    }
}

/// <summary>
/// 按关键词查找数据库中的表、视图、存储过程、函数
/// </summary>
public class ListDbObjectsTool(SqlServerQueryService sqlService) : IAgentTool
{
    public string Name => "list_db_objects";
    public string Title => "查找数据库对象";
    public string Description =>
        "按关键词模糊查找业务库中的表、视图、存储过程、函数（同时匹配对象名和 MS_Description 中文说明），返回对象名、类型、行数、说明。不确定表名时使用，可传多个关键词用空格分隔。";

    public JsonObject Parameters => JsonNode.Parse("""
        {
          "type": "object",
          "properties": {
            "keyword": { "type": "string", "description": "关键词，多个用空格分隔，如：Order 订单 Staff" }
          },
          "required": ["keyword"]
        }
        """)!.AsObject();

    public async Task<AgentToolResult> ExecuteAsync(JsonElement args, AgentToolContext ctx, CancellationToken ct)
    {
        var keyword = args.GetString("keyword");
        if (string.IsNullOrWhiteSpace(keyword))
            return AgentToolResult.Fail("参数 keyword 不能为空");

        var list = await sqlService.ListObjectsAsync(ctx.DataSource, keyword, ct);
        if (list.Count == 0)
            return new AgentToolResult(true, $"没有找到名称或说明包含「{keyword}」的对象，请换个关键词（英文缩写、表名片段）再试。", "未找到匹配对象");

        var sb = new StringBuilder("对象名 | 类型 | 行数 | 说明\n");
        foreach (var o in list)
            sb.AppendLine($"{o.SchemaName}.{o.Name} | {o.TypeDesc} | {o.RowCount?.ToString() ?? "-"} | {o.Description}");

        var display = new
        {
            kind = "table",
            columns = new[] { "对象", "类型", "行数", "说明" },
            rows = list.Select(o => new[] { $"{o.SchemaName}.{o.Name}", o.TypeDesc, o.RowCount?.ToString() ?? "", o.Description ?? "" })
        };
        return new AgentToolResult(true, sb.ToString(), $"找到 {list.Count} 个对象", display, RowCount: list.Count);
    }
}

/// <summary>
/// 查看表/视图结构
/// </summary>
public class GetTableSchemaTool(SqlServerQueryService sqlService) : IAgentTool
{
    public string Name => "get_table_schema";
    public string Title => "查看表结构";
    public string Description =>
        "查看表或视图的字段（名称、类型、可空、中文说明）、主键与索引、大致行数。编写 SQL 之前必须先调用以确认字段名，避免臆造字段。";

    public JsonObject Parameters => JsonNode.Parse("""
        {
          "type": "object",
          "properties": {
            "table": { "type": "string", "description": "表名或视图名，可带架构，如 dbo.b_Staff" }
          },
          "required": ["table"]
        }
        """)!.AsObject();

    public async Task<AgentToolResult> ExecuteAsync(JsonElement args, AgentToolContext ctx, CancellationToken ct)
    {
        var table = args.GetString("table");
        if (string.IsNullOrWhiteSpace(table))
            return AgentToolResult.Fail("参数 table 不能为空");

        var schema = await sqlService.GetTableSchemaAsync(ctx.DataSource, table, ct);
        if (schema is null)
            return AgentToolResult.Fail($"对象「{table}」不存在，请先用 list_db_objects 查找正确的名称。");

        var sb = new StringBuilder();
        sb.AppendLine($"{schema.ObjectName}（{schema.TypeDesc}，约 {schema.RowCount?.ToString() ?? "未知"} 行）{schema.Description}");
        var pkCols = schema.Indexes.FirstOrDefault(i => i.IsPrimaryKey)?.Columns.Split(',').ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        sb.AppendLine("字段：");
        foreach (var c in schema.Columns)
        {
            var flags = new List<string> { c.IsNullable ? "NULL" : "NOT NULL" };
            if (pkCols.Contains(c.Name)) flags.Add("PK");
            if (c.IsIdentity) flags.Add("IDENTITY");
            sb.AppendLine($"- {c.Name} {c.FullType} {string.Join(" ", flags)}{(string.IsNullOrWhiteSpace(c.Description) ? "" : " -- " + c.Description)}");
        }
        if (schema.Indexes.Count > 0)
        {
            sb.AppendLine("索引：");
            foreach (var i in schema.Indexes)
                sb.AppendLine($"- {i.Name}{(i.IsPrimaryKey ? "（主键）" : i.IsUnique ? "（唯一）" : "")}：{i.Columns}");
        }

        var display = new
        {
            kind = "table",
            caption = $"{schema.ObjectName}（约 {schema.RowCount?.ToString() ?? "?"} 行）{schema.Description}",
            columns = new[] { "字段", "类型", "可空", "说明" },
            rows = schema.Columns.Select(c => new[]
            {
                pkCols.Contains(c.Name) ? $"🔑 {c.Name}" : c.Name,
                c.FullType,
                c.IsNullable ? "是" : "否",
                c.Description ?? ""
            })
        };
        return new AgentToolResult(true, sb.ToString().Truncate(12000),
            $"{schema.ObjectName}：{schema.Columns.Count} 个字段，约 {schema.RowCount?.ToString() ?? "?"} 行", display);
    }
}

/// <summary>
/// 查看存储过程、函数、视图、触发器的定义
/// </summary>
public class GetObjectDefinitionTool(SqlServerQueryService sqlService) : IAgentTool
{
    public string Name => "get_object_definition";
    public string Title => "查看对象定义";
    public string Description => "查看存储过程、函数、视图、触发器的 T-SQL 定义源码，用于理解业务逻辑。";

    public JsonObject Parameters => JsonNode.Parse("""
        {
          "type": "object",
          "properties": {
            "name": { "type": "string", "description": "对象名，可带架构，如 dbo.f_Get_SuddenInspectionList" }
          },
          "required": ["name"]
        }
        """)!.AsObject();

    public async Task<AgentToolResult> ExecuteAsync(JsonElement args, AgentToolContext ctx, CancellationToken ct)
    {
        var name = args.GetString("name");
        if (string.IsNullOrWhiteSpace(name))
            return AgentToolResult.Fail("参数 name 不能为空");

        var def = await sqlService.GetObjectDefinitionAsync(ctx.DataSource, name, ct);
        if (def is null)
            return AgentToolResult.Fail($"对象「{name}」不存在，请先用 list_db_objects 查找正确的名称。");
        if (string.IsNullOrWhiteSpace(def.Definition))
            return AgentToolResult.Fail($"对象「{name}」（{def.TypeDesc}）没有可读取的定义（可能是表，或已加密）。");

        var display = new { kind = "code", text = def.Definition.Truncate(30000) };
        return new AgentToolResult(true, $"{name}（{def.TypeDesc}）定义：\n{def.Definition.Truncate(15000)}",
            $"{def.TypeDesc}，{def.Definition.Length} 字符", display);
    }
}

/// <summary>
/// 执行只读 SQL（安全校验 + 人工确认）
/// </summary>
public class ExecuteSqlTool(SqlServerQueryService sqlService, AgentConfirmationHub hub) : IAgentTool
{
    private const int MaxRowsToModel = 50;
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromMinutes(15);

    public string Name => "execute_sql";
    public string Title => "执行 SQL";
    public string Description =>
        "在业务库上执行一条只读 SELECT 查询以获取证据（执行前会由运维工程师人工确认，可能被修改或拒绝）。只允许单条 SELECT/CTE，必须带 WHERE 或 TOP，最多返回 200 行。";

    public JsonObject Parameters => JsonNode.Parse("""
        {
          "type": "object",
          "properties": {
            "sql": { "type": "string", "description": "完整的单条 T-SQL SELECT 语句" },
            "purpose": { "type": "string", "description": "这条 SQL 要验证什么（一句话，展示给运维工程师确认）" }
          },
          "required": ["sql", "purpose"]
        }
        """)!.AsObject();

    public async Task<AgentToolResult> ExecuteAsync(JsonElement args, AgentToolContext ctx, CancellationToken ct)
    {
        var sql = args.GetString("sql");
        var purpose = args.GetString("purpose");

        var allowedLinked = ctx.DataSource.GetAllowedLinkedServers();
        var guard = SqlGuard.Validate(sql, allowedLinked);
        if (!guard.IsValid)
            return new AgentToolResult(false, $"SQL 未通过安全校验，未执行：{guard.Message}。请改写为单条只读 SELECT。",
                $"安全校验拦截：{guard.Message}", Sql: sql);

        await ctx.Emit(new { type = "confirm_required", stepId = ctx.StepId, sql, purpose });
        var decision = await hub.WaitAsync(ctx.RunId, ctx.StepId, ConfirmTimeout, ct);
        await ctx.Emit(new { type = "confirm_resolved", stepId = ctx.StepId, approved = decision.Approved });

        if (!decision.Approved)
        {
            var reason = string.IsNullOrWhiteSpace(decision.Reason) ? "" : $"原因：{decision.Reason}。";
            return new AgentToolResult(false,
                $"运维工程师拒绝执行这条 SQL。{reason}请根据原因调整查询，或基于已有信息继续分析。",
                $"已跳过（{(string.IsNullOrWhiteSpace(decision.Reason) ? "人工拒绝" : decision.Reason)}）", Sql: sql);
        }

        var editedNote = string.Empty;
        if (!string.IsNullOrWhiteSpace(decision.Sql) && decision.Sql.Trim() != sql.Trim())
        {
            var editedGuard = SqlGuard.Validate(decision.Sql, allowedLinked);
            if (!editedGuard.IsValid)
                return new AgentToolResult(false, $"运维工程师修改后的 SQL 未通过安全校验：{editedGuard.Message}",
                    $"修改后的 SQL 被拦截：{editedGuard.Message}", Sql: decision.Sql);

            sql = decision.Sql.Trim();
            editedNote = $"（注意：运维工程师将 SQL 修改为：\n{sql}\n）\n";
        }

        SqlQueryResult result;
        try
        {
            result = await sqlService.ExecuteReadOnlyAsync(ctx.DataSource, sql, SqlServerQueryService.DefaultMaxRows, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new AgentToolResult(false, $"{editedNote}SQL 执行失败：{ex.Message}", $"执行失败：{ex.Message.Truncate(200)}", Sql: sql);
        }

        var sb = new StringBuilder(editedNote);
        sb.Append($"执行成功，返回 {result.Rows.Count} 行");
        if (result.Truncated) sb.Append($"（结果超过 {SqlServerQueryService.DefaultMaxRows} 行已截断，请加更精确的条件）");
        sb.AppendLine($"，耗时 {result.ElapsedMs} ms。");

        if (result.Rows.Count > 0)
        {
            sb.AppendLine(string.Join(" | ", result.Columns));
            foreach (var row in result.Rows.Take(MaxRowsToModel))
                sb.AppendLine(string.Join(" | ", row.Select(v => v is null ? "NULL" : v.Replace("\r", " ").Replace("\n", " ").Truncate(200))));
            if (result.Rows.Count > MaxRowsToModel)
                sb.AppendLine($"…其余 {result.Rows.Count - MaxRowsToModel} 行未展示给你（运维工程师界面可见），如需细看请加条件或聚合。");
        }

        var display = new
        {
            kind = "table",
            columns = result.Columns,
            rows = result.Rows,
            truncated = result.Truncated
        };
        var summary = $"返回 {result.Rows.Count} 行{(result.Truncated ? "（已截断）" : "")}，耗时 {result.ElapsedMs} ms";
        return new AgentToolResult(true, sb.ToString().Truncate(14000), summary, display, sql, result.Rows.Count, result.ElapsedMs);
    }
}
