using Dapper;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Data;

public class SettingsRepository(SqliteConnectionFactory connectionFactory)
{
    private const string KeyApiKey = "DeepSeek:ApiKey";
    private const string KeyBaseUrl = "DeepSeek:BaseUrl";
    private const string KeyModelName = "DeepSeek:ModelName";
    private const string KeyReplyTone = "DeepSeek:ReplyTone";
    private const string KeyAiBotEnabled = "AiBot:Enabled";
    private const string KeyAiBotId = "AiBot:BotId";
    private const string KeyAiBotSecret = "AiBot:Secret";

    public async Task<AppSettingsConfig> GetConfigAsync()
    {
        using var conn = connectionFactory.CreateConnection();
        var rows = await conn.QueryAsync<(string Key, string Value)>(
            "SELECT setting_key AS Key, setting_value AS Value FROM app_settings;");

        var dict = rows.ToDictionary(r => r.Key, r => r.Value, StringComparer.OrdinalIgnoreCase);

        var envKey = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY") ?? string.Empty;
        var apiKey = dict.TryGetValue(KeyApiKey, out var savedKey) && !string.IsNullOrWhiteSpace(savedKey)
            ? savedKey
            : envKey;

        return new AppSettingsConfig
        {
            ApiKey = apiKey.Trim(),
            BaseUrl = dict.TryGetValue(KeyBaseUrl, out var baseUrl) && !string.IsNullOrWhiteSpace(baseUrl)
                ? baseUrl.Trim().TrimEnd('/')
                : "https://api.deepseek.com",
            ModelName = dict.TryGetValue(KeyModelName, out var model) && !string.IsNullOrWhiteSpace(model)
                ? model.Trim()
                : "deepseek-chat",
            ReplyTone = dict.TryGetValue(KeyReplyTone, out var tone) && !string.IsNullOrWhiteSpace(tone)
                ? tone.Trim()
                : "礼貌干练、分步骤说明、方便同事直接照着操作"
        };
    }

    public async Task<AppSettingsViewDto> GetViewDtoAsync()
    {
        var cfg = await GetConfigAsync();
        return new AppSettingsViewDto
        {
            HasApiKey = !string.IsNullOrWhiteSpace(cfg.ApiKey),
            ApiKeyMasked = MaskKey(cfg.ApiKey),
            BaseUrl = cfg.BaseUrl,
            ModelName = cfg.ModelName,
            ReplyTone = cfg.ReplyTone
        };
    }

    public async Task SaveAsync(UpdateSettingsRequest req)
    {
        using var conn = connectionFactory.CreateConnection();
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        async Task Upsert(string key, string value)
        {
            await conn.ExecuteAsync("""
                INSERT INTO app_settings (setting_key, setting_value, updated_at)
                VALUES (@Key, @Value, @Now)
                ON CONFLICT(setting_key) DO UPDATE SET
                    setting_value = excluded.setting_value,
                    updated_at = excluded.updated_at;
                """, new { Key = key, Value = value, Now = now });
        }

        if (req.ApiKey == "__CLEAR__")
        {
            await Upsert(KeyApiKey, string.Empty);
        }
        else if (!string.IsNullOrWhiteSpace(req.ApiKey) && !req.ApiKey.Contains("****"))
        {
            await Upsert(KeyApiKey, req.ApiKey.Trim());
        }

        if (!string.IsNullOrWhiteSpace(req.BaseUrl))
            await Upsert(KeyBaseUrl, req.BaseUrl.Trim().TrimEnd('/'));

        if (!string.IsNullOrWhiteSpace(req.ModelName))
            await Upsert(KeyModelName, req.ModelName.Trim());

        if (!string.IsNullOrWhiteSpace(req.ReplyTone))
            await Upsert(KeyReplyTone, req.ReplyTone.Trim());
    }

    public async Task<AiBotConfig> GetAiBotConfigAsync()
    {
        using var conn = connectionFactory.CreateConnection();
        var rows = await conn.QueryAsync<(string Key, string Value)>(
            "SELECT setting_key AS Key, setting_value AS Value FROM app_settings WHERE setting_key LIKE 'AiBot:%';");
        var dict = rows.ToDictionary(r => r.Key, r => r.Value, StringComparer.OrdinalIgnoreCase);

        var enabled = dict.TryGetValue(KeyAiBotEnabled, out var en) && en == "1";
        var botId = dict.TryGetValue(KeyAiBotId, out var id) ? id.Trim() : string.Empty;
        var secret = dict.TryGetValue(KeyAiBotSecret, out var sec) ? sec.Trim() : string.Empty;

        return new AiBotConfig
        {
            Enabled = enabled,
            BotId = botId,
            Secret = secret
        };
    }

    public async Task<AiBotConfigViewDto> GetAiBotViewDtoAsync()
    {
        var cfg = await GetAiBotConfigAsync();
        return new AiBotConfigViewDto
        {
            Enabled = cfg.Enabled,
            BotId = cfg.BotId,
            HasSecret = !string.IsNullOrWhiteSpace(cfg.Secret),
            SecretMasked = MaskKey(cfg.Secret)
        };
    }

    public async Task SaveAiBotConfigAsync(UpdateAiBotConfigRequest req)
    {
        using var conn = connectionFactory.CreateConnection();
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        async Task Upsert(string key, string value)
        {
            await conn.ExecuteAsync("""
                INSERT INTO app_settings (setting_key, setting_value, updated_at)
                VALUES (@Key, @Value, @Now)
                ON CONFLICT(setting_key) DO UPDATE SET
                    setting_value = excluded.setting_value,
                    updated_at = excluded.updated_at;
                """, new { Key = key, Value = value, Now = now });
        }

        await Upsert(KeyAiBotEnabled, req.Enabled ? "1" : "0");
        await Upsert(KeyAiBotId, (req.BotId ?? string.Empty).Trim());
        if (!string.IsNullOrWhiteSpace(req.Secret) && !req.Secret.Contains("****"))
        {
            await Upsert(KeyAiBotSecret, req.Secret.Trim());
        }
    }

    public async Task ClearAiBotConfigAsync()
    {
        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync(
            "DELETE FROM app_settings WHERE setting_key IN (@K1, @K2, @K3);",
            new { K1 = KeyAiBotEnabled, K2 = KeyAiBotId, K3 = KeyAiBotSecret });
    }

    private static string MaskKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        if (key.Length <= 8) return "sk-****";
        return $"{key[..4]}****{key[^4..]}";
    }
}
