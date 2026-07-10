# 日报 Agent（DailyReportAgent）v2

Windows 桌面工具：采集多个 SVN/Git 仓库的提交（按日期+作者过滤）→ LLM 生成团队模板格式日报 → 界面预览编辑 → 保存到 Obsidian vault → 推送钉钉群（多群可选）。

## v2 新增

- **左侧导航五页面**：日报 / 仓库 / 定时 / 日志 / 设置
- **SVN 账号密码**：仓库级配置，密码 DPAPI 加密本地存储，带「测试连接」
- **Git 仓库支持**：读本地仓库（git log --author），无需密码
- **钉钉多目标群**：设置页维护群列表（每群一个加签机器人），日报页下拉选择推送目标，带「测试推送」
- **另存到目录**：日报副本可另存任意目录（不参与推送状态机）
- **定时生成**：每天定时自动采集+生成+保存草稿，托盘气泡通知提醒审阅；推送始终人工
- **系统托盘常驻**：关窗最小化到托盘（可在定时页关闭）
- **日志**：UI 日志页（类别过滤）+ 文件日志（%APPDATA%\DailyReportAgent\logs，保留 30 天）

对应文档：`日报Agent-SPEC.md`（输入输出契约）、`日报Agent-PLAN.md`（架构与里程碑）。

## 环境要求

| 项 | 要求 |
|---|---|
| 系统 | Windows 10/11 x64 |
| 运行时 | .NET 8 SDK（编译用）；或仅装 .NET 8 Desktop Runtime（只运行发布包） |
| SVN | svn 命令行客户端可用（安装 TortoiseSVN 时勾选 **command line client tools**，验证：`svn --version`） |
| LLM | 智谱 BigModel API Key（Anthropic 兼容端点，已预置 `https://open.bigmodel.cn/api/anthropic`） |

## 编译与运行（Windows）

```bash
cd DailyReportAgent
dotnet build
dotnet run --project App
```

跑单元测试（48 个，覆盖 SPEC F1–F4 全部契约）：

```bash
dotnet test
```

一键构建 exe（推荐，先跑测试再发布）：

```bash
build.bat              # 框架依赖单文件 exe → dist\DailyReportAgent.exe（目标机需装 .NET 8 Desktop Runtime）
build.bat standalone   # 额外产出自包含 exe → dist-standalone\（无需装运行时，体积 ~150MB）
```

或手动发布：

```bash
dotnet publish App -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

## 首次配置（全部在界面完成）

首次启动后点击主界面的 **「设置」** 按钮，填写：

| 分组 | 字段 | 说明 |
|---|---|---|
| Obsidian Vault | Vault 路径 | vault 根目录，可「浏览…」选择 |
| | 日报子目录 | 默认 `日报` |
| SVN | SVN 用户名 | 区分大小写，精确匹配 commit 作者 |
| | 超时(秒) | 默认 30 |
| LLM | Base URL | 预置 `https://open.bigmodel.cn/api/anthropic` |
| | 模型 | 默认 `glm-4.7`，按你开通的改 |
| | API Key | 智谱 API Key（密码框显示） |
| 钉钉 | Webhook / Secret | 加签模式；可留空后补，留空时推送按钮禁用 |
| 常驻工作项 | 多行文本 | 每行一项，原样出现在【本周】末尾 |

SVN 仓库列表在 **「管理仓库」** 按钮里维护（别名 + working copy 路径或 URL）。

配置持久化在 `%APPDATA%\DailyReportAgent\config.json`，一般无需手动编辑。

## 使用流程

1. **① 采集并生成日报**：拉取本周一至所选日期的 SVN 提交（今日/本周自动切分），按工单号聚合，LLM 生成每个工单的一句进展说明，装配成团队模板格式（【今日】/【本周】/【需协调/预警】）
2. 左侧预览区**直接编辑**：改措辞、把【进行中】改成【完成】或补百分比（LLM 被禁止生成进度，防编造）
3. **② 保存到 Vault**：写入 `{vault}\日报\YYYY-MM-DD.md`，Obsidian 即时可见；文件尾部附带原始提交清单供比对
4. **③ 推送钉钉**：推送正文（不含附录）到群；成功后状态置 sent，**同一天永不重推**（防重发）

状态机：`draft →(推送成功)→ sent`；失败置 `failed` 可重试。状态持久化在日报文件 frontmatter 中。

## 设计要点

- 工单号（`WLZQ-123`）、版本号（`【0.3.1.0】`）、需求/修复类型全部由**代码正则**从 commit message 提取，不经 LLM
- LLM 只产出「工单号→一句话进展」JSON，机器校验：key 集合与工单完全一致、单行 ≤60 字、禁止百分比与【完成】；不合规自动重试 1 次，仍败则报错不落盘
- 附录提交清单由代码直接生成，与 svn log 一一对应，无编造无遗漏
- commit message 里没有工单号的提交归入【其他】条目（降级可用）

## 已验证 / 未验证

- ✅ Core 48 个单元测试全绿（Linux CI 环境，.NET 8）
- ✅ Core 与 App 编译 0 警告 0 错误
- ⚠️ 未验证（需你在 Windows 上做）：WinForms 界面实际运行、真实 SVN 仓库采集、智谱 API 真实调用、钉钉真实推送。建议按 SPEC §7 十行联锁表逐行手工验收
