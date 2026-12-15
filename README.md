# AutoShop MCP Pro · 汇川 PLC 编程助手

**1.3.0-rc.2 · Windows 试用版 · 非汇川官方项目**

基于 [jkdodin2003/inovance-autoshop-mcp](https://github.com/jkdodin2003/inovance-autoshop-mcp) 的独立增强版。提供 27 个本地 MCP 工具，用于离线工程读写、编译、静态审查与 HMI 变量导出。无需下载知识库即可试用。

## 新功能 · 开着 AutoShop 看 AI 修改 ST

在 AutoShop 打开离线工程副本，切到要改的 ST 程序页。你可以继续在聊天窗口使用鼠标和键盘，AI 会把修改直接写到当前编辑器，不切换窗口，也不用剪贴板。

**第一次先只读试用**，把这句话发给已连接新版 MCP 的助手：

> 请调用 `autoshop_live_status`，告诉我当前工程、程序名和离线状态。确认目标后用 `autoshop_live_read` 读取当前 ST，先不要修改、保存或编译。

**确认是测试副本后**，可以接着说：

> 请用 `autoshop_live_edit` 在刚才的 ST 程序第一行前加一行注释 `// 测试后台编辑`，保留原文并回读核对。不要保存或编译。

需要编译时再要求调用 `autoshop_live_compile`。**全部编译可能保存整个工程，即使编译失败。** 本模式只处理离线工程，不连接或下载到 PLC。

当前实测中文 AutoShop 4.12.0.2、H5U、当前显示的 ST 编辑器。支持识别 USB 和 IPv4 网口的未登录状态。梯形图、变量表和自动切换程序页暂不支持。参见[使用条件、备份和排错](docs/USAGE.md#live)。

## 把这个仓库交给豆包或其他助手

复制下段文字，附上仓库地址。只发送链接通常只会触发网页摘要。私有仓库需先给同事读取权限，无法读取时可提供解压后的 README 和安装指南。

> 请用中文帮我安装此仓库的 Windows 试用版，先读 README.md、AGENTS.md 和 docs/INSTALL.md。先判断你是否能读取仓库、执行本机命令、注册本地 stdio MCP。只具备网页能力时，请一步一步指导我双击安装。能操作本机时先检查依赖，取得我对安装目标和客户端的确认后再安装。不要改系统策略、覆盖已有配置、上传工程或连接 PLC。最后分别报告本机自检、客户端连接和工具调用的实际结果。没有实际验证的步骤请注明。

## 资料检索（可选）

已有手册时，请另按[本地知识库安装指南](knowledge/SETUP.md)安装独立的 4 个检索工具。只需要知识库时可以跳过工程工具的安装。

## 三步开始

1. 准备 Windows 10/11、已合法安装的 AutoShop、[.NET 8 SDK 和 x86 运行时](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)。64 位电脑装 x64 SDK 和 **x86 .NET Runtime 8**。本版实测 AutoShop 4.12.0.2。
2. 在 GitHub 点 **Code → Download ZIP**，完整解压到可写目录。核对来源和脚本后双击 **Install.cmd**。未找到 AutoShop 或脚本受限时看[安装指南](docs/INSTALL.md)。默认安装到当前用户目录，生成配置片段，不改其他客户端。
3. 按[客户端配置](docs/INSTALL.md#clients)连接或使用 CLI。首次试用仅运行下面的检查，不打开生产工程。

> 请实际调用 autoshop_doctor 报告版本，再调用 autoshop_review_project 审查草稿，参数为 {"pous":[{"name":"MAIN","il":"LD X0\nOUT Y0\nLD X1\nOUT Y00"}]}。不写入工程。预期看到 MULTI_WRITE，请告诉我冲突位置。

**成功标准**：本机安装显示自检通过，客户端能返回 AutoShop 版本，样例能识别 Y0 与 Y00 的重复写入。仅能阅读 README 的助手无法直接调用本机程序。

## 试用范围

- 先用副本。新建拒绝同名覆盖。增量修改中，提交的程序块会整体替换。编译失败后工作目录仍可能包含修改。详见[使用与恢复](docs/USAGE.md)。
- **暂勿使用 H3U 的 delete_variables**，在 4.12.0.2 上曾导致 Worker 退出。未逐一验证全部 CPU。静态规则只提供线索，编译成功不能证明设备行为正确。
- 本地 MCP 有文件读写权限。只向可信客户端开放，保留工具审批。客户端可能把源码、设备信息和本机路径发送给模型服务。未经公司批准不要导入真实工程。
- [资料中心 · 56 项官网检索入口](knowledge/README.md) · [更新记录](CHANGELOG.md) · [反馈与维护](CONTRIBUTING.md) · [隐私和授权](SECURITY.md) · [上游文档快照](UPSTREAM.md)

请在仓库 **Issues → New issue** 选择模板。仅提交最小脱敏样例，禁止粘贴客户工程、配置文件或完整日志。安全和隐私问题请走私密渠道。

[MIT](LICENSE) · 保留上游版权和许可。Inovance、AutoShop 属于相应权利人。本项目不代表汇川，不附带厂商软件或手册。
