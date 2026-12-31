using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Services.Agent;

/// <summary>
/// 智能排查 Agent：基于 DeepSeek Function Calling 的「思考 → 调用工具 → 观察结果」循环
/// </summary>
public class AgentService(
    DeepSeekService deepSeekService,
    AgentDataSourceRepository dataSourceRepository,
    AgentRunRepository runRepository,
    AgentPlaybookRepository playbookRepository,
    AgentFollowUpHub followUpHub,
    IEnumerable<IAgentTool> tools,
    ILogger<AgentService> logger)
{
    public const int MaxSteps = 15;

    private static readonly JsonSerializerOptions ArgsJsonOpts = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    /// <summary>
    /// 执行一次完整排查，过程事件通过 emit 实时推送给前端（SSE）
    /// </summary>
    public async Task RunAsync(AgentRunRequest req, Func<object, Task> emit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.SystemName))
            throw new InvalidOperationException("请先填写或选择需要排查的系统名称。");
        if (!req.DataSourceId.HasValue || req.DataSourceId.Value <= 0)
            throw new InvalidOperationException("请先选择需要连接的业务数据库。");

        var ds = await dataSourceRepository.GetForUseAsync(req.DataSourceId)
                 ?? throw new InvalidOperationException("未找到所选业务数据源，请检查数据源设置。");

        var systemName = req.SystemName.Trim();
        var toolMap = tools.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        var toolDefs = new JsonArray(tools.Select(t => (JsonNode)t.ToToolDefinition()).ToArray());

        var runId = Guid.NewGuid().ToString("N")[..16];
        await runRepository.CreateRunAsync(runId, $"[{systemName}] {req.Question.Trim()}", ds.Id);
        await emit(new { type = "run", runId, systemName, dataSource = $"{ds.Name}（{ds.Environment}）" });

        AgentPlaybookDto? selectedPlaybook = null;
        if (req.PlaybookId.HasValue)
        {
            selectedPlaybook = await playbookRepository.GetByIdAsync(req.PlaybookId.Value);
            if (selectedPlaybook is not null)
                await playbookRepository.IncrementUseAsync(selectedPlaybook.Id);
        }

        var userPrompt = $"【排查系统】：{systemName}\n【问题描述】：{req.Question.Trim()}";
        if (!string.IsNullOrWhiteSpace(req.ContinueFromRunId))
        {
            var prev = await runRepository.GetRunDetailAsync(req.ContinueFromRunId.Trim());
            if (prev is not null)
            {
                var prevSb = new System.Text.StringBuilder();
                prevSb.AppendLine($"以下是上一轮排查（RunID: {prev.Id}）的已有记录，请在此基础上结合本次补充条件继续排查，避免重复已经查过的无效步骤：");
                prevSb.AppendLine($"原问题：{prev.Question}");
                foreach (var st in prev.Steps.TakeLast(12))
                {
                    prevSb.AppendLine($"- [{st.ToolName}] {st.Summary}{(string.IsNullOrWhiteSpace(st.SqlText) ? "" : $" | SQL: {st.SqlText}")}");
                }
                if (!string.IsNullOrWhiteSpace(prev.FinalAnswer))
                    prevSb.AppendLine($"上一轮结论摘要：\n{prev.FinalAnswer.Truncate(1500)}");
                prevSb.AppendLine();
                prevSb.AppendLine($"【本次用户补充的新条件/追问】：{req.Question.Trim()}");
                userPrompt = prevSb.ToString();
            }
        }

        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = BuildSystemPrompt(ds, systemName, selectedPlaybook) },
            new JsonObject { ["role"] = "user", ["content"] = userPrompt }
        };

        string? finalAnswer = null;
        var status = "done";

        try
        {
            for (var step = 1; step <= MaxSteps && finalAnswer is null; step++)
            {
                await DrainFollowUpsAsync(runId, messages, emit);
                await emit(new { type = "thinking", step });
                var message = await deepSeekService.ChatWithToolsAsync(messages, toolDefs, ct);
                messages.Add(message);

                var content = message["content"]?.GetValueKind() == JsonValueKind.String
                    ? message["content"]!.GetValue<string>()
                    : null;
                var toolCalls = message["tool_calls"] as JsonArray;

                if (toolCalls is null || toolCalls.Count == 0)
                {
                    // 如果模型正准备结束，但用户刚刚又补充了条件，则继续排查而不直接结束
                    if (await DrainFollowUpsAsync(runId, messages, emit) > 0)
                        continue;

                    finalAnswer = content ?? string.Empty;
                    break;
                }

                if (!string.IsNullOrWhiteSpace(content))
                    await emit(new { type = "thought", step, content });

                for (var i = 0; i < toolCalls.Count; i++)
                {
                    var call = toolCalls[i]!;
                    var callId = call["id"]?.GetValue<string>() ?? $"call_{step}_{i}";
                    var name = call["function"]?["name"]?.GetValue<string>() ?? string.Empty;
                    var argsText = call["function"]?["arguments"]?.GetValue<string>() ?? "{}";
                    var stepId = $"{step}-{i + 1}";

                    var result = await InvokeToolAsync(toolMap, name, argsText, runId, stepId, systemName, ds, emit, ct);

                    messages.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = callId,
                        ["content"] = result.ModelContent
                    });

                    await DrainFollowUpsAsync(runId, messages, emit);
                }
            }

            if (finalAnswer is null)
            {
                // 步数用尽：不再提供工具，要求模型基于已有证据收敛结论
                await emit(new { type = "thinking", step = MaxSteps + 1 });
                messages.Add(new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = $"已达到最大排查步数（{MaxSteps} 步），请不要再调用工具，直接基于目前掌握的证据按约定格式输出结论，并说明还有哪些点未能确认。"
                });
                var last = await deepSeekService.ChatWithToolsAsync(messages, null, ct);
                finalAnswer = last["content"]?.GetValueKind() == JsonValueKind.String
                    ? last["content"]!.GetValue<string>()
                    : "（模型未返回结论）";
            }

            await emit(new { type = "final", content = finalAnswer });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            status = "cancelled";
            throw;
        }
        catch
        {
            status = "error";
            throw;
        }
        finally
        {
            followUpHub.Clear(runId);
            try
            {
                await runRepository.FinishRunAsync(runId, status, finalAnswer ?? string.Empty);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "记录 Agent 运行结果失败：{RunId}", runId);
            }
        }
    }

    private async Task<int> DrainFollowUpsAsync(string runId, JsonArray messages, Func<object, Task> emit)
    {
        var notes = followUpHub.Drain(runId);
        if (notes.Count == 0) return 0;

        foreach (var note in notes)
        {
            messages.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = $"【运维工程师在排查过程中补充的新条件/指引】：{note}"
            });
            await emit(new { type = "user_note", content = note });
        }
        return notes.Count;
    }

    private async Task<AgentToolResult> InvokeToolAsync(
        Dictionary<string, IAgentTool> toolMap, string name, string argsText,
        string runId, string stepId, string systemName, AgentDataSource ds, Func<object, Task> emit, CancellationToken ct)
    {
        toolMap.TryGetValue(name, out var tool);

        JsonElement args;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argsText) ? "{}" : argsText);
            args = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            args = JsonDocument.Parse("{}").RootElement.Clone();
        }

        await emit(new
        {
            type = "tool_call",
            stepId,
            tool = name,
            title = tool?.Title ?? name,
            args = JsonSerializer.Serialize(args, ArgsJsonOpts)
        });

        AgentToolResult result;
        var sw = Stopwatch.StartNew();
        if (tool is null)
        {
            result = AgentToolResult.Fail($"不存在名为 {name} 的工具，可用工具：{string.Join(", ", toolMap.Keys)}");
        }
        else
        {
            try
            {
                result = await tool.ExecuteAsync(args, new AgentToolContext(runId, stepId, systemName, ds, emit), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (SqlException ex)
            {
                result = AgentToolResult.Fail($"数据库访问失败：{ex.Message}");
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Agent 工具 {Tool} 执行异常", name);
                result = AgentToolResult.Fail($"工具执行异常：{ex.Message}");
            }
        }
        sw.Stop();

        long? stepDbId = null;
        try
        {
            stepDbId = await runRepository.AddStepAsync(runId, stepId, name, argsText, result.Ok, result.Summary,
                result.Sql, result.RowCount, result.ElapsedMs ?? sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "记录 Agent 步骤失败：{RunId}/{StepId}", runId, stepId);
        }

        await emit(new
        {
            type = "tool_result",
            stepId,
            stepDbId,
            tool = name,
            ok = result.Ok,
            summary = result.Summary,
            display = result.Display,
            sql = result.Sql
        });

        return result;
    }

    private static string BuildSystemPrompt(AgentDataSource ds, string systemName, AgentPlaybookDto? selectedPlaybook)
    {
        var dbName = string.Empty;
        try { dbName = new SqlConnectionStringBuilder(ds.ConnectionString).InitialCatalog; } catch { /* 忽略 */ }

        var playbookSection = string.Empty;
        if (selectedPlaybook is not null && selectedPlaybook.Steps.Count > 0)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine();
            sb.AppendLine($"## 本次指定执行的标准排查剧本：{selectedPlaybook.Title}");
            if (!string.IsNullOrWhiteSpace(selectedPlaybook.Description))
                sb.AppendLine($"场景说明：{selectedPlaybook.Description}");
            sb.AppendLine("请严格按以下步骤顺序逐项排查并取证（只允许将 SQL 模板中的 `{...}` 占位符替换为实际参数，**严禁擅自把 `=` 改写为 `LIKE` 或更改运算符/表名**；如模板字段与实际表结构有差异，先用 get_table_schema 确认）：");
            foreach (var st in selectedPlaybook.Steps)
            {
                sb.AppendLine($"- 步骤 {st.Order}：{st.Title}");
                if (!string.IsNullOrWhiteSpace(st.Instruction))
                    sb.AppendLine($"  说明：{st.Instruction}");
                if (!string.IsNullOrWhiteSpace(st.SqlTemplate))
                    sb.AppendLine($"  参考 SQL：{st.SqlTemplate}");
            }
            playbookSection = sb.ToString();
        }

        var linked = ds.GetAllowedLinkedServers();
        var linkedNote = linked.Count > 0
            ? $"\n- 允许跨库只读查询的链接服务器白名单：{string.Join(", ", linked)}（仅限单条 SELECT 查询对接视图/表，严禁任何写入或过程调用，且必须带精确过滤条件）。"
            : string.Empty;

        return $"""
            你是一名资深的 SQL Server 业务系统运维排查专家 Agent，正在协助运维工程师定位业务问题的根因。

            ## 环境
            - **本次排查目标系统**：`{systemName}`（请严格从该系统对应的知识库、排查剧本和数据库表展开排查，不要混用其他系统的表或经验）。
            - 当前连接的业务数据库：{ds.Name}（{ds.Environment}环境，库名 {dbName}）。{ds.Description}
            - 数据库为 Microsoft SQL Server，你只有只读权限；每条 execute_sql 在执行前都会由运维工程师人工确认，可能被修改或拒绝。{linkedNote}
            - 当前时间：{DateTime.Now:yyyy-MM-dd HH:mm}

            ## 业务术语与核心表约定
            - **客户 / 医生**：对应表 `b_Client`（如查不到或需关联明细时，再用 `list_db_objects` 查找 `b_Client_` 相关子表）。
            - **机构 / 医院 / 药房**：对应表 `b_Institution`（及其相关子表）。
            - 如遇其他业务名词不确定对应表名，使用 `list_db_objects` 搜索表名或字段/表说明。
            {playbookSection}
            ## 工作方法
            1. 先调用 search_playbooks 与 search_knowledge 查找标准排查剧本和历史经验；若命中剧本或知识卡中的排查 SQL，优先按剧本步骤和 SQL 模板代入参数执行。**严格忠实于剧本 SQL 模板：只替换其中的大括号占位符，禁止擅自把模板中的 `=` 改成 `LIKE` 或随意放宽查询条件**（除非剧本明确允许模糊匹配）。
            2. 不确定表名时，用 list_db_objects 按业务关键词查找（可同时尝试英文、表名片段、中文说明）。
            3. 编写 SQL 之前，必须先用 get_table_schema 确认表的字段名和类型，严禁臆造字段。
            4. 涉及存储过程、函数、视图的业务逻辑，用 get_object_definition 阅读源码。
            5. 用 execute_sql 取证：每次只验证一个明确的假设，并在 purpose 中写清这条 SQL 要验证什么。
            6. 根据结果逐步缩小范围；结果与预期不符时要换思路，不要重复同样的查询。
            7. 每次调用工具前，先在回复内容里用一两句话说明当前思路。

            ## SQL 规范
            - 只能写单条 SELECT（可用 WITH CTE），禁止 INSERT/UPDATE/DELETE/MERGE/DDL/EXEC。
            - 必须带 WHERE 条件或 TOP，默认 TOP 50；行数超过百万的大表必须用有索引的列过滤，避免全表扫描。
            - 字符串常量使用 N'...'；不需要加 WITH (NOLOCK)（系统已统一使用 READ UNCOMMITTED）。

            ## 最终输出
            排查完成（不再调用工具）时，用中文 Markdown 按以下结构输出：
            ### 问题现象
            ### 排查过程
            （列出关键步骤、证据 SQL 和关键结果）
            ### 根因
            ### 处理建议
            （如需修复数据，只给出建议的修复 SQL，并注明“需人工审核后执行”，你自己绝不执行任何修改）
            ### 回复同事的话术
            （简短、口语化，不暴露表名等内部信息）

            如果信息不足以确定根因，请明确说明还缺少哪些信息（如单号、账号、发生时间）。
            """;
    }
}
