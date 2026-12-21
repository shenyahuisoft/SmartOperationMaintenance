namespace OpsCopilot.Web.Models;

/// <summary>
/// 运维问答知识卡片实体（对应 SQLite 表 knowledge_items）
/// </summary>
public class KnowledgeItem
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Category { get; set; } = "通用问题";
    public string Keywords { get; set; } = string.Empty;
    public string RootCauseNotes { get; set; } = string.Empty;
    public string StandardReply { get; set; } = string.Empty;
    public string SourceRawText { get; set; } = string.Empty;
    public int UseCount { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? LastUsedAt { get; set; }
    public List<KnowledgeImageDto> Images { get; set; } = [];
}

public class KnowledgeImageDto
{
    public long Id { get; set; }
    public long KnowledgeId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string Caption { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public string Url => $"api/knowledge/images/{FileName}";
}

public class KnowledgeImageInput
{
    public string FileName { get; set; } = string.Empty;
    public string Caption { get; set; } = string.Empty;
}

public class KnowledgeUpsertRequest
{
    public string Title { get; set; } = string.Empty;
    public string Category { get; set; } = "通用问题";
    public string Keywords { get; set; } = string.Empty;
    public string RootCauseNotes { get; set; } = string.Empty;
    public string StandardReply { get; set; } = string.Empty;
    public string SourceRawText { get; set; } = string.Empty;
    public List<KnowledgeImageInput> Images { get; set; } = [];
}

public class KnowledgeSearchResult
{
    public KnowledgeItem Item { get; set; } = new();
    public double Score { get; set; }
    public List<string> MatchedTerms { get; set; } = [];
}

public class CategoryStatDto
{
    public string Category { get; set; } = string.Empty;
    public int Count { get; set; }
    public int TotalUses { get; set; }
}

public class DashboardStatsDto
{
    public int TotalItems { get; set; }
    public int TotalUses { get; set; }
    public int CategoryCount { get; set; }
    public List<CategoryStatDto> Categories { get; set; } = [];
    public List<KnowledgeItem> TopFrequentItems { get; set; } = [];
}
