namespace OpsCopilot.Web.Models;

public class WeComBot
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string WebhookUrl { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}

public class WeComBotUpsertRequest
{
    public string Name { get; set; } = string.Empty;
    public string WebhookUrl { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
}

public class WeComSendRequest
{
    public long BotId { get; set; }
    public string Content { get; set; } = string.Empty;
    /// <summary>
    /// "markdown" 或 "text"
    /// </summary>
    public string MsgType { get; set; } = "markdown";
    public bool MentionAll { get; set; }
    /// <summary>
    /// 需要 @ 的人员（支持手机号、企微 UserId 或 @all，多个用逗号/空格分隔）
    /// </summary>
    public string? MentionTargets { get; set; }
    /// <summary>
    /// 可选：若是从某张知识卡直接发送，自动累加该卡片使用次数
    /// </summary>
    public long? KnowledgeItemId { get; set; }
    /// <summary>
    /// 可选：随文本/Markdown 回复一同发送到企微群的参考配图文件名列表
    /// </summary>
    public List<string>? ImageFileNames { get; set; }
}
