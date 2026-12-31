using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Services;

/// <summary>
/// 本地离线 OCR 服务统一接口，便于在 PowerShell 驻留进程与 C# 原生 WinRT 实现之间切换或对比
/// </summary>
public interface IOcrService
{
    Task<OcrRecognizeResponse> RecognizeBytesAsync(byte[] imageBytes, string ext = ".png", CancellationToken ct = default);
}
