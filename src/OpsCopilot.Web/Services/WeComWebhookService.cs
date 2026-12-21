using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Services;

public partial class WeComWebhookService(IHttpClientFactory httpClientFactory)
{
    private const int WeComTextMaxBytes = 2000;
    private const int WeComMarkdownMaxBytes = 4000;

    /// <summary>
    /// 将文本发送到指定的企业微信机器人，并按企业微信消息类型限制自动拆分为多段发送。
    /// </summary>
    /// <param name="bot">目标企业微信机器人及其 Webhook 地址。</param>
    /// <param name="content">要发送的文本内容。</param>
    /// <param name="msgType">消息类型，可为 markdown 或 text，默认为 markdown。</param>
    /// <param name="mentionAll">是否在发送时 @所有人。</param>
    /// <param name="mentionTargets">需要 @的企业微信成员 ID 或手机号，多个值可使用逗号、分号或空格分隔。</param>
    /// <param name="ct">用于取消发送操作的取消令牌。</param>
    /// <returns>包含发送是否成功、提示消息和实际发送段数的结果。</returns>
    public async Task<(bool Success, string Message, int SegmentCount)> SendAsync(WeComBot bot, string content, string msgType = "markdown", bool mentionAll = false, string? mentionTargets = null
        , CancellationToken ct = default)
    {
        var cleanedContent = StripInternalOpsSection(content);
        if (string.IsNullOrWhiteSpace(cleanedContent))
            return (false, "当前内容仅包含内部【排查/执行 SQL】，已拦截发送（请补充对外回复话术后再发群）", 0);

        var (mentionedUsers, mentionedMobiles) = ParseMentions(mentionAll, mentionTargets);
        var hasMentions = mentionedUsers.Count > 0 || mentionedMobiles.Count > 0;

        var isMarkdown = string.Equals(msgType, "markdown", StringComparison.OrdinalIgnoreCase);
        var maxBytes = isMarkdown ? WeComMarkdownMaxBytes : WeComTextMaxBytes;
        var chunks = SplitByUtf8Bytes(cleanedContent, maxBytes);

        var client = httpClientFactory.CreateClient("WeCom");

        for (int i = 0; i < chunks.Count; i++)
        {
            object payload = isMarkdown
                ? new
                {
                    msgtype = "markdown",
                    markdown = new { content = chunks[i] }
                }
                : new
                {
                    msgtype = "text",
                    text = new
                    {
                        content = chunks[i],
                        mentioned_list = i == 0 ? mentionedUsers.ToArray() : Array.Empty<string>(),
                        mentioned_mobile_list = i == 0 ? mentionedMobiles.ToArray() : Array.Empty<string>()
                    }
                };

            var (ok, errMsg) = await PostWebhookAsync(client, bot.WebhookUrl, payload, ct);
            if (!ok)
                return (false, errMsg, i);
        }

        // 企业微信原生 markdown 消息不支持 mentioned_list，因此在 Markdown 模式且需要 @人 时，自动补发一条轻量 text @提醒
        if (isMarkdown && hasMentions)
        {
            var pingPayload = new
            {
                msgtype = "text",
                text = new
                {
                    content = "请相关同事查看以上处理方案 👆",
                    mentioned_list = mentionedUsers.ToArray(),
                    mentioned_mobile_list = mentionedMobiles.ToArray()
                }
            };
            var (ok, errMsg) = await PostWebhookAsync(client, bot.WebhookUrl, pingPayload, ct);
            if (!ok)
                return (false, $"Markdown 正文已发出，但 @提醒发送失败：{errMsg}", chunks.Count);
        }

        var tipParts = new List<string>();
        if (chunks.Count > 1) tipParts.Add($"自动分 {chunks.Count} 条发出");
        if (hasMentions) tipParts.Add("已触发 @提醒");
        var tip = tipParts.Count > 0 ? $"（{string.Join("，", tipParts)}）" : string.Empty;

        return (true, $"已发送到【{bot.Name}】{tip}", chunks.Count);
    }

    /// <summary>
    /// 发送参考配图到企业微信群（企业微信 image 类型：base64 + MD5，单图不超过 2 MB）。
    /// </summary>
    /// <param name="bot">目标企业微信机器人及其 Webhook 地址。</param>
    /// <param name="imageBytes">图片的二进制数据。</param>
    /// <param name="ct">用于取消发送操作的取消令牌。</param>
    /// <returns>包含发送是否成功及提示消息的结果。</returns>
    public async Task<(bool Success, string Message)> SendImageAsync(WeComBot bot, byte[] imageBytes, CancellationToken ct = default)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            return (false, "图片内容为空");

        if (imageBytes.Length > 2 * 1024 * 1024)
            return (false, "单张配图超过企业微信 2MB 限制，请压缩后再发送");

        var base64 = Convert.ToBase64String(imageBytes);
        var md5 = Convert.ToHexString(MD5.HashData(imageBytes)).ToLowerInvariant();

        var payload = new
        {
            msgtype = "image",
            image = new
            {
                base64,
                md5
            }
        };

