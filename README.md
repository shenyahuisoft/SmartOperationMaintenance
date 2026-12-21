# 运维秒回助手 · OpsCopilot

基于 **C# / ASP.NET Core (.NET 10 LTS) + Dapper + SQLite + DeepSeek API** 开发的日常运维经验沉淀、离线截图 OCR 与企业微信智能秒回工作台。

## 一、 本地快速启动

1. 项目支持**公司版**与**个人版**双模式数据隔离，直接双击根目录启动脚本即可在本地运行并自动直连企业微信：
   - **公司智能运维客服（公司版）**：双击 **`start-company.bat`**（监听 `http://localhost:5191`，数据存于 `App_Data/ops_kb.db` 与 `App_Data/card_images`）
   - **个人经验外脑（个人版）**：双击 **`start-personal.bat`**（监听 `http://localhost:5190`，数据存于 `App_Data/ops_personal.db` 与 `App_Data/card_images_personal`）
   - 或在终端执行：
     ```powershell
     dotnet run --project src/OpsCopilot.Web/OpsCopilot.Web.csproj -- --urls "http://localhost:5191" --AppMode=Company
     ```
2. 首次打开网页后：
   - 点击右上角 **「DeepSeek 设置」**，填入 **DeepSeek API Key**（可点「测试连通性」验证）；
   - 如需接入企业微信自动答疑，点击顶部 **「企微机器人」** 填入智能机器人的 `Bot ID` 与 `Secret`，开启长连接自动答疑即可。

## 二、 日常使用三步曲

1. **有人在企微问问题（`Alt + 1` 秒搜 & 拟答）**
   - 复制同事发来的消息或直接 `Ctrl + V` 粘贴报错截图（调用 Windows 本地离线 OCR 提字），毫秒级即时列出匹配卡片，点 **「一键复制标准回复」** 或直接一键推送到企微群（自动将该问题被问频次 `+1`）。
   - 如果同事问得比较绕或需结合多条经验，按 `Ctrl + Enter`（或点 **「AI 智能语义拟答」**），DeepSeek 会严格基于本地知识库流式拟定得体回复（自动剥离内部排查 SQL，绝不外泄给提问同事）。
2. **刚帮同事解决完新问题（`Alt + 2` 随手收录）**
   - 直接把企微里的多轮聊天记录整段复制粘贴进来，点 **「AI 自动提炼成知识卡」**（自动脱敏人名、扩展口语关键词、拆分内部根因备忘与对外回复话术，支持粘贴操作指引配图）。
   - 若检测到库里已有相似旧问题，会自动弹出提示，支持一键 **「AI 融合到该旧卡」**，防止知识库重复杂乱。
3. **周末/月底汇总减负（`Alt + 3` 知识库 & 汇总）**
   - 按被问频次从高到低查看哪些系统坑最耗时间；
   - 点击 **「AI 一键汇总报告」**，可直接生成发到企微大群的《常见系统问题自助排查 FAQ》或《运维高频答疑复盘周报》。

## 三、 数据存储与备份

- **本地数据文件**：所有知识卡片、配图与配置均保存在 `src/OpsCopilot.Web/App_Data/` 目录下，也可在网页界面「知识库 & 汇总」内随时一键导出/导入 `JSON` 或导出 `Markdown`。
- **Git 隐私保护**：`.gitignore` 已默认排除 `**/App_Data/`、`*.db*` 及 `deploy/package/`，防止 API Key、企微 Secret 与业务数据库进入代码仓库。

---

## 四、 服务器部署指南与部署日志（Windows Server 2016 + IIS 子站）

### 4.1 架构选型说明
针对已有 IIS 业务在运行、复用客户已分配域名与端口（不再额外申请新端口），同时需保持**企业微信智能机器人 WebSocket 长连接（`wss://openws.work.weixin.qq.com`）7×24 小时在线**的生产环境，采用 **「后台独立 Windows 常驻服务 + 现有 IIS 站点挂载子站反向代理」** 架构：
- **零侵入现有 IIS**：采用 `win-x64` 自包含发布（Self-Contained），服务器无需安装 `.NET 10 Hosting Bundle`，无需重启现有 IIS，不与存量站点共用程序池。
- **企微长连接永不掉线**：由独立 Windows 服务常驻维持 25 秒周期心跳与断线指数退避重连，彻底规避 IIS 默认 20 分钟闲置超时回收与 29 小时定期回收导致机器人断线的问题。
- **复用客户域名与端口**：后台服务仅绑定本机回环 `http://127.0.0.1:5191`，通过客户现有 IIS 站点下的子目录（如 `/opscopilot/`）反向代理对外提供 Web 工作台访问。

### 4.2 部署操作步骤

