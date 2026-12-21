using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Services;

/// <summary>
/// 企业微信智能机器人（API 长连接模式）后台常驻服务
/// 主动连接 wss://openws.work.weixin.qq.com，无需公网 IP 或内网穿透，接收单聊/群聊 @ 提问并流式回复
/// </summary>
public partial class WeComAiBotBackgroundService(
    IServiceScopeFactory scopeFactory,
    ILogger<WeComAiBotBackgroundService> logger) : BackgroundService
{
    private const string GatewayUrl = "wss://openws.work.weixin.qq.com";

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentQueue<string> _recentMsgIds = new();
    private readonly ConcurrentDictionary<string, byte> _seenMsgIds = new();

    private CancellationTokenSource? _reconnectCts;
    private volatile bool _isConnected;
    private volatile bool _enabled;
    private string _currentBotId = string.Empty;
    private string _stateText = "初始化中";
    private string? _lastConnectedAt;
    private string? _lastMessageAt;
    private string? _lastError;
    private int _handledCount;

    public AiBotStatusDto GetStatus() => new()
    {
        Enabled = _enabled,
        IsConnected = _isConnected,
        StateText = _stateText,
        BotId = _currentBotId,
        LastConnectedAt = _lastConnectedAt,
        LastMessageAt = _lastMessageAt,
        LastError = _lastError,
        HandledCount = _handledCount
    };

    public void TriggerReconnect()
    {
        try { _reconnectCts?.Cancel(); } catch { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 等待应用完成数据库初始化
        await Task.Delay(1200, stoppingToken);

        int retryDelaySec = 3;
        while (!stoppingToken.IsCancellationRequested)
        {
            AiBotConfig cfg;
            try
            {
                using var scope = scopeFactory.CreateScope();
                var settingsRepo = scope.ServiceProvider.GetRequiredService<SettingsRepository>();
                cfg = await settingsRepo.GetAiBotConfigAsync();
            }
            catch (Exception ex)
            {
                _stateText = "读取配置失败";
                _lastError = ex.Message;
                await Task.Delay(5000, stoppingToken);
                continue;
            }

            _enabled = cfg.Enabled;
            _currentBotId = cfg.BotId;

            if (!cfg.Enabled || string.IsNullOrWhiteSpace(cfg.BotId) || string.IsNullOrWhiteSpace(cfg.Secret))
            {
                _isConnected = false;
                _stateText = cfg.Enabled ? "未配置 BotID/Secret" : "已停用";
                _reconnectCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), _reconnectCts.Token);
                }
                catch (OperationCanceledException) { }
                continue;
            }

            _reconnectCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var sessionCt = _reconnectCts.Token;

            try
            {
                await RunSessionAsync(cfg, sessionCt);
                retryDelaySec = 3;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                // 配置变更主动触发重连
                retryDelaySec = 1;
            }
            catch (Exception ex)
            {
                _isConnected = false;
                _stateText = "连接断开，准备重连";
                _lastError = ex.Message;
                logger.LogWarning(ex, "企业微信智能机器人长连接异常断开，将在 {Delay}s 后重连", retryDelaySec);
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(retryDelaySec), stoppingToken);
                }
                catch (OperationCanceledException) { break; }
                retryDelaySec = Math.Min(retryDelaySec * 2, 30);
            }
        }
    }

    private async Task RunSessionAsync(AiBotConfig cfg, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);

        _stateText = "正在连接企微网关...";
        await ws.ConnectAsync(new Uri(GatewayUrl), ct);

        var subscribeReqId = $"sub_{Guid.NewGuid():N}";
        var subscribePayload = new
        {
            cmd = "aibot_subscribe",
            headers = new { req_id = subscribeReqId },
            body = new
            {
                bot_id = cfg.BotId,
                secret = cfg.Secret
            }
        };

        await SendJsonAsync(ws, subscribePayload, ct);

        // 等待订阅确认帧
        var ackText = await ReceiveSingleMessageAsync(ws, ct);
        if (string.IsNullOrEmpty(ackText))
            throw new InvalidOperationException("企微网关未返回订阅响应");

        using (var ackDoc = JsonDocument.Parse(ackText))
        {
            var errCode = ackDoc.RootElement.TryGetProperty("errcode", out var ec) ? ec.GetInt32() : -1;
            var errMsg = ackDoc.RootElement.TryGetProperty("errmsg", out var em) ? em.GetString() : ackText;
            if (errCode != 0)
            {
                throw new InvalidOperationException($"机器人订阅鉴权失败 ({errCode})：{errMsg}");
            }
        }

        _isConnected = true;
        _stateText = "长连接在线";
        _lastError = null;
        _lastConnectedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        logger.LogInformation("企业微信智能机器人长连接订阅成功！BotID={BotId}", cfg.BotId);

        using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeatTask = RunHeartbeatLoopAsync(ws, heartbeatCts.Token);

        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var rawJson = await ReceiveSingleMessageAsync(ws, ct);
                if (rawJson is null) break;

                _ = HandleIncomingFrameAsync(ws, rawJson, ct);
            }
        }
        finally
        {
            _isConnected = false;
            await heartbeatCts.CancelAsync();
            try { await heartbeatTask; } catch { }
        }
    }

    private async Task RunHeartbeatLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(25));
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (ws.State != WebSocketState.Open) break;
            var pingPayload = new
            {
                cmd = "ping",
                headers = new { req_id = $"ping_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}" }
            };
            await SendJsonAsync(ws, pingPayload, ct);
        }
    }

    private async Task HandleIncomingFrameAsync(ClientWebSocket ws, string rawJson, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;

            if (!root.TryGetProperty("cmd", out var cmdProp))
                return;

            var cmd = cmdProp.GetString();
            var reqId = root.TryGetProperty("headers", out var hdr) && hdr.TryGetProperty("req_id", out var rq)
                ? rq.GetString() ?? string.Empty
                : string.Empty;

            if (string.IsNullOrEmpty(reqId) || !root.TryGetProperty("body", out var body))
                return;

            if (cmd == "aibot_event_callback")
            {
                var eventType = body.TryGetProperty("event", out var evt) && evt.TryGetProperty("eventtype", out var et)
                    ? et.GetString()
                    : null;
                if (eventType == "enter_chat")
                {
                    await SendWelcomeMessageAsync(ws, reqId, ct);
                }
                return;
            }

            if (cmd != "aibot_msg_callback")
                return;

            var msgId = body.TryGetProperty("msgid", out var mid) ? mid.GetString() : null;
            if (!string.IsNullOrEmpty(msgId) && !TryMarkMsgSeen(msgId))
                return;

            var questionText = ExtractUserQuestionText(body);
            var fromUser = body.TryGetProperty("from", out var frm) && frm.TryGetProperty("name", out var nm)
                ? nm.GetString() ?? "同事"
                : "同事";

            _lastMessageAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            Interlocked.Increment(ref _handledCount);
            logger.LogInformation("收到企微智能机器人提问 [{From}]: {Question}", fromUser, questionText);

            if (string.IsNullOrWhiteSpace(questionText))
            {
                await SendStreamFrameAsync(ws, reqId, $"stream_{Guid.NewGuid():N}",
                    "请发送文字描述您遇到的系统问题或报错信息，我来帮您检索运维知识库并解答。",
                    finish: true, ct);
                return;
            }

            await ReplyQuestionWithStreamAsync(ws, reqId, questionText, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "处理企业微信智能机器人消息帧异常");
        }
    }

    private async Task ReplyQuestionWithStreamAsync(
        ClientWebSocket ws,
        string reqId,
        string question,
        CancellationToken ct)
    {
        var streamId = $"stream_{Guid.NewGuid():N}";

        // 5 秒内必须首帧响应，先推送思考占位符
        await SendStreamFrameAsync(ws, reqId, streamId, "🔍 正在检索运维知识库并为您生成解答...", finish: false, ct);

        using var scope = scopeFactory.CreateScope();
        var settingsRepo = scope.ServiceProvider.GetRequiredService<SettingsRepository>();
        var deepSeekService = scope.ServiceProvider.GetRequiredService<DeepSeekService>();
        var searchService = scope.ServiceProvider.GetRequiredService<KnowledgeSearchService>();
        var knowledgeRepo = scope.ServiceProvider.GetRequiredService<KnowledgeRepository>();

        var dsConfig = await settingsRepo.GetConfigAsync();

        // 若未配置 DeepSeek API Key，直接降级使用本地知识库精确匹配回复
        if (string.IsNullOrWhiteSpace(dsConfig.ApiKey))
        {
            var localHits = await searchService.SearchAsync(question, null, topK: 1);
            if (localHits.Count > 0 && localHits[0].Score >= 10.0)
            {
                var hit = localHits[0].Item;
                await knowledgeRepo.IncrementUseCountAsync(hit.Id);
                var cleanReply = WeComWebhookService.StripInternalOpsSection(hit.StandardReply);
                await SendStreamFrameAsync(ws, reqId, streamId,
                    $"**{hit.Title}**\n\n{cleanReply}", finish: true, ct);
            }
            else
            {
                await SendStreamFrameAsync(ws, reqId, streamId,
                    "暂未在本地知识库中匹配到相关方案（且后台尚未配置 DeepSeek API Key），请联系运维工程师协助处理。",
                    finish: true, ct);
            }
            return;
        }

        var fullRawBuilder = new StringBuilder();
        var lastPushedText = string.Empty;
        var lastPushAt = DateTime.UtcNow;
        var referencedIds = new List<long>();

        try
        {
            await foreach (var chunk in deepSeekService.DraftReplyStreamAsync(question, ct))
            {
                if (chunk.Type == "meta")
                {
                    if (chunk.ReferencedItems is { Count: > 0 })
                    {
                        referencedIds.AddRange(chunk.ReferencedItems.Select(r => r.Id));
                    }
                    continue;
                }

                if (chunk.Type == "delta" && !string.IsNullOrEmpty(chunk.Content))
                {
                    fullRawBuilder.Append(chunk.Content);

                    // 实时剥离【排查/执行 SQL】及以下内部排查内容，绝不推给提问同事
                    var cleanSoFar = WeComWebhookService.StripInternalOpsSection(fullRawBuilder.ToString());

                    // 如果已经出现内部 SQL 标记，提前停止向流里追加正文，等最终收尾
                    if (cleanSoFar.Length < fullRawBuilder.Length &&
                        fullRawBuilder.ToString().Contains("【排查", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(cleanSoFar) &&
                        cleanSoFar != lastPushedText &&
                        (DateTime.UtcNow - lastPushAt).TotalMilliseconds >= 350)
                    {
                        await SendStreamFrameAsync(ws, reqId, streamId, cleanSoFar, finish: false, ct);
                        lastPushedText = cleanSoFar;
                        lastPushAt = DateTime.UtcNow;
                    }
                }
            }

            foreach (var refId in referencedIds.Distinct())
            {
                await knowledgeRepo.IncrementUseCountAsync(refId);
            }

            var finalClean = WeComWebhookService.StripInternalOpsSection(fullRawBuilder.ToString());
            if (string.IsNullOrWhiteSpace(finalClean))
            {
                finalClean = "知识库中暂未收录该问题的处理方案，已记录待运维工程师人工排查。";
            }

            await SendStreamFrameAsync(ws, reqId, streamId, finalClean, finish: true, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "DeepSeek 流式答复失败，尝试降级本地知识库检索");
            var fallbackHits = await searchService.SearchAsync(question, null, topK: 1);
            var fallbackMsg = fallbackHits.Count > 0 && fallbackHits[0].Score >= 10.0
                ? $"**{fallbackHits[0].Item.Title}**\n\n{WeComWebhookService.StripInternalOpsSection(fallbackHits[0].Item.StandardReply)}"
                : $"抱歉，AI 助手暂时开小差了（{ex.Message}），请联系运维工程师协助排查。";

            await SendStreamFrameAsync(ws, reqId, streamId, fallbackMsg, finish: true, ct);
        }
    }

    private async Task SendWelcomeMessageAsync(ClientWebSocket ws, string reqId, CancellationToken ct)
    {
        var payload = new
        {
            cmd = "aibot_respond_welcome_msg",
            headers = new { req_id = reqId },
            body = new
            {
                msgtype = "text",
                text = new
                {
                    content = "你好！我是【运维秒回助手】，你可以直接向我描述遇到的系统问题或报错信息，我会为你检索历史解决方案并实时解答。"
                }
            }
        };
        await SendJsonAsync(ws, payload, ct);
    }

    private async Task SendStreamFrameAsync(
        ClientWebSocket ws,
        string reqId,
        string streamId,
        string content,
        bool finish,
        CancellationToken ct)
    {
        var payload = new
        {
            cmd = "aibot_respond_msg",
            headers = new { req_id = reqId },
            body = new
            {
                msgtype = "stream",
                stream = new
                {
                    id = streamId,
                    content,
                    finish
                }
            }
        };
        await SendJsonAsync(ws, payload, ct);
    }

    private async Task SendJsonAsync(ClientWebSocket ws, object payload, CancellationToken ct)
    {
        if (ws.State != WebSocketState.Open) return;
        var json = JsonSerializer.Serialize(payload);
        var bytes = Encoding.UTF8.GetBytes(json);

        await _sendLock.WaitAsync(ct);
        try
        {
            if (ws.State == WebSocketState.Open)
            {
                await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static async Task<string?> ReceiveSingleMessageAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();

        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
                break;
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string ExtractUserQuestionText(JsonElement body)
    {
        var msgType = body.TryGetProperty("msgtype", out var mt) ? mt.GetString() : null;
        var raw = string.Empty;

        if (msgType == "text" &&
            body.TryGetProperty("text", out var txtObj) &&
            txtObj.TryGetProperty("content", out var contentProp))
        {
            raw = contentProp.GetString() ?? string.Empty;
        }
        else if (msgType == "mixed" &&
                 body.TryGetProperty("mixed", out var mixedObj) &&
                 mixedObj.TryGetProperty("msg_item", out var itemsProp) &&
                 itemsProp.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var item in itemsProp.EnumerateArray())
            {
                if (item.TryGetProperty("msgtype", out var imt) && imt.GetString() == "text" &&
                    item.TryGetProperty("text", out var itxt) && itxt.TryGetProperty("content", out var ic))
                {
                    sb.AppendLine(ic.GetString());
                }
            }
            raw = sb.ToString();
        }

        // 剥离群聊中开头 @机器人名称 的前缀（如 "@运维助手 怎么导出报表" -> "怎么导出报表"）
        return LeadingMentionRegex().Replace(raw.Trim(), "").Trim();
    }

    private bool TryMarkMsgSeen(string msgId)
    {
        if (!_seenMsgIds.TryAdd(msgId, 0))
            return false;

        _recentMsgIds.Enqueue(msgId);
        while (_recentMsgIds.Count > 200 && _recentMsgIds.TryDequeue(out var oldest))
        {
            _seenMsgIds.TryRemove(oldest, out _);
        }
        return true;
    }

    [GeneratedRegex(@"^@\S+\s*")]
    private static partial Regex LeadingMentionRegex();
}
