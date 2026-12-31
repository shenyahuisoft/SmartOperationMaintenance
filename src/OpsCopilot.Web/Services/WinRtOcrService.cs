using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using OpsCopilot.Web.Models;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace OpsCopilot.Web.Services;

/// <summary>
/// C# 原生 WinRT 离线中文 OCR 服务：进程内直接调用 Windows.Media.Ocr，无需启动 PowerShell 子进程与临时文件，天然支持多线程并发
/// </summary>
public class WinRtOcrService : IOcrService
{
    private const int PadPixels = 24;
    private readonly ILogger<WinRtOcrService> _logger;
    private readonly Lazy<OcrEngine?> _engineLazy;

    public WinRtOcrService(ILogger<WinRtOcrService> logger)
    {
        _logger = logger;
        _engineLazy = new Lazy<OcrEngine?>(InitializeEngine, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public async Task<OcrRecognizeResponse> RecognizeBytesAsync(byte[] imageBytes, string ext = ".png", CancellationToken ct = default)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            throw new ArgumentException("图片内容为空");

        var engine = _engineLazy.Value
            ?? throw new InvalidOperationException("Windows 系统未检测到可用的离线 OCR 语言包");

        var sw = Stopwatch.StartNew();

        using var ms = new MemoryStream(imageBytes, writable: false);
        using var ras = ms.AsRandomAccessStream();

        var decoder = await BitmapDecoder.CreateAsync(ras).AsTask(ct);
        var (targetW, targetH) = ComputeTargetSize(decoder.PixelWidth, decoder.PixelHeight);

        var transform = new BitmapTransform
        {
            ScaledWidth = targetW,
            ScaledHeight = targetH,
            InterpolationMode = BitmapInterpolationMode.Cubic
        };

        using var decodedBmp = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb).AsTask(ct);

        using var paddedBmp = CreateWhitePaddedBitmap(decodedBmp);
        var ocrResult = await engine.RecognizeAsync(paddedBmp).AsTask(ct);

        var lines = new List<string>(ocrResult.Lines.Count);
        foreach (var line in ocrResult.Lines)
        {
            if (!string.IsNullOrWhiteSpace(line.Text))
            {
                lines.Add(line.Text.Trim());
            }
        }

        var joined = string.Join('\n', lines);
        var cleanedText = OcrTextNormalizer.NormalizeChineseOcrSpacing(joined);

        sw.Stop();
        return new OcrRecognizeResponse
        {
            Text = cleanedText,
            LineCount = lines.Count,
            Engine = $"Windows 原生 WinRT OCR ({engine.RecognizerLanguage.LanguageTag})",
            ElapsedMs = sw.ElapsedMilliseconds
        };
    }

    private OcrEngine? InitializeEngine()
    {
        OcrEngine? engine = null;
        foreach (var tag in new[] { "zh-Hans-CN", "zh-CN", "zh-Hans" })
        {
            try
            {
                var lang = new Language(tag);
                if (OcrEngine.IsLanguageSupported(lang))
                {
                    engine = OcrEngine.TryCreateFromLanguage(lang);
                    if (engine is not null) break;
                }
            }
            catch
            {
                // 忽略不支持的语言标签并继续回退
            }
        }

        engine ??= OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is not null)
        {
            _logger.LogInformation("C# 原生 WinRT OCR 引擎已就绪：{Language}", engine.RecognizerLanguage.LanguageTag);
        }

        return engine;
    }

    private static (uint Width, uint Height) ComputeTargetSize(uint srcWidth, uint srcHeight)
    {
        // 与 PowerShell 方案保持一致：小尺寸截图自动 2 倍放大，避免企微弹窗小字漏字
        var scale = (srcWidth < 1000 || srcHeight < 320) ? 2.0 : 1.0;
        var targetW = (uint)(srcWidth * scale);
        var targetH = (uint)(srcHeight * scale);
        if (targetW > 3800 || targetH > 3800)
        {
            targetW = srcWidth;
            targetH = srcHeight;
        }
        return (targetW, targetH);
    }

    private static SoftwareBitmap CreateWhitePaddedBitmap(SoftwareBitmap source)
    {
        var srcW = source.PixelWidth;
        var srcH = source.PixelHeight;
        var dstW = srcW + PadPixels * 2;
        var dstH = srcH + PadPixels * 2;

        var srcBytes = new byte[srcW * srcH * 4];
        source.CopyToBuffer(srcBytes.AsBuffer());

        var dstBytes = new byte[dstW * dstH * 4];
        Array.Fill(dstBytes, (byte)0xFF);

        for (var y = 0; y < srcH; y++)
        {
            var srcRowOffset = y * srcW * 4;
            var dstRowOffset = ((y + PadPixels) * dstW + PadPixels) * 4;
            for (var x = 0; x < srcW; x++)
            {
                var sIdx = srcRowOffset + x * 4;
                var dIdx = dstRowOffset + x * 4;

                // 源位图为 Premultiplied BGRA8，合成到纯白背景 (255,255,255) 等价于加上 (255 - alpha)
                var invA = 255 - srcBytes[sIdx + 3];
                dstBytes[dIdx] = (byte)Math.Min(255, srcBytes[sIdx] + invA);
                dstBytes[dIdx + 1] = (byte)Math.Min(255, srcBytes[sIdx + 1] + invA);
                dstBytes[dIdx + 2] = (byte)Math.Min(255, srcBytes[sIdx + 2] + invA);
                dstBytes[dIdx + 3] = 255;
            }
        }

        var padded = new SoftwareBitmap(BitmapPixelFormat.Bgra8, dstW, dstH, BitmapAlphaMode.Ignore);
        padded.CopyFromBuffer(dstBytes.AsBuffer());
        return padded;
    }
}
