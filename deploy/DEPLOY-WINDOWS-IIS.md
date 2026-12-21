# Windows Server 2016 部署手册（Windows 常驻服务 + IIS 子站反向代理）

本方案无需向客户申请新端口、无需在服务器安装 `.NET 10` 运行时、不干扰客户现有 IIS 业务，且能确保**企业微信智能机器人 WebSocket 长连接 7×24 小时在线**。

---

## 一、 在本地电脑一键打包

在项目根目录以 PowerShell 执行：

```powershell
# 仅打包程序（上线后在网页导入 JSON 备份并单独配置企微机器人）
powershell -ExecutionPolicy Bypass -File .\deploy\build-server-package.ps1

# 或：连同本地现有知识库与配图一起打包（执行前请先关闭本地运行窗口）
powershell -ExecutionPolicy Bypass -File .\deploy\build-server-package.ps1 -IncludeAppData
```

执行完成后会生成 `deploy\package` 目录，包含：
- `service\`：后台常驻 Windows 服务程序
- `iis-subsite\`：供 IIS 子站挂载的反向代理配置（仅含 `web.config`）
- `install-win-service.ps1` / `uninstall-win-service.ps1`：一键注册/更新与卸载服务脚本

> **本地与服务器共存提醒**：本地开发双击 `start-company.bat` 仍保持原有逻辑直接连接企业微信；但**同一个企微机器人 `Bot ID` 同一时刻只能由一端保持长连接**。服务器正式启用该 `Bot ID` 后，建议在本地将该 `Bot ID` 关闭（或本地使用另一个测试机器人 `Bot ID`），避免两端互踢重连。

---

## 二、 在 Windows Server 2016 上安装

### 第 1 步：拷贝文件并一键启动后台 Windows 服务

1. 将本地生成的 `deploy\package` 整个文件夹拷贝到服务器，例如放至 `D:\Services\OpsCopilot`。
2. 在服务器上以 **管理员身份** 打开 PowerShell，进入该目录并执行：
   ```powershell
   cd D:\Services\OpsCopilot
   powershell -ExecutionPolicy Bypass -File .\install-win-service.ps1
   ```
   - 该脚本会将程序注册为开机自启 Windows 服务 `OpsCopilot`（仅监听本机 `http://127.0.0.1:5191`，不占用外部端口），并配置崩溃 5 秒自动重启保活。
   - 后续更新代码时，注意**不要覆盖服务器上的 `service\App_Data` 目录**，替换 `service\` 下其他文件后再次运行 `install-win-service.ps1` 即可平滑重启生效。

### 第 2 步：检查 IIS 反向代理开关（仅首次部署做一次）

1. 确认服务器 IIS 已安装微软官方扩展 **URL Rewrite 2.1** 与 **Application Request Routing (ARR) 3.0**（打开 IIS 管理器若能看到 `URL 重写` 和 `Application Request Routing Cache` 图标即表示已安装）。
2. 在 **IIS 管理器** 左侧点击最顶层的**服务器节点** → 双击 **`Application Request Routing Cache`** → 点击右侧 **`Server Proxy Settings...`**：
   - 勾选 **`Enable proxy`**
   - 将 **`Response buffer threshold (KB)` 改为 `0`**（关闭代理缓冲，确保网页端 AI 流式拟答逐字实时输出）
   - 点击右侧 **「应用」**。

### 第 3 步：在客户现有 IIS 站点下挂载子站

1. 在 **IIS 管理器** 左侧展开到客户已分配域名和端口的站点 → 右键该站点 → 选择 **「添加虚拟目录...」**（或「添加应用程序...」）：
   - **别名**：填写你需要的子路径名，例如 `opscopilot`
   - **物理路径**：选择 `D:\Services\OpsCopilot\iis-subsite`（**注意选 `iis-subsite`，不要选 `service`**）
2. 点击确定后无需重启 IIS，直接通过浏览器访问：
   `http(s)://客户域名:客户端口/opscopilot/`
3. 打开页面右上角 **「企微机器人」** 按钮，确认或填入 `Bot ID` 与 `Secret`，状态显示 **「长连接在线」** 即部署完成。

### （可选）第 4 步：为公网 IIS 子站开启访问密码保护

如果客户域名暴露在公网，可在 IIS 管理器中点击刚创建的 `opscopilot` 子节点 → 双击 **「身份验证」** → 禁用「匿名身份验证」并启用 **「基本身份验证」** 或 **「Windows 身份验证」**。这样外部浏览器打开工作台需要输入 Windows 账号密码，同时完全不影响后台服务与企业微信网关的长连接通信。
