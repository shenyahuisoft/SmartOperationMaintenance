using Microsoft.AspNetCore.Mvc;
using OpsCopilot.Web.Models;
using OpsCopilot.Web.Services;

namespace OpsCopilot.Web.Controllers;

[ApiController]
[Route("api/ocr")]
public class OcrController(
    IOcrService defaultOcrService,
    WinRtOcrService winRtOcrService,
    LocalOcrService localOcrService,
    PaddleOcrService paddleOcrService) : ControllerBase
{
    private const long MaxImageBytes = 15 * 1024 * 1024; // 15 MB

    [HttpPost("upload")]
    [RequestSizeLimit(MaxImageBytes)]
    public async Task<ActionResult<OcrRecognizeResponse>> UploadImage(
        IFormFile? file,
        [FromQuery] string? mode = null,
        CancellationToken ct = default)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "未检测到上传的图片文件" });

        if (file.Length > MaxImageBytes)
            return BadRequest(new { message = "图片大小不能超过 15MB" });

        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var ext = Path.GetExtension(file.FileName);

        try
        {
            var result = await ResolveOcrService(mode).RecognizeBytesAsync(ms.ToArray(), ext, ct);
            return Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("base64")]
    [RequestSizeLimit(20 * 1024 * 1024)]
    public async Task<ActionResult<OcrRecognizeResponse>> RecognizeBase64(
        [FromBody] OcrBase64Request req,
        [FromQuery] string? mode = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.ImageBase64))
            return BadRequest(new { message = "图片数据为空" });

        try
        {
            var b64 = req.ImageBase64.Trim();
            var commaIdx = b64.IndexOf(',');
            if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && commaIdx > 0)
            {
                b64 = b64[(commaIdx + 1)..];
            }

            var bytes = Convert.FromBase64String(b64);
            var result = await ResolveOcrService(mode).RecognizeBytesAsync(bytes, ".png", ct);
            return Ok(result);
        }
        catch (FormatException)
        {
            return BadRequest(new { message = "无效的 Base64 图片格式" });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    private IOcrService ResolveOcrService(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "paddle" or "ppocr" => paddleOcrService,
        "winrt" => winRtOcrService,
        "powershell" or "ps" => localOcrService,
        _ => defaultOcrService
    };
}
