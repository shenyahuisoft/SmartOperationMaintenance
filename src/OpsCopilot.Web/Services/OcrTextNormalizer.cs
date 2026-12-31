using System.Text.RegularExpressions;

namespace OpsCopilot.Web.Services;

/// <summary>
/// Windows.Media.Ocr 默认会在相邻中文字符间插入空格，这里统一合并中文之间的多余空格，同时保留英文单词与数字之间的正常空格
/// </summary>
internal static partial class OcrTextNormalizer
{
    public static string NormalizeChineseOcrSpacing(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        // 1. 消除相邻中文字符/中文标点之间的空格
        var s = CjkToCjkSpaceRegex().Replace(input, "");
        // 2. 消除中文与英文/数字交界处的多余空格
        s = CjkToAsciiSpaceRegex().Replace(s, "");
        s = AsciiToCjkSpaceRegex().Replace(s, "");
        return s.Trim();
    }

    [GeneratedRegex(@"(?<=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])[ \t]+(?=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])")]
    private static partial Regex CjkToCjkSpaceRegex();

    [GeneratedRegex(@"(?<=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])[ \t]+(?=[A-Za-z0-9])")]
    private static partial Regex CjkToAsciiSpaceRegex();

    [GeneratedRegex(@"(?<=[A-Za-z0-9])[ \t]+(?=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])")]
    private static partial Regex AsciiToCjkSpaceRegex();
}
