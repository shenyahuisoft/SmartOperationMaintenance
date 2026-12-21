namespace OpsCopilot.Web.Services;

/// <summary>
/// 运行模式隔离配置：同一套代码通过 --AppMode=Company|Personal 隔离数据库、配图目录与界面标识
/// </summary>
public class AppProfileService
{
    public bool IsPersonal { get; }
    public string ModeName { get; }
    public string BrandTitle { get; }
    public string BrandTag { get; }
    public string DatabaseFileName { get; }
    public string CardImagesDir { get; }

    public AppProfileService(IConfiguration config, IWebHostEnvironment env)
    {
        var rawMode = config["AppMode"] ?? "Company";
        IsPersonal = rawMode.Equals("Personal", StringComparison.OrdinalIgnoreCase);

        ModeName = IsPersonal ? "Personal" : "Company";
        BrandTitle = IsPersonal ? "个人经验外脑" : "公司智能运维客服";
        BrandTag = IsPersonal ? "个人版" : "公司版";
        DatabaseFileName = IsPersonal ? "ops_personal.db" : (config["DatabaseFileName"] ?? "ops_kb.db");

        var imgFolderName = IsPersonal ? "card_images_personal" : "card_images";
        CardImagesDir = Path.Combine(env.ContentRootPath, "App_Data", imgFolderName);
        Directory.CreateDirectory(CardImagesDir);
    }
}
