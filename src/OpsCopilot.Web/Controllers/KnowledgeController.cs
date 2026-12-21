using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;
using OpsCopilot.Web.Services;

namespace OpsCopilot.Web.Controllers;

[ApiController]
[Route("api/knowledge")]
public class KnowledgeController(
    KnowledgeRepository repository,
    KnowledgeSearchService searchService,
    AppProfileService profile) : ControllerBase
{
    private string CardImagesDir => profile.CardImagesDir;
    [HttpGet]
    public async Task<ActionResult<List<KnowledgeItem>>> GetAll(
        [FromQuery] string? category = null,
        [FromQuery] string sortBy = "updated")
    {
        var items = await repository.GetAllAsync(category, sortBy);
        return Ok(items);
    }

    [HttpGet("search")]
    public async Task<ActionResult<List<KnowledgeSearchResult>>> Search(
        [FromQuery] string? q = null,
        [FromQuery] string? category = null,
        [FromQuery] int topK = 15)
    {
        var results = await searchService.SearchAsync(q ?? string.Empty, category, Math.Clamp(topK, 1, 50));
        return Ok(results);
    }

    [HttpGet("stats")]
    public async Task<ActionResult<DashboardStatsDto>> GetStats()
    {
        var stats = await repository.GetStatsAsync();
        return Ok(stats);
    }

    [HttpGet("{id:long}")]
    public async Task<ActionResult<KnowledgeItem>> GetById(long id)
    {
        var item = await repository.GetByIdAsync(id);
        return item is null ? NotFound(new { message = "未找到该知识卡" }) : Ok(item);
    }

    [HttpPost]
    public async Task<ActionResult<KnowledgeItem>> Create([FromBody] KnowledgeUpsertRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Title))
            return BadRequest(new { message = "问题标题不能为空" });

        if (string.IsNullOrWhiteSpace(req.StandardReply))
            return BadRequest(new { message = "标准回复话术不能为空" });

        var id = await repository.CreateAsync(req);
        var created = await repository.GetByIdAsync(id);
        return Ok(created);
    }

    [HttpPut("{id:long}")]
    public async Task<ActionResult<KnowledgeItem>> Update(long id, [FromBody] KnowledgeUpsertRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Title))
            return BadRequest(new { message = "问题标题不能为空" });

        var ok = await repository.UpdateAsync(id, req);
        if (!ok) return NotFound(new { message = "未找到该知识卡" });

        var updated = await repository.GetByIdAsync(id);
        return Ok(updated);
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id)
    {
        var ok = await repository.DeleteAsync(id);
        return ok ? Ok(new { success = true }) : NotFound(new { message = "未找到该知识卡" });
    }

    [HttpPost("{id:long}/use")]
    public async Task<IActionResult> IncrementUse(long id)
    {
        var newCount = await repository.IncrementUseCountAsync(id);
        return Ok(new { id, useCount = newCount });
    }

    [HttpPost("images/upload")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> UploadCardImage(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "未检测到图片文件" });

        if (file.Length > 10 * 1024 * 1024)
            return BadRequest(new { message = "单张配图不能超过 10MB" });

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp"))
            ext = ".png";

        var savedName = $"card_{DateTime.Now:yyyyMMddHHmmss}_{Guid.NewGuid():N}{ext}";
        var fullPath = Path.Combine(CardImagesDir, savedName);

        await using (var fs = System.IO.File.Create(fullPath))
        {
            await file.CopyToAsync(fs, ct);
        }

        return Ok(new
        {
            fileName = savedName,
            url = $"api/knowledge/images/{savedName}"
        });
    }

    [HttpGet("images/{fileName}")]
    public IActionResult GetCardImage(string fileName)
    {
        var safeName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeName))
            return BadRequest();

        var fullPath = Path.Combine(CardImagesDir, safeName);
        if (!System.IO.File.Exists(fullPath))
            return NotFound();

        var ext = Path.GetExtension(safeName).ToLowerInvariant();
        var contentType = ext switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".webp" => "image/webp",
            _ => "image/png"
        };

        return PhysicalFile(fullPath, contentType);
    }

    [HttpGet("export/json")]
    public async Task<IActionResult> ExportJson()
    {
        var items = await repository.GetAllAsync(null, "frequent");
        var json = JsonSerializer.Serialize(items, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        var bytes = Encoding.UTF8.GetBytes(json);
        var fileName = $"ops-knowledge-backup-{DateTime.Now:yyyyMMdd}.json";
        return File(bytes, "application/json; charset=utf-8", fileName);
    }

    [HttpGet("export/markdown")]
    public async Task<IActionResult> ExportMarkdown([FromQuery] string? category = null)
    {
        var items = await repository.GetAllAsync(category, "frequent");
        var sb = new StringBuilder();
        sb.AppendLine($"# 运维知识库导出（{DateTime.Now:yyyy-MM-dd HH:mm}）");
        sb.AppendLine();
        sb.AppendLine($"> 共计 {items.Count} 条运维经验记录");
        sb.AppendLine();

        foreach (var group in items.GroupBy(i => i.Category))
        {
            sb.AppendLine($"## {group.Key}");
            sb.AppendLine();
            foreach (var item in group)
            {
                sb.AppendLine($"### {item.Title}（复用 {item.UseCount} 次）");
                if (!string.IsNullOrWhiteSpace(item.Keywords))
                    sb.AppendLine($"- **常见问法/关键词**：{item.Keywords}");
                if (!string.IsNullOrWhiteSpace(item.RootCauseNotes))
                    sb.AppendLine($"- **根因与内部备忘**：{item.RootCauseNotes}");
                sb.AppendLine("- **标准回复话术**：");
                sb.AppendLine("```text");
                sb.AppendLine(item.StandardReply);
                sb.AppendLine("```");
                sb.AppendLine();
            }
        }

        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        var fileName = $"ops-knowledge-{DateTime.Now:yyyyMMdd}.md";
        return File(bytes, "text/markdown; charset=utf-8", fileName);
    }

    [HttpPost("import/json")]
    public async Task<IActionResult> ImportJson([FromBody] List<KnowledgeUpsertRequest> items)
    {
        if (items is null || items.Count == 0)
            return BadRequest(new { message = "导入数据为空" });

        var count = await repository.BulkImportAsync(items);
        return Ok(new { imported = count });
    }
}
