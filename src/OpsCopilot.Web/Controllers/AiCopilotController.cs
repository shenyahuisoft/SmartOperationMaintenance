using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;
using OpsCopilot.Web.Services;

namespace OpsCopilot.Web.Controllers;

[ApiController]
[Route("api/ai")]
public class AiCopilotController(
    DeepSeekService deepSeekService,
    KnowledgeSearchService searchService,
    KnowledgeRepository knowledgeRepository) : ControllerBase
{
    private static readonly JsonSerializerOptions SseJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [HttpPost("extract")]
    public async Task<ActionResult<ExtractChatResponse>> ExtractChat(
        [FromBody] ExtractChatRequest req,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.RawChatText))
            return BadRequest(new { message = "请先粘贴企业微信聊天记录或问题笔记" });

        try
        {
            var card = await deepSeekService.ExtractCardFromChatAsync(req.RawChatText, ct);
            var similar = await searchService.FindSimilarCardsAsync(card, topK: 3);
            return Ok(new ExtractChatResponse
            {
                Card = card,
                SimilarItems = similar
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("smart-merge")]
    public async Task<ActionResult<ExtractedCardDto>> SmartMerge(
        [FromBody] SmartMergeRequest req,
        CancellationToken ct)
    {
        var existing = await knowledgeRepository.GetByIdAsync(req.ExistingId);
        if (existing is null)
            return NotFound(new { message = "未找到目标旧知识卡" });

        try
        {
            var merged = await deepSeekService.SmartMergeCardAsync(existing, req.NewCard, ct);
            return Ok(merged);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("ask-stream")]
    public async Task AskStream([FromBody] AiAskRequest req, CancellationToken ct)
    {
        PrepareSseHeaders();

        if (string.IsNullOrWhiteSpace(req.Question))
        {
            await WriteSseEventAsync(new { type = "error", message = "请输入同事发来的提问内容" }, ct);
            return;
        }

        try
        {
            await foreach (var chunk in deepSeekService.DraftReplyStreamAsync(req.Question, ct))
            {
                await WriteSseEventAsync(chunk, ct);
            }
            await WriteSseEventAsync(new { type = "done" }, ct);
        }
        catch (Exception ex)
        {
            await WriteSseEventAsync(new { type = "error", message = ex.Message }, ct);
        }
    }

    [HttpPost("summary-stream")]
    public async Task SummaryStream([FromBody] AiSummaryRequest req, CancellationToken ct)
    {
        PrepareSseHeaders();

        try
        {
            await foreach (var delta in deepSeekService.GenerateSummaryStreamAsync(req, ct))
            {
                await WriteSseEventAsync(new { type = "delta", content = delta }, ct);
            }
            await WriteSseEventAsync(new { type = "done" }, ct);
        }
        catch (Exception ex)
        {
            await WriteSseEventAsync(new { type = "error", message = ex.Message }, ct);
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
