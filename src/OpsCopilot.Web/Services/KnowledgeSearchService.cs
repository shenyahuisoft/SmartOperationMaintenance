using System.Text.RegularExpressions;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Services;

/// <summary>
/// 本地零延迟混合搜索引擎：结合关键词标签反向命中、英文/数字报错码精准匹配与中文 N-Gram 权重评分
/// </summary>
public partial class KnowledgeSearchService(KnowledgeRepository repository)
{
    private static readonly string[] StopWords =
    [
        "你好", "您好", "请问", "一下", "帮我", "帮忙", "看看", "为什么", "怎么", "如何",
        "什么", "这个", "那个", "现在", "一直", "还是", "不行", "不了", "出现", "提示",
        "问题", "系统", "同事", "麻烦", "谢谢", "大佬", "老师", "在吗"
    ];

    public async Task<List<KnowledgeSearchResult>> SearchAsync(string query, string? category = null, int topK = 15)
    {
        var allItems = await repository.GetAllAsync(category, "frequent");
        if (string.IsNullOrWhiteSpace(query))
        {
            return allItems
                .Take(topK)
                .Select(i => new KnowledgeSearchResult { Item = i, Score = 0 })
                .ToList();
        }

        var normalizedQuery = NormalizeText(query);
        var cleanedQuery = StripStopWords(normalizedQuery);
        if (string.IsNullOrWhiteSpace(cleanedQuery))
        {
            cleanedQuery = normalizedQuery;
        }

        var alphaTokens = ExtractAlphaNumericTokens(normalizedQuery);
        var cjkBigrams = ExtractCjkNGrams(cleanedQuery, 2);
        var cjkTrigrams = ExtractCjkNGrams(cleanedQuery, 3);

        var results = new List<KnowledgeSearchResult>();

        foreach (var item in allItems)
        {
            var matchedTerms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            double score = 0;

            var titleLower = NormalizeText(item.Title);
            var kwLower = NormalizeText(item.Keywords);
            var replyLower = NormalizeText(item.StandardReply);
            var notesLower = NormalizeText(item.RootCauseNotes);
            var catLower = NormalizeText(item.Category);

            // 1. 完整短语直接包含加分
            if (cleanedQuery.Length >= 2)
            {
                if (titleLower.Contains(cleanedQuery))
                {
                    score += 35;
                    matchedTerms.Add(cleanedQuery);
                }
                if (kwLower.Contains(cleanedQuery))
                {
                    score += 30;
                    matchedTerms.Add(cleanedQuery);
                }
                if (replyLower.Contains(cleanedQuery) || notesLower.Contains(cleanedQuery))
                {
                    score += 12;
                    matchedTerms.Add(cleanedQuery);
                }
            }

            // 2. 知识卡预设关键词标签反向匹配（提问中包含卡片上的触发词）
            var itemKeywordTags = SplitKeywordTags(item.Keywords);
            foreach (var tag in itemKeywordTags)
            {
                var normTag = NormalizeText(tag);
                if (normTag.Length < 2) continue;

                if (normalizedQuery.Contains(normTag))
                {
                    score += 24 + Math.Min(normTag.Length, 8);
                    matchedTerms.Add(tag);
                }
                else if (cleanedQuery.Length >= 2 && normTag.Contains(cleanedQuery))
                {
                    score += 14;
                    matchedTerms.Add(tag);
                }
            }

            // 3. 报错码 / 英文标识符 / 数字代码精准匹配（如 504, ORA-01, NullReference）
            foreach (var token in alphaTokens)
            {
                bool hit = false;
                if (titleLower.Contains(token)) { score += 25; hit = true; }
                if (kwLower.Contains(token)) { score += 22; hit = true; }
                if (notesLower.Contains(token)) { score += 14; hit = true; }
                if (replyLower.Contains(token)) { score += 10; hit = true; }
                if (hit) matchedTerms.Add(token);
            }

            // 4. 中文 3-gram 与 2-gram 加权覆盖度
            foreach (var tri in cjkTrigrams)
            {
                if (titleLower.Contains(tri)) { score += 8.0; matchedTerms.Add(tri); }
                else if (kwLower.Contains(tri)) { score += 7.0; matchedTerms.Add(tri); }
                else if (catLower.Contains(tri)) { score += 5.0; matchedTerms.Add(tri); }
                else if (replyLower.Contains(tri)) { score += 2.5; }
                else if (notesLower.Contains(tri)) { score += 2.0; }
            }

            foreach (var bi in cjkBigrams)
            {
                if (titleLower.Contains(bi)) { score += 4.0; matchedTerms.Add(bi); }
                else if (kwLower.Contains(bi)) { score += 3.5; matchedTerms.Add(bi); }
                else if (catLower.Contains(bi)) { score += 2.5; }
                else if (replyLower.Contains(bi)) { score += 1.0; }
                else if (notesLower.Contains(bi)) { score += 0.8; }
            }

            if (score >= 4.0)
            {
                // 高频问题微弱加权作为同分优先排序
                score += Math.Log10(item.UseCount + 1) * 1.5;

                results.Add(new KnowledgeSearchResult
                {
                    Item = item,
                    Score = Math.Round(score, 1),
                    MatchedTerms = matchedTerms.Take(6).ToList()
                });
            }
        }

        return results
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => r.Item.UseCount)
            .Take(topK)
            .ToList();
    }

    /// <summary>
    /// 入库前检测相似历史卡片，防止重复记录
    /// </summary>
    public async Task<List<KnowledgeSearchResult>> FindSimilarCardsAsync(ExtractedCardDto candidate, int topK = 3)
    {
        var combinedQuery = $"{candidate.Title} {candidate.Keywords}";
        var matches = await SearchAsync(combinedQuery, null, topK: 5);
        return matches
            .Where(m => m.Score >= 18.0)
            .Take(topK)
            .ToList();
    }

    private static string NormalizeText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        return input.Trim().ToLowerInvariant();
    }

    private static string StripStopWords(string text)
    {
        var result = text;
        foreach (var sw in StopWords)
        {
            result = result.Replace(sw, " ");
        }
        return result.Trim();
    }

    private static List<string> SplitKeywordTags(string keywords)
    {
        if (string.IsNullOrWhiteSpace(keywords)) return [];
        return keywords
            .Split([',', '，', ';', '；', '\n', '|', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> ExtractAlphaNumericTokens(string text)
    {
        return AlphaNumRegex().Matches(text)
            .Select(m => m.Value)
            .Where(v => v.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> ExtractCjkNGrams(string text, int n)
    {
        var grams = new HashSet<string>();
        var segments = CjkSegmentRegex().Matches(text);
        foreach (Match seg in segments)
        {
            var val = seg.Value;
            if (val.Length < n) continue;
            for (int i = 0; i <= val.Length - n; i++)
            {
                grams.Add(val.Substring(i, n));
            }
        }
        return grams.ToList();
    }

    [GeneratedRegex(@"[a-zA-Z0-9_\-\.]{2,}")]
    private static partial Regex AlphaNumRegex();

    [GeneratedRegex(@"[\u4e00-\u9fff]{2,}")]
    private static partial Regex CjkSegmentRegex();
}
