using Microsoft.AspNetCore.Mvc;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;
using OpsCopilot.Web.Services;

namespace OpsCopilot.Web.Controllers;

[ApiController]
[Route("api/wecom")]
public class WeComController(
    WeComBotRepository botRepository,
    WeComWebhookService webhookService,
    KnowledgeRepository knowledgeRepository,
    AppProfileService profile) : ControllerBase
{
    [HttpGet("bots")]
    public async Task<ActionResult<List<WeComBot>>> GetBots()
    {
        var bots = await botRepository.GetAllAsync();
        return Ok(bots);
    }

    [HttpPost("bots")]
    public async Task<ActionResult<WeComBot>> CreateBot([FromBody] WeComBotUpsertRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
        {
            return BadRequest(new { message = "机器人/群名称不能为空" });
        }
        if (string.IsNullOrWhiteSpace(req.WebhookUrl))
        {
            return BadRequest(new { message = "Webhook 地址或机器人 Key 不能为空" });
        }

        var id = await botRepository.CreateAsync(req);
        var created = await botRepository.GetByIdAsync(id);
        return Ok(created);
    }

    [HttpPost("bots/{id:long}/default")]
    public async Task<IActionResult> SetDefault(long id)
    {
        var ok = await botRepository.SetDefaultAsync(id);
        return ok ? Ok(new { success = true }) : NotFound(new { message = "未找到该机器人配置" });
    }

    [HttpDelete("bots/{id:long}")]
    public async Task<IActionResult> DeleteBot(long id)
    {
        var ok = await botRepository.DeleteAsync(id);
        return ok ? Ok(new { success = true }) : NotFound(new { message = "未找到该机器人配置" });
    }

    [HttpPost("send")]
    public async Task<IActionResult> SendMessage([FromBody] WeComSendRequest req, CancellationToken ct)
    {
        var bot = await botRepository.GetByIdAsync(req.BotId);
        if (bot is null)
        {
            return NotFound(new { message = "未找到指定的企业微信机器人" });
        }

        if (string.IsNullOrWhiteSpace(req.Content))
        {
            return BadRequest(new { message = "发送内容不能为空" });
        }

        var (success, message, segmentCount) = await webhookService.SendAsync(bot, req.Content, req.MsgType, req.MentionAll, req.MentionTargets, ct);

        if (!success)
        {
            return BadRequest(new { message });
        }

        int sentImagesCount = 0;
        if (req.ImageFileNames is { Count: > 0 })
        {
            var imgDir = profile.CardImagesDir;
            foreach (var rawName in req.ImageFileNames)
            {
                var safeName = Path.GetFileName(rawName);
                if (string.IsNullOrWhiteSpace(safeName)) continue;
                var fullPath = Path.Combine(imgDir, safeName);
                if (!System.IO.File.Exists(fullPath)) continue;

                var bytes = await System.IO.File.ReadAllBytesAsync(fullPath, ct);
                var (imgOk, imgErr) = await webhookService.SendImageAsync(bot, bytes, ct);
                if (!imgOk)
                {
                    return BadRequest(new { message = $"文字已发出，但配图发送失败：{imgErr}" });
                }
                sentImagesCount++;
            }
        }

        int? newUseCount = null;
        if (req.KnowledgeItemId is > 0)
        {
            newUseCount = await knowledgeRepository.IncrementUseCountAsync(req.KnowledgeItemId.Value);
        }

        var finalMsg = sentImagesCount > 0 ? $"{message}（含 {sentImagesCount} 张参考配图）" : message;

        return Ok(new
        {
            success = true,
            message = finalMsg,
            segmentCount,
            sentImagesCount,
            botName = bot.Name,
            newUseCount
        });
    }
}
