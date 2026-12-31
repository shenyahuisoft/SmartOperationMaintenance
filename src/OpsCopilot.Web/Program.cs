using Microsoft.AspNetCore.HttpOverrides;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Services;
using OpsCopilot.Web.Services.Agent;
using OpsCopilot.Web.Services.Sql;

var builder = WebApplication.CreateBuilder(args);

// 支持作为 Windows 系统服务常驻运行；本地控制台或双击 .bat 启动时自动保持原有行为
builder.Host.UseWindowsService();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddControllers();
builder.Services.AddHttpClient("DeepSeek", client =>
{
    client.Timeout = TimeSpan.FromSeconds(120);
});
builder.Services.AddHttpClient("WeCom", client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});

builder.Services.AddSingleton<AppProfileService>();
builder.Services.AddSingleton<SqliteConnectionFactory>();
builder.Services.AddSingleton<DbInitializer>();
builder.Services.AddSingleton<LocalOcrService>();
builder.Services.AddSingleton<WinRtOcrService>();
builder.Services.AddSingleton<PaddleOcrService>();
builder.Services.AddSingleton<IOcrService>(sp =>
{
    var mode = builder.Configuration["OcrMode"]?.Trim().ToLowerInvariant();
    return mode switch
    {
        "powershell" or "ps" => sp.GetRequiredService<LocalOcrService>(),
        "winrt" => sp.GetRequiredService<WinRtOcrService>(),
        _ => sp.GetRequiredService<PaddleOcrService>()
    };
});
builder.Services.AddScoped<KnowledgeRepository>();
builder.Services.AddScoped<SettingsRepository>();
builder.Services.AddScoped<WeComBotRepository>();
builder.Services.AddScoped<AgentDataSourceRepository>();
builder.Services.AddScoped<AgentRunRepository>();
builder.Services.AddScoped<AgentPlaybookRepository>();
builder.Services.AddScoped<KnowledgeSearchService>();
builder.Services.AddScoped<DeepSeekService>();
builder.Services.AddScoped<WeComWebhookService>();
builder.Services.AddSingleton<WeComAiBotBackgroundService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WeComAiBotBackgroundService>());

// 智能排查 Agent 相关服务与工具
builder.Services.AddSingleton<AgentConfirmationHub>();
builder.Services.AddSingleton<AgentFollowUpHub>();
builder.Services.AddScoped<SqlServerQueryService>();
builder.Services.AddScoped<IAgentTool, SearchPlaybooksTool>();
builder.Services.AddScoped<IAgentTool, SearchKnowledgeTool>();
builder.Services.AddScoped<IAgentTool, ListDbObjectsTool>();
builder.Services.AddScoped<IAgentTool, GetTableSchemaTool>();
builder.Services.AddScoped<IAgentTool, GetObjectDefinitionTool>();
builder.Services.AddScoped<IAgentTool, ExecuteSqlTool>();
builder.Services.AddScoped<AgentService>();

var app = builder.Build();

app.UseForwardedHeaders();

var pathBase = app.Configuration["PathBase"];
if (!string.IsNullOrWhiteSpace(pathBase))
{
    app.UsePathBase(pathBase.StartsWith('/') ? pathBase : "/" + pathBase);
}

// 启动时自动初始化本地 SQLite 数据库表与索引
using (var scope = app.Services.CreateScope())
{
    var dbInit = scope.ServiceProvider.GetRequiredService<DbInitializer>();
    await dbInit.InitializeAsync();
}

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        ctx.Context.Response.Headers.Pragma = "no-cache";
        ctx.Context.Response.Headers.Expires = "0";
    }
});

app.MapControllers();

app.Run();
