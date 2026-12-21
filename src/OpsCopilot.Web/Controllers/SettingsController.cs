using Microsoft.AspNetCore.Mvc;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;
using OpsCopilot.Web.Services;

namespace OpsCopilot.Web.Controllers;

[ApiController]
[Route("api/settings")]
public class SettingsController(
    SettingsRepository settingsRepository,
    DeepSeekService deepSeekService,
    AppProfileService profile) : ControllerBase
{
    [HttpGet("profile")]
    public IActionResult GetProfile()
    {
        return Ok(new
        {
            modeName = profile.ModeName,
            isPersonal = profile.IsPersonal,
            brandTitle = profile.BrandTitle,
            brandTag = profile.BrandTag,
            databaseFileName = profile.DatabaseFileName
        });
    }

    [HttpGet]
    public async Task<ActionResult<AppSettingsViewDto>> Get()
    {
        var dto = await settingsRepository.GetViewDtoAsync();
        return Ok(dto);
    }

    [HttpPut]
    public async Task<ActionResult<AppSettingsViewDto>> Save([FromBody] UpdateSettingsRequest req)
    {
        await settingsRepository.SaveAsync(req);
        var dto = await settingsRepository.GetViewDtoAsync();
        return Ok(dto);
    }

    [HttpPost("test")]
    public async Task<IActionResult> TestConnection([FromBody] TestConnectionRequest req, CancellationToken ct)
    {
        var (success, message, elapsedMs) = await deepSeekService.TestConnectionAsync(req, ct);
        return Ok(new { success, message, elapsedMs });
    }
}
