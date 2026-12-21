# 运维秒回助手 · OpsCopilot（个人版）

基于 **C# / ASP.NET Core (.NET 10 LTS) + Dapper + SQLite + DeepSeek API** 开发的个人日常运维经验沉淀与企微秒回工作台。

## 一、 快速启动

1. 直接双击根目录下的 **`start.bat`**（会自动启动本地服务并在浏览器打开 `http://localhost:5191`）；
   或者在终端执行：
   ```powershell
   dotnet run --project src/OpsCopilot.Web/OpsCopilot.Web.csproj
   ```
2. 首次打开网页后，点击右上角 **「配置 API Key」**，填入你的 **DeepSeek API Key**（可点「测试连通性」验证），保存即可。

## 二、 日常使用三步曲

1. **有人在企微问问题（`Alt + 1` 秒搜 & 拟答）**
   - 复制同事发来的消息粘贴到搜索框，本地毫秒级即时列出匹配卡片，点 **「一键复制标准回复」** 即可切回企微粘贴发送（自动将该问题被问频次 `+1`）。
   - 如果同事问得比较绕或需结合多条经验，按 `Ctrl + Enter`（或点 **「AI 智能语义拟答」**），DeepSeek 会严格基于你的本地知识库流式拟定得体回复。
2. **刚帮同事解决完新问题（`Alt + 2` 随手收录）**
   - 直接把企微里的多轮聊天记录整段复制粘贴进来，点 **「AI 自动提炼成知识卡」**（自动脱敏人名、扩展口语关键词、拆分内部根因备忘与对外回复话术）。
   - 若检测到库里已有相似旧问题，会自动弹出提示，支持一键 **「AI 融合到该旧卡」**，防止知识库重复杂乱。
3. **周末/月底汇总减负（`Alt + 3` 知识库 & 汇总）**
   - 按被问频次从高到低查看哪些系统坑最耗你时间；
   - 点击 **「AI 一键汇总报告」**，可直接生成发到企微大群的《常见系统问题自助排查 FAQ》或《运维高频答疑复盘周报》。

## 三、 数据备份与发布

- **本地数据文件**：所有知识卡片与设置均保存在单文件 SQLite 数据库 `src/OpsCopilot.Web/App_Data/ops_kb.db` 中，也可在界面内随时一键导出 `JSON` / `Markdown`。
- **独立发布 `.exe`**：
  ```powershell
  dotnet publish src/OpsCopilot.Web/OpsCopilot.Web.csproj -c Release -r win-x64 --self-contained false -o ./publish
  ```
