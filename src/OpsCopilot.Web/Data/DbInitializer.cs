using Dapper;
using OpsCopilot.Web.Services;

namespace OpsCopilot.Web.Data;

public class DbInitializer(
    SqliteConnectionFactory connectionFactory,
    AppProfileService profile,
    ILogger<DbInitializer> logger)
{
    public async Task InitializeAsync()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;

        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync("PRAGMA journal_mode = WAL;");

        const string createTablesSql = """
            CREATE TABLE IF NOT EXISTS knowledge_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                title TEXT NOT NULL,
                category TEXT NOT NULL DEFAULT '通用问题',
                keywords TEXT NOT NULL DEFAULT '',
                root_cause_notes TEXT NOT NULL DEFAULT '',
                standard_reply TEXT NOT NULL DEFAULT '',
                source_raw_text TEXT NOT NULL DEFAULT '',
                use_count INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                last_used_at TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_knowledge_category ON knowledge_items(category);
            CREATE INDEX IF NOT EXISTS idx_knowledge_use_count ON knowledge_items(use_count DESC);

            CREATE TABLE IF NOT EXISTS app_settings (
                setting_key TEXT PRIMARY KEY,
                setting_value TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS wecom_bots (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                webhook_url TEXT NOT NULL,
                is_default INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS knowledge_images (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                knowledge_id INTEGER NOT NULL,
                file_name TEXT NOT NULL,
                caption TEXT NOT NULL DEFAULT '',
                sort_order INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_knowledge_images_kid ON knowledge_images(knowledge_id);

            CREATE TABLE IF NOT EXISTS agent_datasources (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                environment TEXT NOT NULL DEFAULT '生产',
                conn_encrypted TEXT NOT NULL,
                description TEXT NOT NULL DEFAULT '',
                is_default INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS agent_runs (
                id TEXT PRIMARY KEY,
                question TEXT NOT NULL,
                datasource_id INTEGER NULL,
                status TEXT NOT NULL,
                final_answer TEXT NOT NULL DEFAULT '',
                created_at TEXT NOT NULL,
                finished_at TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS agent_steps (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                tool_name TEXT NOT NULL,
                arguments TEXT NOT NULL DEFAULT '',
                ok INTEGER NOT NULL DEFAULT 1,
                summary TEXT NOT NULL DEFAULT '',
                sql_text TEXT NULL,
                row_count INTEGER NULL,
                elapsed_ms INTEGER NULL,
                created_at TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_agent_steps_run ON agent_steps(run_id);

            CREATE TABLE IF NOT EXISTS agent_playbooks (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                title TEXT NOT NULL,
                keywords TEXT NOT NULL DEFAULT '',
                description TEXT NOT NULL DEFAULT '',
                steps_json TEXT NOT NULL DEFAULT '[]',
                is_enabled INTEGER NOT NULL DEFAULT 1,
                use_count INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            """;

        await conn.ExecuteAsync(createTablesSql);

        // 兼容旧库：为 agent_datasources 补充 allowed_linked_servers 字段
        var dsCols = (await conn.QueryAsync<string>("SELECT name FROM pragma_table_info('agent_datasources');")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!dsCols.Contains("allowed_linked_servers"))
        {
            await conn.ExecuteAsync("ALTER TABLE agent_datasources ADD COLUMN allowed_linked_servers TEXT NOT NULL DEFAULT '';");
        }

        await SeedDefaultAiBotAsync(conn, profile.IsPersonal);

        var count = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM knowledge_items;");
        var seededFlag = await conn.ExecuteScalarAsync<string?>(
            "SELECT setting_value FROM app_settings WHERE setting_key = 'SampleSeeded';");

        if (count == 0 && string.IsNullOrEmpty(seededFlag))
        {
            await SeedSampleDataAsync(conn);
            var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            await conn.ExecuteAsync(
                "INSERT INTO app_settings (setting_key, setting_value, updated_at) VALUES ('SampleSeeded', '1', @Now);",
                new { Now = now });
            logger.LogInformation("已初始化示例知识卡片，数据库位置：{DbPath}", connectionFactory.DatabasePath);
        }
    }

    private static async Task SeedSampleDataAsync(System.Data.IDbConnection conn)
    {
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        const string insertSql = """
            INSERT INTO knowledge_items
                (title, category, keywords, root_cause_notes, standard_reply, source_raw_text, use_count, created_at, updated_at)
            VALUES
                (@Title, @Category, @Keywords, @RootCauseNotes, @StandardReply, @SourceRawText, @UseCount, @Now, @Now);
            """;

        var samples = new[]
        {
            new
            {
                Title = "【示例】审批单提交后一直卡在“同步中”未进入下一节点",
                Category = "OA审批",
                Keywords = "审批卡住, 同步中, 流程推不动, 提交没反应, OA单据未同步, 部门主管没收到审批",
                RootCauseNotes = "常见原因：申请人所在部门近期调整过组织架构，但旧草稿缓存了旧部门负责人ID。后台排查表：wf_instance_log 查看 sync_status 字段。",
                StandardReply = "你好，单据卡在“同步中”通常是因为使用了组织架构调整前保存的旧草稿。\n请按以下步骤处理：\n1. 在“我的申请”中点击该单据右上角的【撤回】；\n2. 不要直接基于原草稿重提，点击【新建申请】重新填写提交（可复制原内容）；\n3. 重新提交后一般 1 分钟内即可正常流转。如仍卡住请把单号发我帮你在后台重推。",
                SourceRawText = "示例数据（熟悉后可在知识库管理中随时删除）",
                UseCount = 5,
                Now = now
            },
            new
            {
                Title = "【示例】登录业务系统提示“账号已被锁定”或密码错误次数超限",
                Category = "账号权限",
                Keywords = "账号锁定, 登不上去, 密码输错5次, Account Locked, 解锁账号, 重置密码",
                RootCauseNotes = "连续输错 5 次密码触发安全锁定（默认锁定 30 分钟自动解开）。紧急解锁路径：管理后台 -> 系统管理 -> 用户列表 -> 搜索工号点“解除锁定”。",
                StandardReply = "你好，系统连续输错 5 次密码会自动触发 30 分钟安全保护锁定。\n- 如果不着急：等待 30 分钟后会自动解锁；\n- 如果需要立即使用：请把你的【工号】发我，我帮你在后台手动解除锁定。若忘记密码，解锁后请点击登录页右下角“企微扫码找回密码”重置即可。",
                SourceRawText = "示例数据（熟悉后可在知识库管理中随时删除）",
                UseCount = 3,
                Now = now
            },
            new
            {
                Title = "【示例】导出 Excel 报表时提示 504 超时或页面一直转圈",
                Category = "报表导出",
                Keywords = "导出失败, 504 Gateway Time-out, 报表导不出来, 下载一直转圈, 导出超时",
                RootCauseNotes = "前端网关超时阈值为 60 秒，跨季度不加筛选条件全量导出超过 10 万行会触发 Nginx 504。大数据量应走“异步导出中心”。",
                StandardReply = "你好，这是因为当前筛选的数据量过大导致实时导出超时（超过 60 秒）。\n建议按以下任一方式操作：\n1. 将查询时间范围缩短（建议单次不超过 1 个月）再点【导出】；\n2. 若确实需要导出跨月全量数据，请点击导出按钮旁边的【异步生成报表】，约 2~3 分钟后在右上角【下载中心】即可直接下载完整文件。",
                SourceRawText = "示例数据（熟悉后可在知识库管理中随时删除）",
                UseCount = 4,
                Now = now
            }
        };

        foreach (var item in samples)
        {
            await conn.ExecuteAsync(insertSql, item);
        }
    }

    private static async Task SeedDefaultAiBotAsync(System.Data.IDbConnection conn, bool isPersonal)
    {
        var seededFlag = await conn.ExecuteScalarAsync<string?>(
            "SELECT setting_value FROM app_settings WHERE setting_key = 'AiBotSeeded';");

        if (!string.IsNullOrEmpty(seededFlag))
            return;

        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        const string upsertSql = """
            INSERT INTO app_settings (setting_key, setting_value, updated_at)
            VALUES (@Key, @Value, @Now)
            ON CONFLICT(setting_key) DO NOTHING;
            """;

        if (isPersonal)
        {
            await conn.ExecuteAsync(upsertSql, new { Key = "AiBot:BotId", Value = "", Now = now });
            await conn.ExecuteAsync(upsertSql, new { Key = "AiBot:Secret", Value = "", Now = now });
            await conn.ExecuteAsync(upsertSql, new { Key = "AiBot:Enabled", Value = "0", Now = now });
        }
        else
        {
            await conn.ExecuteAsync(upsertSql, new { Key = "AiBot:BotId", Value = "aibNfDuJsrzoX2YbD8P7iHTAX2m88pN8tUR", Now = now });
            await conn.ExecuteAsync(upsertSql, new { Key = "AiBot:Secret", Value = "iZWqoSX1O96YqSyLgmvjJWo2lUgO0SGW2TSOjMQ2mf5", Now = now });
            await conn.ExecuteAsync(upsertSql, new { Key = "AiBot:Enabled", Value = "1", Now = now });
        }

        await conn.ExecuteAsync(upsertSql, new { Key = "AiBotSeeded", Value = "1", Now = now });
    }
}
