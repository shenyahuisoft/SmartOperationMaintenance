using Microsoft.AspNetCore.Mvc;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;
using OpsCopilot.Web.Services;

namespace OpsCopilot.Web.Controllers;

[ApiController]
[Route("api/aibot")]
public class AiBotController(SettingsRepository settingsRepository, WeComAiBotBackgroundService aiBotService) : ControllerBase
{
    /// <summary>
    /// 获取 AI Bot 的当前状态。
    /// </summary>
    /// <returns>包含 AI Bot 状态的成功响应；否则返回相应的错误响应。</returns>
    [HttpGet("status")]
    public ActionResult<AiBotStatusDto> GetStatus()
    {
        return Ok(aiBotService.GetStatus());
    }

    /// <summary>
    /// 异步获取 AI 机器人配置信息。
    /// </summary>
    /// <returns>包含 AI 机器人配置视图数据的操作结果。</returns>
    [HttpGet("config")]
    public async Task<ActionResult<AiBotConfigViewDto>> GetConfig()
    {
        var dto = await settingsRepository.GetAiBotViewDtoAsync();
        return Ok(dto);
    }
    
    /// <summary>
    /// 保存 AI 机器人配置，并触发与企微的重新连接。
    /// </summary>
    /// <param name="req">AI 机器人配置更新请求。</param>
    /// <returns>保存后的 AI 机器人配置信息。</returns>
    [HttpPut("config")]
    public async Task<ActionResult<AiBotConfigViewDto>> SaveConfig([FromBody] UpdateAiBotConfigRequest req)
    {
        await settingsRepository.SaveAiBotConfigAsync(req);
        aiBotService.TriggerReconnect();
        var dto = await settingsRepository.GetAiBotViewDtoAsync();
        return Ok(dto);
    }

    /// <summary>
    /// 手动触发企微长连接网关重新连接。
    /// </summary>
    /// <returns>表示重新连接请求已触发的操作结果。</returns>
    [HttpPost("reconnect")]
    public IActionResult Reconnect()
    {
        aiBotService.TriggerReconnect();
        return Ok(new { success = true, message = "已触发重新连接企微长连接网关" });
    }

    /// <summary>
    /// 清空 AI 机器人配置，并断开当前企微长连接。
    /// </summary>
    /// <returns>表示配置已清空且连接已断开的操作结果。</returns>
    [HttpDelete("config")]
    public async Task<IActionResult> ClearConfig()
    {
        await settingsRepository.ClearAiBotConfigAsync();
        aiBotService.TriggerReconnect();
        return Ok(new { success = true, message = "已清空企微智能机器人配置并断开连接" });
    }
}