        var client = httpClientFactory.CreateClient("WeCom");
        return await PostWebhookAsync(client, bot.WebhookUrl, payload, ct);
    }

    /// <summary>
    /// 将序列化后的 JSON 消息发送到企业微信 Webhook 地址，并解析接口返回结果。
    /// </summary>
    /// <param name="client">用于发送 HTTP 请求的客户端。</param>
    /// <param name="webhookUrl">企业微信群机器人 Webhook 地址。</param>
    /// <param name="payload">要序列化并发送的消息对象。</param>
    /// <param name="ct">用于取消请求的取消令牌。</param>
    /// <returns>表示发送是否成功及错误信息的结果。</returns>
    private static async Task<(bool Ok, string ErrorMessage)> PostWebhookAsync(HttpClient client, string webhookUrl, object payload, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, webhookUrl);
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var resp = await client.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
        {
            return (false, $"企微接口 HTTP {(int)resp.StatusCode}：{body}");
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var errCode = doc.RootElement.TryGetProperty("errcode", out var ec) ? ec.GetInt32() : -1;
            var errMsg = doc.RootElement.TryGetProperty("errmsg", out var em) ? em.GetString() : body;
            if (errCode != 0)
            {
                return (false, $"企业微信返回错误 ({errCode})：{errMsg}");
            }
        }
        catch
        {
            return (false, $"无法解析企微返回：{body}");
        }

        return (true, string.Empty);
    }

    /// <summary>
    /// 解析 @所有人标志及目标成员名称，并区分企业微信成员 ID 和手机号。
    /// </summary>
    /// <param name="mentionAll">是否将 @所有人加入提及列表。</param>
    /// <param name="mentionTargets">以逗号、分号、空格或换行分隔的成员 ID 或手机号。</param>
    /// <returns>分别包含企业微信成员 ID 和手机号的提及列表。</returns>
    private static (List<string> UserIds, List<string> Mobiles) ParseMentions(bool mentionAll, string? mentionTargets)
    {
        var userIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mobiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (mentionAll)
        {
            userIds.Add("@all");
        }

        if (!string.IsNullOrWhiteSpace(mentionTargets))
        {
            var tokens = mentionTargets.Split([',', '，', ';', '；', ' ', '\t', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            foreach (var raw in tokens)
            {
                if (raw.Equals("@all", StringComparison.OrdinalIgnoreCase) ||
                    raw.Equals("all", StringComparison.OrdinalIgnoreCase) ||
                    raw.Equals("所有人", StringComparison.OrdinalIgnoreCase) ||
                    raw.Equals("@所有人", StringComparison.OrdinalIgnoreCase))
                {
                    userIds.Add("@all");
                    continue;
                }

                var cleaned = raw.TrimStart('@').Trim();
                if (string.IsNullOrEmpty(cleaned)) continue;

                if (MobileRegex().IsMatch(cleaned))
                {
                    mobiles.Add(cleaned);
                }
                else
                {
                    userIds.Add(cleaned);
                }
            }
        }

        return (userIds.ToList(), mobiles.ToList());
    }

    /// <summary>
    /// 按 UTF-8 编码的字节数限制拆分文本，优先按换行拆分；若单行仍超出限制，则继续按字符拆分。
    /// </summary>
    /// <param name="text">需要拆分的文本。</param>
    /// <param name="maxBytes">每段文本允许的最大 UTF-8 字节数。</param>
    /// <returns>拆分后的文本段集合；每段均不会超过指定的字节数。</returns>
    private static List<string> SplitByUtf8Bytes(string text, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
            return [text];

        var result = new List<string>();
        var current = new StringBuilder();
        var lines = text.Replace("\r\n", "\n").Split('\n');

        foreach (var line in lines)
        {
            var candidate = current.Length == 0 ? line : $"{current}\n{line}";
            if (Encoding.UTF8.GetByteCount(candidate) <= maxBytes)
            {
                if (current.Length > 0) current.Append('\n');
                current.Append(line);
            }
            else
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }

                if (Encoding.UTF8.GetByteCount(line) > maxBytes)
                {
                    var linePart = new StringBuilder();
                    foreach (var ch in line)
                    {
                        var next = linePart.ToString() + ch;
                        if (Encoding.UTF8.GetByteCount(next) > maxBytes)
                        {
                            result.Add(linePart.ToString());
                            linePart.Clear();
                        }
                        linePart.Append(ch);
                    }
                    if (linePart.Length > 0) current.Append(linePart);
                }
                else
                {
                    current.Append(line);
                }
            }
        }

        if (current.Length > 0)
            result.Add(current.ToString());

        return result;
    }

    /// <summary>
    /// 发送到企微群前，自动截断【排查/执行 SQL】及其下方所有仅供运维内部排查的内容，避免发给客户或同事。
    /// </summary>
    /// <param name="raw">原始消息文本。</param>
    /// <returns>截断内部排查内容后的可发送文本；输入为空时返回空字符串。</returns>
    public static string StripInternalOpsSection(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        var match = InternalSectionMarkerRegex().Match(raw);
        var cut = match.Success ? raw[..match.Index] : raw;
        return cut.TrimEnd('\r', '\n', ' ', '\t', '-');
    }

    /// <summary>
    /// 创建用于识别内部排查章节标题的正则表达式。
    /// </summary>
    /// <returns>用于匹配内部排查章节起始标记的正则表达式。</returns>
    [GeneratedRegex(@"^[\s#>*\-]*【\s*(排查\s*/\s*执行\s*SQL|排查\s*SQL|执行\s*SQL|内部排查[^】]*|内部根因[^】]*)\s*】", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex InternalSectionMarkerRegex();

    /// <summary>
    /// 创建用于校验中国大陆 11 位手机号的正则表达式。
    /// </summary>
    /// <returns>用于匹配有效手机号格式的正则表达式。</returns>
    [GeneratedRegex(@"^1[3-9]\d{9}$")]
    private static partial Regex MobileRegex();
}
