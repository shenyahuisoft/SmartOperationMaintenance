namespace OpsCopilot.Web.Models;

public class AppSettingsConfig
{
    public string ApiKey { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string ModelName { get; set; } = "deepseek-chat";
    public string ReplyTone { get; set; } = "礼貌干练、分步骤说明、方便同事直接照着操作";
}

public class AppSettingsViewDto
{
    public bool HasApiKey { get; set; }
    public string ApiKeyMasked { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string ModelName { get; set; } = "deepseek-chat";
    public string ReplyTone { get; set; } = string.Empty;
}

public class UpdateSettingsRequest
{
    /// <summary>
    /// 为空或不传表示保持原密钥不变；传入新值则更新；传入 "__CLEAR__" 清空
    /// </summary>
    public string? ApiKey { get; set; }
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string ModelName { get; set; } = "deepseek-chat";
    public string ReplyTone { get; set; } = "礼貌干练、分步骤说明、方便同事直接照着操作";
}

public class TestConnectionRequest
{
    public string? ApiKey { get; set; }
    public string? BaseUrl { get; set; }
    public string? ModelName { get; set; }
}

public class ExtractChatRequest
{
    public string RawChatText { get; set; } = string.Empty;
}

public class ExtractedCardDto
{
    public string Title { get; set; } = string.Empty;
    public string Category { get; set; } = "通用问题";
    public string Keywords { get; set; } = string.Empty;
    public string RootCauseNotes { get; set; } = string.Empty;
    public string StandardReply { get; set; } = string.Empty;
}

public class ExtractChatResponse
{
    public ExtractedCardDto Card { get; set; } = new();
    public List<KnowledgeSearchResult> SimilarItems { get; set; } = [];
}

public class SmartMergeRequest
{
    public long ExistingId { get; set; }
    public ExtractedCardDto NewCard { get; set; } = new();
}

public class AiAskRequest
{
    public string Question { get; set; } = string.Empty;
}

public class AiAskResponse
{
    public string Answer { get; set; } = string.Empty;
    public bool FoundInKnowledgeBase { get; set; }
    public List<KnowledgeItem> ReferencedItems { get; set; } = [];
}

public class AiSummaryRequest
{
    public string? Category { get; set; }
    public int TopN { get; set; } = 15;
    /// <summary>
    /// "faq": 面向同事的常见系统问题自助排查清单；"weekly": 面向自己的运维答疑高频复盘周报
    /// </summary>
    public string Mode { get; set; } = "faq";
}
