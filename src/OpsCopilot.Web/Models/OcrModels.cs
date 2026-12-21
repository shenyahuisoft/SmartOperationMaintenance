namespace OpsCopilot.Web.Models;

public class OcrBase64Request
{
    /// <summary>
    /// 支持带 data:image/png;base64,... 前缀或纯 Base64 字符串
    /// </summary>
    public string ImageBase64 { get; set; } = string.Empty;
}

public class OcrRecognizeResponse
{
    public string Text { get; set; } = string.Empty;
    public int LineCount { get; set; }
    public string Engine { get; set; } = string.Empty;
    public long ElapsedMs { get; set; }
}