#### 第 1 步：在本地电脑一键生成部署包
在项目根目录打开 PowerShell 执行：
```powershell
# 仅打包程序（上线后通过网页导入 JSON 备份并配置机器人）
powershell -ExecutionPolicy Bypass -File .\deploy\build-server-package.ps1

# 或：连同本地现有公司版知识库与配图一起打包（执行前请先关闭本地运行窗口，确保 wal 缓存落盘）
powershell -ExecutionPolicy Bypass -File .\deploy\build-server-package.ps1 -IncludeAppData
```
打包完成后输出至 `deploy\package\` 目录（内含后台服务目录 `service\`、IIS 反向代理目录 `iis-subsite\` 及一键安装/卸载脚本）。

#### 第 2 步：在服务器上注册并启动 Windows 常驻服务
1. 将本地 `deploy\package` 整个目录拷贝至服务器（例如 `D:\Services\OpsCopilot`）。
2. 在服务器上以**管理员身份**打开 PowerShell 执行：
   ```powershell
   cd D:\Services\OpsCopilot
   powershell -ExecutionPolicy Bypass -File .\install-win-service.ps1
   ```
   - 脚本会自动注册开机自启服务 `OpsCopilot`（监听 `http://127.0.0.1:5191`），配置异常退出 5 秒自动重启保活，并自动调用本机健康检查接口打印企微长连接状态。
   - 如需卸载服务（保留 `App_Data` 数据），执行 `.\uninstall-win-service.ps1`。

#### 第 3 步：开启 IIS 反向代理并挂载子站
1. **检查 IIS 代理组件（首次部署执行一次）**：
   - 确认服务器已安装 IIS 官方扩展 **URL Rewrite 2.1** 与 **Application Request Routing (ARR) 3.0**；
   - 打开 **IIS 管理器** → 点击左侧顶层**服务器节点** → 双击 **`Application Request Routing Cache`** → 右侧点击 **`Server Proxy Settings...`**：
     - 勾选 **`Enable proxy`**；
     - 将 **`Response buffer threshold (KB)` 设为 `0`**（关闭 ARR 响应缓冲，确保网页端 AI 流式拟答逐字实时输出）；
     - 点击「应用」。
2. **在客户现有站点下添加子站**：
   - 在 IIS 管理器右键客户正在运行的站点 → **「添加虚拟目录...」**（或「添加应用程序...」）；
   - **别名**：填写子路径名称（如 `opscopilot`）；
   - **物理路径**：指向 **`D:\Services\OpsCopilot\iis-subsite`**（**切勿指向 `service` 目录**，以免 IIS 锁定后端文件）；
   - 确定后即可通过 `http(s)://客户域名:客户端口/opscopilot/` 访问系统。
3. **（可选）公网访问安全加固**：
   - 若客户域名暴露在公网，可在 IIS 管理器中选中 `opscopilot` 子节点 → 双击「身份验证」→ 关闭「匿名身份验证」并开启「基本身份验证」或「Windows 身份验证」，为工作台增加登录认证，同时不影响后台 Windows 服务直连企微网关。

### 4.3 运行状态排查、日志查看与平滑升级

- **查看 Windows 服务状态与启停**：
  ```powershell
  Get-Service OpsCopilot
  Restart-Service OpsCopilot
  ```
- **查看服务端与企微长连接运行日志**（`UseWindowsService` 会自动将重要连接与异常日志写入 Windows 事件日志）：
  ```powershell
  # 查看最近 30 条 OpsCopilot 运行与企微长连接日志
  Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'OpsCopilot.Web' } -MaxEvents 30 |
      Format-Table TimeCreated, LevelDisplayName, Message -Wrap
  ```
  *(也可打开服务器「事件查看器 → Windows 日志 → 应用程序」按来源 `OpsCopilot.Web` 筛选查看)*
- **出站网络检查**：确保服务器安全组/防火墙放行出站访问 `openws.work.weixin.qq.com:443`（企微长连接网关）、`qyapi.weixin.qq.com:443`（群 Webhook）及 `api.deepseek.com:443`（DeepSeek API）。
- **单实例防互踢注意**：同一个企业微信智能机器人 `Bot ID` 同一时刻只能由一个实例保持长连接；服务器正式启用该 `Bot ID` 后，本地电脑若同时启动请关闭该 `Bot ID` 的长连接开关（或本地使用测试机器人 `Bot ID`）。
- **后续版本平滑升级**：
  1. 本地运行 `.\deploy\build-server-package.ps1` 生成新包；
  2. 在服务器上先执行 `Stop-Service OpsCopilot`；
  3. 用新包中的 `service\` 文件覆盖服务器 `D:\Services\OpsCopilot\service\`（**注意保留服务器原有的 `service\App_Data` 目录不要覆盖**）；
  4. 执行 `.\install-win-service.ps1`（或 `Start-Service OpsCopilot`）即可完成升级。

### 4.4 部署改造日志（Changelog）

- **`2026-12-21` · 服务器部署与 IIS 子站长连接适配**
  - **宿主常驻支持**：新增 `Microsoft.Extensions.Hosting.WindowsServices`（`UseWindowsService`）与 `ForwardedHeaders` 支持，兼容 Windows Server 2016 原生系统服务常驻运行，同时 100% 保持本地双击 `start-company.bat` / `start-personal.bat` 原样运行直连企微。
  - **IIS 子路径自适应**：将前端 `index.html`、`app.js` 及后端配图返回 URL 统一改造为相对路径解析，并增加子站末尾斜杠自动补齐，兼容根路径 `/` 与任意 IIS 子目录 `/xxx/` 部署。
  - **反向代理流式优化**：后端 SSE 接口禁用响应缓冲（`DisableBuffering` + `no-transform`），并在 IIS 子站 `web.config` 关闭动态压缩缓冲，保障反向代理下 DeepSeek 流式输出实时刷新。
  - **自动化脚本与版本管理**：新增 `deploy/` 一键打包、服务注册/卸载脚本、IIS 反向代理 `web.config` 及部署手册，初始化本地 Git 仓库并配置敏感数据忽略规则。
