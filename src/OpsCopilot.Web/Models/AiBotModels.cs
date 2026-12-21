using Dapper;
using OpsCopilot.Web.Data;

namespace OpsCopilot.Web.Models;

public class AiBotConfig
{
    public bool Enabled { get; set; }
    public string BotId { get; set; } = string.Empty;
    public string Secret { get; set; } = string.Empty;
}

public class AiBotConfigViewDto
{
    public bool Enabled { get; set; }
    public string BotId { get; set; } = string.Empty;
    public bool HasSecret { get; set; }
    public string SecretMasked { get; set; } = string.Empty;
}

public class AiBotStatusDto
{
    public bool Enabled { get; set; }
    public bool IsConnected { get; set; }
    public string StateText { get; set; } = "未连接";
    public string BotId { get; set; } = string.Empty;
    public string? LastConnectedAt { get; set; }
    public string? LastMessageAt { get; set; }
    public string? LastError { get; set; }
    public int HandledCount { get; set; }
}

public class UpdateAiBotConfigRequest
{
    public bool Enabled { get; set; }
    public string BotId { get; set; } = string.Empty;
    public string? Secret { get; set; }
}
