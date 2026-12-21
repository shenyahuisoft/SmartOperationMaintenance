using Microsoft.AspNetCore.HttpOverrides;
using OpsCopilot.Web.Data;
using OpsCopilot.Web.Services;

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
builder.Services.AddScoped<KnowledgeRepository>();
builder.Services.AddScoped<SettingsRepository>();
builder.Services.AddScoped<WeComBotRepository>();
builder.Services.AddScoped<KnowledgeSearchService>();
builder.Services.AddScoped<DeepSeekService>();
builder.Services.AddScoped<WeComWebhookService>();
builder.Services.AddSingleton<WeComAiBotBackgroundService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WeComAiBotBackgroundService>());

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
