using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Services;

public record AiStreamChunk(string Type, string? Content = null, bool? Found = null, List<KnowledgeItem>? ReferencedItems = null);

public class DeepSeekService(
    IHttpClientFactory httpClientFactory,
    SettingsRepository settingsRepository,
    KnowledgeRepository knowledgeRepository,
    KnowledgeSearchService searchService)
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public async Task<(bool Success, string Message, long ElapsedMs)> TestConnectionAsync(TestConnectionRequest req, CancellationToken ct = default)
    {
        var saved = await settingsRepository.GetConfigAsync();
        var apiKey = !string.IsNullOrWhiteSpace(req.ApiKey) && !req.ApiKey.Contains("****")
            ? req.ApiKey.Trim()
            : saved.ApiKey;
        var baseUrl = !string.IsNullOrWhiteSpace(req.BaseUrl) ? req.BaseUrl.Trim().TrimEnd('/') : saved.BaseUrl;
        var model = !string.IsNullOrWhiteSpace(req.ModelName) ? req.ModelName.Trim() : saved.ModelName;

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return (false, "请先填写 DeepSeek API Key", 0);
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var payload = new
            {
                model,
                messages = new[]
                {
                    new { role = "user", content = "连通性测试，请仅回复“OK”两个字母。" }
                },
                max_tokens = 10,
                temperature = 0.0
            };

            var reply = await SendChatCompletionAsync(apiKey, baseUrl, payload, ct);
            sw.Stop();
            return (true, $"连接成功（模型：{model}，响应：{reply.Trim()}）", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return (false, $"连接失败：{ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// 将企微原始聊天记录或随手笔记提炼为标准运维知识卡
    /// </summary>
    public async Task<ExtractedCardDto> ExtractCardFromChatAsync(string rawChatText, CancellationToken ct = default)
    {
        var cfg = await EnsureConfiguredAsync();
        var existingCategories = await knowledgeRepository.GetDistinctCategoriesAsync();
        var catHint = existingCategories.Count > 0
            ? string.Join("、", existingCategories)
            : "OA审批、账号权限、报表导出、数据同步、系统配置、通用问题";

        var systemPrompt = $$"""
            你是一名资深企业内部系统运维工程师的知识整理助手。
            用户会粘贴一段来自“企业微信”的日常答疑聊天记录（可能包含时间戳、同事姓名、口语废话、多轮排查对话）或一段随手写的排障笔记。
            请将其清洗、脱敏并提炼成一张标准、可复用的【运维问答知识卡片】，严格以 JSON 对象输出。

            提炼要求：
            1. 隐私与具体单号脱敏：剔除同事真实姓名、寒暄废话；标准回复话术中如果出现某个人专属的具体单号/工号/手机号，请替换为通用提示（如“你的【单号】”或“你的【工号】”），但务必完整保留【系统名称、菜单路径、报错码、报错原文】！
            2. 分类（category）：优先从已有分类中选择最贴切的一个（已有分类：{{catHint}}）；若都不合适，请起一个 2~6 字的简洁系统/模块分类名。
            3. 常见问法与关键词（keywords）：提炼 5~8 个检索触发词，用英文逗号加空格分隔（既要包含核心报错码/菜单名，也要补充同事日常可能使用的不同口语问法，如“推不动, 卡在同步中, 没反应”）。
            4. 根因与内部备忘（rootCauseNotes）：写给运维工程师自己看的内部笔记（问题背后的技术/业务原因、后台排查路径、涉及的表或配置项；若对话中未提及深层原因，简要总结触发条件即可）。
            5. 标准回复话术（standardReply）：下次别的同事问同样问题时，可直接复制粘贴发给对方的回复文本。语气风格要求：{{cfg.ReplyTone}}。不要使用 Markdown 标题符号（#），用清晰的换行和 1. 2. 3. 编号即可，方便在企业微信对话框直接阅读。

            必须严格输出如下 JSON 结构：
            {
              "title": "简明准确的标准问题标题",
              "category": "分类名称",
              "keywords": "关键词1, 口语问法2, 报错码3, ...",
              "rootCauseNotes": "内部根因与排查备忘",
              "standardReply": "可直接发给企业微信同事的标准回复话术"
            }
            """;

        var payload = new
        {
            model = cfg.ModelName,
            messages = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = $"以下是原始聊天记录或排障记录：\n\n{rawChatText}" }
            },
            response_format = new { type = "json_object" },
            temperature = 0.2
        };

        var jsonText = await SendChatCompletionAsync(cfg.ApiKey, cfg.BaseUrl, payload, ct);
        var card = JsonSerializer.Deserialize<ExtractedCardDto>(CleanupJsonFence(jsonText), JsonOpts)
                   ?? throw new InvalidOperationException("AI 返回格式解析失败");
        return card;
    }

    /// <summary>
    /// 将新提炼的补充案例与已有旧知识卡智能合并
    /// </summary>
    public async Task<ExtractedCardDto> SmartMergeCardAsync(KnowledgeItem existing, ExtractedCardDto incoming, CancellationToken ct = default)
    {
        var cfg = await EnsureConfiguredAsync();
        var systemPrompt = $$"""
            你是一名企业运维知识库维护助手。现有一张【旧知识卡】和一条新发生的【补充案例卡】，它们属于同一类问题。
            请将两者合并升级为一张更完善、无冗余的知识卡（保留旧卡核心信息，融合新案例中的新触发关键词、补充根因或特殊分支处理步骤）。
            标准回复话术语气风格：{{cfg.ReplyTone}}，适合企业微信纯文本阅读（勿用 # 标题语法）。

            严格输出 JSON 结构：
            {
              "title": "合并后的标准标题",
              "category": "分类名称",
              "keywords": "去重合并后的关键词与口语问法（逗号分隔）",
              "rootCauseNotes": "合并后的根因与内部排查备忘",
              "standardReply": "合并完善后的企业微信标准回复话术"
            }
            """;

        var userContent = $"""
            【旧知识卡】
            标题：{existing.Title}
            分类：{existing.Category}
            关键词：{existing.Keywords}
            根因备忘：{existing.RootCauseNotes}
            标准回复：{existing.StandardReply}

            【新补充案例】
            标题：{incoming.Title}
            分类：{incoming.Category}
            关键词：{incoming.Keywords}
            根因备忘：{incoming.RootCauseNotes}
            标准回复：{incoming.StandardReply}
            """;

        var payload = new
        {
            model = cfg.ModelName,
            messages = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userContent }
            },
            response_format = new { type = "json_object" },
            temperature = 0.2
        };

        var jsonText = await SendChatCompletionAsync(cfg.ApiKey, cfg.BaseUrl, payload, ct);
        return JsonSerializer.Deserialize<ExtractedCardDto>(CleanupJsonFence(jsonText), JsonOpts)
               ?? incoming;
    }

    /// <summary>
    /// 基于本地知识库进行跨条目语义匹配，并流式生成可直接发给企微同事的回复
    /// </summary>
    public async IAsyncEnumerable<AiStreamChunk> DraftReplyStreamAsync(
        string question,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var cfg = await EnsureConfiguredAsync();
        var allItems = await knowledgeRepository.GetAllAsync(null, "frequent");

        if (allItems.Count == 0)
        {
            yield return new AiStreamChunk("meta", Found: false, ReferencedItems: []);
            yield return new AiStreamChunk("delta", Content: "当前本地知识库还是空的，请先在【随手收录】中添加日常问题记录。");
            yield break;
        }

        // 先用本地搜索把最可能相关的条目排在前面，同时补充其余条目进入候选上下文（最多 60 条完整知识卡）
        var localRanked = await searchService.SearchAsync(question, null, topK: 25);
        var selectedDict = new Dictionary<long, KnowledgeItem>();
        foreach (var r in localRanked)
        {
            selectedDict[r.Item.Id] = r.Item;
        }
        foreach (var item in allItems)
        {
            if (selectedDict.Count >= 60) break;
            selectedDict.TryAdd(item.Id, item);
        }

        var kbBuilder = new StringBuilder();
        foreach (var item in selectedDict.Values)
        {
            kbBuilder.AppendLine($"[ID:{item.Id}] 分类：{item.Category} | 标题：{item.Title}");
            if (!string.IsNullOrWhiteSpace(item.Keywords))
                kbBuilder.AppendLine($"触发词：{item.Keywords}");
            if (!string.IsNullOrWhiteSpace(item.RootCauseNotes))
                kbBuilder.AppendLine($"内部根因参考：{item.RootCauseNotes}");
            kbBuilder.AppendLine($"标准回复方案：{item.StandardReply}");
            kbBuilder.AppendLine("----------------------------------------");
        }

        var systemPrompt = $$"""
            你是运维工程师的“企业微信秒回副驾驶”。
            下面提供了运维工程师本人沉淀的【历史真实运维知识库】。同事现在发来了一个提问，请你严格基于知识库中的已知方案，替运维工程师拟定一段可直接复制发送给同事的回复话术。

            【严格输出格式（必须遵守）】
            第一行必须且只能输出命中的知识卡 ID 列表，格式为：`REFS: 1,5`（若多条组合则英文逗号分隔；若知识库中没有任何相关记录，第一行输出 `REFS: NONE`）。
            第二行开始直接输出回复正文（不要输出“好的”、“回复如下”等多余前缀，也不要用 # 号标题，保持纯文本分点清晰，方便直接粘贴到企业微信聊天框）。

            【核心准则】
            1. 严禁瞎编知识库中不存在的系统功能、菜单路径或解决方案！
            2. 如果第一行是 `REFS: NONE`，正文请简短提示运维工程师：“知识库中暂未收录与该问题匹配的方案。建议人工排查解决后，将聊天记录粘贴到【随手收录】中沉淀。”
            3. SQL 与脚本保留及自动拼参：如果命中的知识卡（无论是“内部根因参考”还是“标准回复方案”）中包含 SQL 语句、排查脚本或命令模板，请务必完整打印出来；如果同事的提问（或截图识别文本）中提供了具体的单号、工号、账号、ID、日期等参数，请自动将这些参数替换/拼接到对应的 SQL 语句中（若提供了多个单号则自动拼成 `IN (...)` 或多条语句），方便运维工程师直接复制执行。若同时有对外回复话术和内部排查 SQL，请先输出对外回复话术，再在末尾另起一行附上 `【排查/执行 SQL】` 块。
            4. 回复语气风格：{{cfg.ReplyTone}}。

            【历史真实运维知识库】
            {{kbBuilder}}
            """;

        var payload = new
        {
            model = cfg.ModelName,
            messages = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = $"同事发来的企业微信提问：\n{question}" }
            },
            stream = true,
            temperature = 0.2
        };

        var headerParsed = false;
        var headerBuffer = new StringBuilder();

        await foreach (var delta in StreamChatCompletionAsync(cfg.ApiKey, cfg.BaseUrl, payload, ct))
        {
            if (!headerParsed)
            {
                headerBuffer.Append(delta);
                var bufStr = headerBuffer.ToString();
                var newlineIdx = bufStr.IndexOf('\n');

                if (newlineIdx >= 0)
                {
                    headerParsed = true;
                    var firstLine = bufStr[..newlineIdx].Trim();
                    var remainder = bufStr[(newlineIdx + 1)..].TrimStart('\r', '\n');
                    if (remainder.StartsWith("---"))
                    {
                        remainder = remainder[3..].TrimStart('\r', '\n');
                    }

                    if (firstLine.StartsWith("REFS:", StringComparison.OrdinalIgnoreCase))
                    {
                        var refPart = firstLine[5..].Trim();
                        var refItems = ParseReferencedItems(refPart, selectedDict);
                        yield return new AiStreamChunk("meta", Found: refItems.Count > 0, ReferencedItems: refItems);
                        if (!string.IsNullOrEmpty(remainder))
                        {
                            yield return new AiStreamChunk("delta", Content: remainder);
                        }
                    }
                    else
                    {
                        // 兜底：如果模型未输出 REFS 头，不丢失任何文本
                        yield return new AiStreamChunk("meta", Found: true, ReferencedItems: []);
                        yield return new AiStreamChunk("delta", Content: bufStr);
                    }
                }
                else if (headerBuffer.Length > 60 && !bufStr.StartsWith("REF", StringComparison.OrdinalIgnoreCase))
                {
                    headerParsed = true;
                    yield return new AiStreamChunk("meta", Found: true, ReferencedItems: []);
                    yield return new AiStreamChunk("delta", Content: bufStr);
                }
            }
            else
            {
                yield return new AiStreamChunk("delta", Content: delta);
            }
        }

        if (!headerParsed && headerBuffer.Length > 0)
        {
            yield return new AiStreamChunk("meta", Found: false, ReferencedItems: []);
            yield return new AiStreamChunk("delta", Content: headerBuffer.ToString());
        }
    }

    /// <summary>
    /// 一键汇总生成《常见问题自助排查 FAQ》或《近期高频运维答疑复盘报告》
    /// </summary>
    public async IAsyncEnumerable<string> GenerateSummaryStreamAsync(
        AiSummaryRequest req,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var cfg = await EnsureConfiguredAsync();
        var items = await knowledgeRepository.GetAllAsync(req.Category, "frequent");
        var topItems = items.Take(Math.Clamp(req.TopN, 3, 50)).ToList();

        if (topItems.Count == 0)
        {
            yield return "当前筛选条件下暂无知识卡片可汇总。";
            yield break;
        }

        var dataBuilder = new StringBuilder();
        int rank = 1;
        foreach (var item in topItems)
        {
            dataBuilder.AppendLine($"{rank++}. 【{item.Category}】{item.Title}（累计被问/复用 {item.UseCount} 次）");
            dataBuilder.AppendLine($"   - 常见现象/关键词：{item.Keywords}");
            dataBuilder.AppendLine($"   - 内部根因：{item.RootCauseNotes}");
            dataBuilder.AppendLine($"   - 标准解决步骤：{item.StandardReply}");
            dataBuilder.AppendLine();
        }

        var prompt = req.Mode == "weekly"
            ? """
              请基于以下运维工程师日常积累的高频答疑数据，撰写一份结构清晰、专业的《运维答疑高频问题复盘与优化建议报告》（Markdown 格式，适合用于运维周报/月报汇报）。
              包含以下章节：
              1. **答疑整体概况**（高频模块分布与痛点归纳）
              2. **Top 高频问题与根因剖析**（按系统模块归类总结核心原因）
              3. **系统改进与减负建议**（针对高频重复提问，提出哪些可以通过前端提示优化、产品逻辑改进或权限自助化从根源消除）
              """
            : """
              请基于以下高频答疑卡片，整理成一份可直接发布到公司企业微信群公告或内部文档的《系统常见问题自助排查指南 (FAQ)》（Markdown 格式）。
              要求：
              1. 按【系统/模块分类】分章节排版，条理清晰、阅读友好；
              2. 每条采用 **Q：同事常问的问题现象** / **A：清晰的分步自查与解决方法**；
              3. 自动隐去仅供运维内部查看的数据库表名/敏感后台细节，只保留普通同事可自行操作的步骤与需要找运维协助时的信息提供规范（如提供单号/工号）。
              """;

        var payload = new
        {
            model = cfg.ModelName,
            messages = new[]
            {
                new { role = "system", content = prompt },
                new { role = "user", content = $"以下是待汇总的知识库高频记录：\n\n{dataBuilder}" }
            },
            stream = true,
            temperature = 0.3
        };

        await foreach (var delta in StreamChatCompletionAsync(cfg.ApiKey, cfg.BaseUrl, payload, ct))
        {
            yield return delta;
        }
    }

    private static List<KnowledgeItem> ParseReferencedItems(string refPart, Dictionary<long, KnowledgeItem> dict)
    {
        if (string.IsNullOrWhiteSpace(refPart) || refPart.Equals("NONE", StringComparison.OrdinalIgnoreCase))
            return [];

        var list = new List<KnowledgeItem>();
        var parts = refPart.Split([',', '，', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var p in parts)
        {
            var cleaned = p.Replace("ID:", "", StringComparison.OrdinalIgnoreCase).Trim('[', ']');
            if (long.TryParse(cleaned, out var id) && dict.TryGetValue(id, out var item))
            {
                list.Add(item);
            }
        }
        return list;
    }

    private async Task<AppSettingsConfig> EnsureConfiguredAsync()
    {
        var cfg = await settingsRepository.GetConfigAsync();
        if (string.IsNullOrWhiteSpace(cfg.ApiKey))
        {
            throw new InvalidOperationException("尚未配置 DeepSeek API Key，请点击右上角【API 设置】填入密钥。");
        }
        return cfg;
    }

    private async Task<string> SendChatCompletionAsync(string apiKey, string baseUrl, object payload, CancellationToken ct)
    {
        var body = await PostChatAsync(apiKey, baseUrl, payload, ct);
        using var doc = JsonDocument.Parse(body);
        var content = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString();

        return content ?? string.Empty;
    }

    /// <summary>
    /// 带 Function Calling 工具定义的非流式对话，返回模型原始 assistant 消息（含 tool_calls / reasoning_content），
    /// 供排查 Agent 原样回填到对话历史中
    /// </summary>
    public async Task<JsonObject> ChatWithToolsAsync(JsonArray messages, JsonArray? tools, CancellationToken ct = default)
    {
        var cfg = await EnsureConfiguredAsync();
        var payload = new JsonObject
        {
            ["model"] = cfg.ModelName,
            ["messages"] = messages.DeepClone(),
            ["temperature"] = 0.1
        };
        if (tools is { Count: > 0 })
        {
            payload["tools"] = tools.DeepClone();
            payload["tool_choice"] = "auto";
        }

        var body = await PostChatAsync(cfg.ApiKey, cfg.BaseUrl, payload, ct);
        var root = JsonNode.Parse(body)
                   ?? throw new InvalidOperationException("DeepSeek 返回内容为空");
        var message = root["choices"]?[0]?["message"] as JsonObject
                      ?? throw new InvalidOperationException("DeepSeek 返回格式异常：缺少 choices[0].message");

        var result = message.DeepClone().AsObject();
        result["role"] ??= "assistant";
        return result;
    }

    private async Task<string> PostChatAsync(string apiKey, string baseUrl, object payload, CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient("DeepSeek");
        var endpoint = BuildChatEndpoint(baseUrl);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        var json = payload is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(payload);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"DeepSeek API 返回错误 ({(int)response.StatusCode})：{ExtractApiError(body)}");
        }

        return body;
    }

    private async IAsyncEnumerable<string> StreamChatCompletionAsync(
        string apiKey,
        string baseUrl,
        object payload,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient("DeepSeek");
        var endpoint = BuildChatEndpoint(baseUrl);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var errBody = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"DeepSeek API 返回错误 ({(int)response.StatusCode})：{ExtractApiError(errBody)}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!ct.IsCancellationRequested && await reader.ReadLineAsync(ct) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;

            var data = line[5..].Trim();
            if (data == "[DONE]") yield break;

            string? deltaText = null;
            try
            {
                using var doc = JsonDocument.Parse(data);
                var choices = doc.RootElement.GetProperty("choices");
                if (choices.GetArrayLength() > 0)
                {
                    var delta = choices[0].GetProperty("delta");
                    if (delta.TryGetProperty("content", out var contentProp) && contentProp.ValueKind == JsonValueKind.String)
                    {
                        deltaText = contentProp.GetString();
                    }
                }
            }
            catch
            {
                // 忽略非标准心跳行
            }

            if (!string.IsNullOrEmpty(deltaText))
            {
                yield return deltaText;
            }
        }
    }

    private static string BuildChatEndpoint(string baseUrl)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            return trimmed;
        return $"{trimmed}/chat/completions";
    }

    private static string ExtractApiError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg))
            {
                return msg.GetString() ?? body;
            }
        }
        catch { }
        return body.Length > 200 ? body[..200] : body;
    }

    private static string CleanupJsonFence(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("```"))
        {
            var firstNewline = trimmed.IndexOf('\n');
            if (firstNewline > 0)
            {
                trimmed = trimmed[(firstNewline + 1)..];
            }
            if (trimmed.EndsWith("```"))
            {
                trimmed = trimmed[..^3];
            }
        }
        return trimmed.Trim();
    }
}
