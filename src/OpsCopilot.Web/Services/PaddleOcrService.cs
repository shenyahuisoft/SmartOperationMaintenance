using System.Diagnostics;
using OpenCvSharp;
using OpsCopilot.Web.Models;
using Sdcb.PaddleOCR;
using Sdcb.PaddleOCR.Models.Local;

namespace OpsCopilot.Web.Services;

/// <summary>
/// 基于 Sdcb.PaddleOCR (PP-OCRv5) 的本地离线中文 OCR 服务：纯进程内推理，自带并发队列，无需外部进程
/// </summary>
public class PaddleOcrService : IOcrService, IDisposable
{
    private readonly ILogger<PaddleOcrService> _logger;
    private readonly Lazy<QueuedPaddleOcrAll> _ocrLazy;

    public PaddleOcrService(ILogger<PaddleOcrService> logger)
    {
        _logger = logger;
        _ocrLazy = new Lazy<QueuedPaddleOcrAll>(CreateQueuedOcr, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public async Task<OcrRecognizeResponse> RecognizeBytesAsync(byte[] imageBytes, string ext = ".png", CancellationToken ct = default)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            throw new ArgumentException("图片内容为空");

        var sw = Stopwatch.StartNew();

        using var mat = Cv2.ImDecode(imageBytes, ImreadModes.Color);
        if (mat.Empty())
            throw new InvalidOperationException("无法解码图片内容，请确认图片格式有效");

        var ocr = _ocrLazy.Value;
        var result = await ocr.Run(mat, cancellationToken: ct);

        var lines = result.Regions
            .Select(r => r.Text?.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Cast<string>()
            .ToList();

        sw.Stop();
        return new OcrRecognizeResponse
        {
            Text = string.Join('\n', lines),
            LineCount = lines.Count,
            Engine = "PaddleOCR (PP-OCRv5 本地离线)",
            ElapsedMs = sw.ElapsedMilliseconds
        };
    }

    private QueuedPaddleOcrAll CreateQueuedOcr()
    {
        _logger.LogInformation("正在初始化 PaddleOCR (PP-OCRv5) 本地离线模型...");
        return new QueuedPaddleOcrAll(
            () => new PaddleOcrAll(LocalFullModels.ChineseV5)
            {
                AllowRotateDetection = true,
                Enable180Classification = false
            },
            consumerCount: 2,
            boundedCapacity: 64);
    }

    public void Dispose()
    {
        if (_ocrLazy.IsValueCreated)
        {
            _ocrLazy.Value.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}
