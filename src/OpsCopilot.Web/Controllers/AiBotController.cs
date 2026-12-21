using Microsoft.AspNetCore.Mvc;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;
using OpsCopilot.Web.Services;

namespace OpsCopilot.Web.Controllers;

[ApiController]
[Route("api/aibot")]
public class AiBotController(
    SettingsRepository settingsRepository,
    WeComAiBotBackgroundService aiBotService) : ControllerBase
{
    [HttpGet("status")]
    public ActionResult<AiBotStatusDto> GetStatus()
    {
        return Ok(aiBotService.GetStatus());
    }

    [HttpGet("config")]
    public async Task<ActionResult<AiBotConfigViewDto>> GetConfig()
    {
        var dto = await settingsRepository.GetAiBotViewDtoAsync();
        return Ok(dto);
    }

    [HttpPut("config")]
    public async Task<ActionResult<AiBotConfigViewDto>> SaveConfig([FromBody] UpdateAiBotConfigRequest req)
    {
        await settingsRepository.SaveAiBotConfigAsync(req);
        aiBotService.TriggerReconnect();
        var dto = await settingsRepository.GetAiBotViewDtoAsync();
        return Ok(dto);
    }

    [HttpPost("reconnect")]
    public IActionResult Reconnect()
    {
        aiBotService.TriggerReconnect();
        return Ok(new { success = true, message = "已触发重新连接企微长连接网关" });
    }

    [HttpDelete("config")]
    public async Task<IActionResult> ClearConfig()
    {
        await settingsRepository.ClearAiBotConfigAsync();
        aiBotService.TriggerReconnect();
        return Ok(new { success = true, message = "已清空企微智能机器人配置并断开连接" });
    }
}
