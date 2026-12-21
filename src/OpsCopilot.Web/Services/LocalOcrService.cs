using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Services;

/// <summary>
/// 本地免费离线中文 OCR 服务：驻留式调用 Windows 原生 Windows.Media.Ocr 引擎（零 NuGet 额外依赖、数据不出本机）
/// </summary>
public partial class LocalOcrService : IDisposable
{
    private readonly string _workerScriptPath;
    private readonly string _tempDir;
    private readonly ILogger<LocalOcrService> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private Process? _workerProcess;
    private string _engineDisplayName = "Windows 离线 OCR";

    public LocalOcrService(IWebHostEnvironment env, ILogger<LocalOcrService> logger)
    {
        _logger = logger;
        _workerScriptPath = Path.Combine(env.ContentRootPath, "Tools", "winrt_ocr_worker.ps1");
        _tempDir = Path.Combine(env.ContentRootPath, "App_Data", "ocr_temp");
        Directory.CreateDirectory(_tempDir);
    }

    public async Task<OcrRecognizeResponse> RecognizeBytesAsync(byte[] imageBytes, string ext = ".png", CancellationToken ct = default)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            throw new ArgumentException("图片内容为空");

        var safeExt = string.IsNullOrWhiteSpace(ext) || !ext.StartsWith('.') ? ".png" : ext.ToLowerInvariant();
        var tempFile = Path.Combine(_tempDir, $"ocr_{Guid.NewGuid():N}{safeExt}");

        var sw = Stopwatch.StartNew();
        await File.WriteAllBytesAsync(tempFile, imageBytes, ct);

        try
        {
            await _lock.WaitAsync(ct);
            try
            {
                await EnsureWorkerReadyAsync(ct);

                var pathB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(tempFile));
                await _workerProcess!.StandardInput.WriteLineAsync(pathB64.AsMemory(), ct);
                await _workerProcess.StandardInput.FlushAsync(ct);

                var respLine = await _workerProcess.StandardOutput.ReadLineAsync(ct);
                if (string.IsNullOrEmpty(respLine))
                {
                    KillWorker();
                    throw new InvalidOperationException("本地 OCR 进程未返回结果，请重试");
                }

                if (respLine.StartsWith("ERR:", StringComparison.Ordinal))
                {
                    var errText = DecodeBase64OrRaw(respLine[4..]);
                    throw new InvalidOperationException($"图片识别失败：{errText}");
                }

                if (!respLine.StartsWith("OK:", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"未知的 OCR 响应：{respLine}");
                }

                // 格式: OK:<lineCount>:<base64Utf8Text>
                var parts = respLine.Split(':', 3);
                var lineCount = parts.Length > 1 && int.TryParse(parts[1], out var lc) ? lc : 0;
                var rawText = parts.Length > 2 ? DecodeBase64OrRaw(parts[2]) : string.Empty;
                var cleanedText = NormalizeChineseOcrSpacing(rawText);

                sw.Stop();
                return new OcrRecognizeResponse
                {
                    Text = cleanedText,
                    LineCount = lineCount,
                    Engine = _engineDisplayName,
                    ElapsedMs = sw.ElapsedMilliseconds
                };
            }
            finally
            {
                _lock.Release();
            }
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    private async Task EnsureWorkerReadyAsync(CancellationToken ct)
    {
        if (_workerProcess is { HasExited: false })
            return;

        KillWorker();

        if (!File.Exists(_workerScriptPath))
            throw new FileNotFoundException("未找到本地 OCR 脚本", _workerScriptPath);

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NoLogo -ExecutionPolicy Bypass -File \"{_workerScriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.ASCII
        };

        var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动本地 Windows OCR 辅助进程");
        var readyLine = await proc.StandardOutput.ReadLineAsync(ct);

        if (string.IsNullOrEmpty(readyLine) || !readyLine.StartsWith("READY:", StringComparison.Ordinal))
        {
            var stdErr = await proc.StandardError.ReadToEndAsync(ct);
            try { proc.Kill(); } catch { }
            throw new InvalidOperationException($"初始化本地离线 OCR 失败：{readyLine} {stdErr}".Trim());
        }

        _engineDisplayName = DecodeBase64OrRaw(readyLine[6..]);
        _workerProcess = proc;
        _logger.LogInformation("本地离线 OCR 引擎已就绪：{Engine}", _engineDisplayName);
    }

    /// <summary>
    /// Windows.Media.Ocr 默认会在相邻中文字符间插入空格，这里自动合并中文之间的多余空格，同时保留英文单词与数字之间的正常空格
    /// </summary>
    private static string NormalizeChineseOcrSpacing(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        // 1. 消除相邻中文字符/中文标点之间的空格
        var s = CjkToCjkSpaceRegex().Replace(input, "");
        // 2. 消除中文与英文/数字交界处的多余空格
        s = CjkToAsciiSpaceRegex().Replace(s, "");
        s = AsciiToCjkSpaceRegex().Replace(s, "");
        return s.Trim();
    }

    private static string DecodeBase64OrRaw(string b64)
    {
        if (string.IsNullOrEmpty(b64)) return string.Empty;
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(b64));
        }
        catch
        {
            return b64;
        }
    }

    private void KillWorker()
    {
        if (_workerProcess is null) return;
        try
        {
            if (!_workerProcess.HasExited)
            {
                _workerProcess.StandardInput.WriteLine("EXIT");
                if (!_workerProcess.WaitForExit(300))
                    _workerProcess.Kill();
            }
        }
        catch { }
        finally
        {
            _workerProcess.Dispose();
            _workerProcess = null;
        }
    }

    public void Dispose()
    {
        KillWorker();
        _lock.Dispose();
        GC.SuppressFinalize(this);
    }

    [GeneratedRegex(@"(?<=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])[ \t]+(?=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])")]
    private static partial Regex CjkToCjkSpaceRegex();

    [GeneratedRegex(@"(?<=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])[ \t]+(?=[A-Za-z0-9])")]
    private static partial Regex CjkToAsciiSpaceRegex();

    [GeneratedRegex(@"(?<=[A-Za-z0-9])[ \t]+(?=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])")]
    private static partial Regex AsciiToCjkSpaceRegex();
}
