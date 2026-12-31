using Microsoft.AspNetCore.Mvc;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;
using OpsCopilot.Web.Services.Sql;

namespace OpsCopilot.Web.Controllers;

[ApiController]
[Route("api/datasources")]
public class DataSourceController(
    AgentDataSourceRepository repository,
    SqlServerQueryService sqlService) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<List<AgentDataSourceViewDto>>> List()
    {
        return Ok(await repository.GetAllViewAsync());
    }

    [HttpPost]
    public async Task<ActionResult> Create([FromBody] AgentDataSourceUpsertRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.ConnectionString))
            return BadRequest(new { message = "请填写数据源名称和 SQL Server 连接字符串" });

        var id = await repository.CreateAsync(req);
        return Ok(new { id });
    }

    [HttpPut("{id:long}")]
    public async Task<ActionResult> Update(long id, [FromBody] AgentDataSourceUpsertRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { message = "请填写数据源名称" });

        var ok = await repository.UpdateAsync(id, req);
        if (!ok) return NotFound(new { message = "未找到该数据源" });
        return Ok(new { ok = true });
    }

    [HttpDelete("{id:long}")]
    public async Task<ActionResult> Delete(long id)
    {
        await repository.DeleteAsync(id);
        return Ok(new { ok = true });
    }

    [HttpPost("test")]
    public async Task<ActionResult<SqlConnectionTestResult>> Test([FromBody] AgentDataSourceTestRequest req, CancellationToken ct)
    {
        var connStr = req.ConnectionString?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(connStr) && req.Id.HasValue)
        {
            var saved = await repository.GetForUseAsync(req.Id.Value);
            if (saved is null)
                return NotFound(new { message = "未找到该数据源" });
            connStr = saved.ConnectionString;
        }

        if (string.IsNullOrWhiteSpace(connStr))
            return BadRequest(new { message = "请填写连接字符串后再测试" });

        var result = await sqlService.TestConnectionAsync(connStr, ct);
        return Ok(result);
    }
}
