using Microsoft.AspNetCore.Mvc;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Controllers;

[ApiController]
[Route("api/playbooks")]
public class PlaybookController(AgentPlaybookRepository repository) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<List<AgentPlaybookDto>>> List()
    {
        return Ok(await repository.GetAllAsync());
    }

    [HttpGet("{id:long}")]
    public async Task<ActionResult<AgentPlaybookDto>> Get(long id)
    {
        var item = await repository.GetByIdAsync(id);
        return item is null ? NotFound(new { message = "未找到该排查剧本" }) : Ok(item);
    }

    [HttpPost]
    public async Task<ActionResult> Create([FromBody] AgentPlaybookUpsertRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Title))
            return BadRequest(new { message = "请填写排查剧本名称" });

        var id = await repository.CreateAsync(req);
        return Ok(new { id });
    }

    [HttpPut("{id:long}")]
    public async Task<ActionResult> Update(long id, [FromBody] AgentPlaybookUpsertRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Title))
            return BadRequest(new { message = "请填写排查剧本名称" });

        var ok = await repository.UpdateAsync(id, req);
        return ok ? Ok(new { ok = true }) : NotFound(new { message = "未找到该排查剧本" });
    }

    [HttpDelete("{id:long}")]
    public async Task<ActionResult> Delete(long id)
    {
        await repository.DeleteAsync(id);
        return Ok(new { ok = true });
    }
}
