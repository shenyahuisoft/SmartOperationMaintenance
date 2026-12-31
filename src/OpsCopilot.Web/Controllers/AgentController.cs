using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;
using OpsCopilot.Web.Services.Agent;
using OpsCopilot.Web.Services.Sql;

namespace OpsCopilot.Web.Controllers;

[ApiController]
[Route("api/agent")]
public class AgentController(
    AgentService agentService,
    AgentConfirmationHub confirmationHub,
    AgentFollowUpHub followUpHub,
    AgentRunRepository runRepository,
    AgentDataSourceRepository dataSourceRepository,
    SqlServerQueryService sqlService) : ControllerBase
{
    private static readonly JsonSerializerOptions SseJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// 启动一次智能排查，以 SSE 流式推送思考过程、工具调用、SQL 确认请求与最终报告
    /// </summary>
    [HttpPost("run-stream")]
    public async Task RunStream([FromBody] AgentRunRequest req, CancellationToken ct)
    {
        PrepareSseHeaders();

        if (string.IsNullOrWhiteSpace(req.Question))
        {
            await WriteSseEventAsync(new { type = "error", message = "请先输入需要排查的问题描述或单号" }, ct);
            return;
        }

        // 防止并发写 SSE 响应流
        var writeLock = new SemaphoreSlim(1, 1);

        async Task EmitAsync(object evt)
        {
            await writeLock.WaitAsync(ct);
            try
            {
                await WriteSseEventAsync(evt, ct);
            }
            finally
            {
                writeLock.Release();
            }
        }

        try
        {
            await agentService.RunAsync(req, EmitAsync, ct);
            await EmitAsync(new { type = "done" });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 客户端主动中断连接
        }
        catch (Exception ex)
        {
            try
            {
                await WriteSseEventAsync(new { type = "error", message = ex.Message }, CancellationToken.None);
            }
            catch
            {
                // 忽略已断开的连接
            }
        }
    }

    /// <summary>
    /// 提交用户对某条待执行 SQL 的人工确认决定（执行或跳过）
    /// </summary>
    [HttpPost("{runId}/confirm")]
    public ActionResult ConfirmStep(string runId, [FromBody] AgentConfirmRequest req)
    {
        if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(req.StepId))
            return BadRequest(new { message = "缺少 runId 或 stepId" });

        var decision = new AgentConfirmDecision(req.Approve, req.Sql, req.Reason);
        var found = confirmationHub.Submit(runId, req.StepId, decision);
        if (!found)
            return NotFound(new { message = "未找到对应的待确认步骤，可能已超时或已取消" });

        return Ok(new { ok = true });
    }

    /// <summary>
    /// 在排查过程中实时向 Agent 补充新条件或引导指令
    /// </summary>
    [HttpPost("{runId}/message")]
    public ActionResult SendFollowUp(string runId, [FromBody] AgentFollowUpRequest req)
    {
        if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(req.Message))
            return BadRequest(new { message = "补充条件不能为空" });

        var msg = req.Message.Trim();
        followUpHub.Enqueue(runId, msg);
        // 若当前正卡在待确认 SQL 上，自动跳过旧 SQL，让 Agent 立即按新条件重新生成步骤
        var skipped = confirmationHub.SkipPendingForRun(runId, $"用户补充了新条件：{msg}");
        return Ok(new { ok = true, skippedPendingSql = skipped > 0 });
    }

    [HttpGet("runs")]
    public async Task<ActionResult<List<AgentRunListItemDto>>> ListRuns([FromQuery] int limit = 100)
    {
        return Ok(await runRepository.GetRunsAsync(Math.Clamp(limit, 1, 200)));
    }

    [HttpGet("runs/{runId}")]
    public async Task<ActionResult<AgentRunDetailDto>> GetRunDetail(string runId)
    {
        var detail = await runRepository.GetRunDetailAsync(runId);
        return detail is null ? NotFound(new { message = "未找到该排查记录" }) : Ok(detail);
    }

    [HttpPost("runs/{runId}/steps")]
    public async Task<ActionResult<AgentStepDto>> AddManualStep(string runId, [FromBody] AgentStepUpsertRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Summary) && string.IsNullOrWhiteSpace(req.SqlText))
            return BadRequest(new { message = "请至少填写步骤说明或 SQL" });

        var created = await runRepository.AddManualStepAsync(runId, req);
        return created is null ? NotFound(new { message = "未找到该排查记录" }) : Ok(created);
    }

    [HttpPut("steps/{stepDbId:long}")]
    public async Task<ActionResult<AgentStepDto>> UpdateStep(long stepDbId, [FromBody] AgentStepUpsertRequest req)
    {
        var updated = await runRepository.UpdateStepAsync(stepDbId, req);
        return updated is null ? NotFound(new { message = "未找到该排查步骤" }) : Ok(updated);
    }

    [HttpDelete("steps/{stepDbId:long}")]
    public async Task<ActionResult> DeleteStep(long stepDbId)
    {
        var ok = await runRepository.DeleteStepAsync(stepDbId);
        return ok ? Ok(new { ok = true }) : NotFound(new { message = "未找到该排查步骤" });
    }

    [HttpDelete("runs/{runId}")]
    public async Task<ActionResult> DeleteRun(string runId)
    {
        var ok = await runRepository.DeleteRunAsync(runId);
        return ok ? Ok(new { ok = true }) : NotFound(new { message = "未找到该排查记录" });
    }

    [HttpDelete("runs")]
    public async Task<ActionResult> ClearAllRuns()
    {
        await runRepository.ClearAllRunsAsync();
        return Ok(new { ok = true });
    }

    [HttpPost("runs/batch-delete")]
    public async Task<ActionResult> BatchDeleteRuns([FromBody] AgentRunsBatchDeleteRequest req)
    {
        if (req.RunIds is null || req.RunIds.Count == 0)
            return BadRequest(new { message = "请至少选择一条历史排查记录" });

        var deleted = await runRepository.DeleteRunsBatchAsync(req.RunIds);
        return Ok(new { ok = true, deleted });
    }

    /// <summary>
    /// 重复执行某个排查步骤的 SQL（只读校验后直接执行并更新该步骤摘要）
    /// </summary>
    [HttpPost("steps/{stepDbId:long}/rerun")]
    public async Task<ActionResult> RerunStepSql(long stepDbId, [FromBody] AgentStepRerunRequest req, CancellationToken ct)
    {
        if (req.DataSourceId <= 0)
            return BadRequest(new { message = "请先选择需要连接的业务数据库" });

        var step = await runRepository.GetStepByIdAsync(stepDbId);
        if (step is null)
            return NotFound(new { message = "未找到该排查步骤" });

        var sql = string.IsNullOrWhiteSpace(req.SqlText) ? step.SqlText : req.SqlText.Trim();
        if (string.IsNullOrWhiteSpace(sql))
            return BadRequest(new { message = "该步骤没有可执行的 SQL" });

        var ds = await dataSourceRepository.GetForUseAsync(req.DataSourceId);
        if (ds is null)
            return NotFound(new { message = "未找到所选业务数据源" });

        var guard = SqlGuard.Validate(sql, ds.GetAllowedLinkedServers());
        if (!guard.IsValid)
            return BadRequest(new { message = $"SQL 未通过安全校验：{guard.Message}" });

        try
        {
            var result = await sqlService.ExecuteReadOnlyAsync(ds, sql, SqlServerQueryService.DefaultMaxRows, ct);
            var summary = $"重跑返回 {result.Rows.Count} 行{(result.Truncated ? "（已截断）" : "")}，耗时 {result.ElapsedMs} ms";
            await runRepository.UpdateStepExecutionResultAsync(stepDbId, true, summary, sql, result.Rows.Count, result.ElapsedMs);

            return Ok(new
            {
                ok = true,
                summary,
                sql,
                display = new
                {
                    kind = "table",
                    columns = result.Columns,
                    rows = result.Rows,
                    truncated = result.Truncated
                }
            });
        }
        catch (Exception ex)
        {
            var summary = $"重跑失败：{ex.Message}";
            await runRepository.UpdateStepExecutionResultAsync(stepDbId, false, summary, sql, null, 0);
            return BadRequest(new { message = summary });
        }
    }

    private void PrepareSseHeaders()
    {
        HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
        Response.Headers.ContentType = "text/event-stream; charset=utf-8";
        Response.Headers.CacheControl = "no-cache, no-transform";
        Response.Headers.Connection = "keep-alive";
        Response.Headers["X-Accel-Buffering"] = "no";
    }

    private async Task WriteSseEventAsync(object data, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(data, SseJsonOpts);
        var bytes = Encoding.UTF8.GetBytes($"data: {json}\n\n");
        await Response.Body.WriteAsync(bytes, ct);
        await Response.Body.FlushAsync(ct);
    }
}
