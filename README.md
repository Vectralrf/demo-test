# AutoShop MCP Pro · 汇川 PLC 编程助手

**1.3.0-rc.14 · Windows 试用版 · 非汇川官方项目**

基于 [jkdodin2003/inovance-autoshop-mcp](https://github.com/jkdodin2003/inovance-autoshop-mcp) 的独立增强版。提供 39 个本地 MCP 工具，用于离线工程读写、编译、静态审查与 HMI 变量导出。无需下载知识库即可试用。

## rc.14 更新了什么？

- **打开工程看梯形图**。可在已打开的 ST 和独立 LD 程序页之间切换。未打开页的自动打开仍在试验中，梯形图暂不支持实时编辑。
- **修复离线编译和写入问题**。补注册 ST 机型，减少系统库功能块误报“库函数未导入”。已有 H530 FB／FC 只改正文时默认保留参数和局部变量。
- **修正地址范围**。按实际位宽计算已有 H530 工程中 D／R 区结构体数组的占用，改进扩展运动轴记录和中文轴名读取。

升级前请查看[更新日志中的参数表兼容说明](CHANGELOG.md)，先用工程副本验证。

## 改程序时，需要关掉 AutoShop 吗？

**只改 ST 正文，可以一直开着。** 修改结构体、变量或新增轴时，可以先生成计划，退出 AutoShop 后再写入。工程处于离线状态时才能使用实时工具。请先用工程副本试用。

[下载安装](#install) · [首次试用](#try) · [使用与恢复](docs/USAGE.md) · [更新记录](CHANGELOG.md)

下表省略统一前缀 `autoshop_`。例如 `live_read` 的完整工具名是 `autoshop_live_read`。

### 🟢 一、保持 AutoShop 打开，直接操作

| 对象 | 能做什么 | 工具 |
| --- | --- | --- |
| 工程和程序页 | 核对工程、离线状态、程序清单和已打开的页。切换已打开的 ST 或梯形图（LD）页，梯形图仅支持导航 | `live_status` · `live_open` |
| ST 正文 | 读取当前可编辑的 MAIN 或 SBR，按唯一原文替换一段或整页，回读校验版本，检查异常断词 | `live_read` · `live_edit` · `live_verify` |
| 备份和撤销 | 修改前备份，按工程和程序保留最近 100 份有效备份。按步数、时间点或备份文件恢复，恢复前也会备份 | `live_history` · `live_restore` |
| 全部编译 | 等待新产物，解析本轮 ST 报错和行列。已修改的 ST 缺少成功诊断时不报成功 | `live_compile` |

- **后台编辑不占用鼠标、键盘或剪贴板。** 编辑器内的选区和插入点会移动，写入时请勿同时修改同一页。正文修改不会自动更新其他程序的调用接口。
- **未打开的 ST 或 LD 页**默认请手动打开。仅在测试副本中显式传入 `session`、完整程序名和 `allowTreeOpen=true` 才尝试从工程树打开。可能出现提示框，工具只处理严格匹配的已知提示。遇到其他弹窗或超时，请停止并检查。
- **编译可能保存整个工程，即使编译失败。** 未改动的 ST 可能没有新诊断。编译通过不代表逻辑正确或设备运行安全。

### 🟡 二、先准备，退出 AutoShop 后再应用

**保存副本 → 生成计划 → 核对内容 → 完全退出 AutoShop → 用同一 planId 应用 → 重开工程并编译。** 准备阶段只生成本机计划。应用前检查工程占用和配置变化。旧版计划或已变化的配置需要重新准备。

| 对象 | 能做什么 | 主要限制 | 工具（准备 / 应用） |
| --- | --- | --- | --- |
| 已有结构体 | 追加成员或提供完整成员表 | 完整列表会替换原列表，请核对被移除的成员。新建走离线工具 | `live_struct_prepare` / `live_struct_apply` |
| 全局变量和 FB 实例 | 增改变量、添加功能块实例 | 不删除变量，不编辑 FB 正文 | `live_variables_prepare` / `live_variables_apply` |
| 运动轴 | 基于现有轴记录追加虚拟轴、脉冲轴或 EtherCAT 轴 | 需要已有模板。物理轴需显式确认。失败时尝试恢复工程文件和总线配置 | `live_axis_prepare` / `live_axis_apply` |
| EtherCAT 从站 | **仅预览**同型号记录克隆 | 即使返回 `ok=true` 也未写入工程。检查 `previewOnly=true`，不分配 PDO／IO 映射 | `live_slave_prepare` / `live_slave_apply` |

### 🔵 三、使用离线工具

修改已有工程前先退出 AutoShop，复制完整工程目录。以下工具直接处理文件，没有上面的两步计划。新建工程、查指令、审查草稿不需要关闭无关工程。

| 任务 | 工具 |
| --- | --- |
| 创建、批量构建、独立编译工程 | `create_project` · `build_project` · `compile_project` |
| 解包、打包 .hcpp，导入 .flib 库 | `unpack_hcpp` · `pack_hcpp` · `import_library` |
| 写入梯形图指令表 IL、ST 程序及支持的 FB／FC | `write_ladder_il` · `upsert_st_pou` |
| 新建或更新结构体、枚举、变量 | `upsert_structs` · `upsert_enums` · `upsert_variables` |
| 重命名或删除程序、删除变量 | `rename_pou` · `delete_pou` · `delete_variables`（**H3U 禁用删除变量**） |
| 配置支持的网口、Modbus、串口、GL20 模块及运动轴 | `configure_hardware` · `configure_motion_axes` |
| 检查工程、读取程序、静态审查、导出 HMI 变量 | `inspect_project` · `read_pou` · `review_project` · `export_hmi_tags` |
| 环境自检、查询机型和指令 | `doctor` · `list_models` · `search_instructions` |

**注意读取来源。** 工程打开时，`read_pou` 和 `inspect_project` 可能读取同名归档快照。看到 `snapshotPath` 时请核对时间。要看编辑器里尚未保存的 ST，请用 `live_read`。

### ⚪ 四、目前不能自动完成

- **在线 PLC 操作**。本项目不提供登录、下载、运行、在线监控或调试。
- **图形化实时编辑**。不支持在打开的梯形图上拖放元件，也不制作 HMI 画面或配方。
- **实际从站变更**。添加、删除、换型、修改 PDO／IO 映射和总线拓扑，请在 AutoShop 设备库中人工完成。新增运动轴不等同于配置好驱动器。
- **代替人工确认**。不会自动关闭你的工程、处理未知弹窗或验证现场动作。

<a id="try"></a>
## 首次试用 · 先读，再改，最后编译

在 AutoShop 打开离线工程副本，切到要改的 ST 程序页。你可以继续在聊天窗口使用鼠标和键盘，AI 会把修改直接写到当前编辑器，不切换窗口，也不用剪贴板。

**第一次先只读试用**，把这句话发给已连接新版 MCP 的助手：

> 请调用 `autoshop_live_status`，告诉我当前工程、程序名和离线状态。确认目标后用 `autoshop_live_read` 读取当前 ST，先不要修改、保存或编译。

**确认是测试副本后**，可以接着说：

> 请用 `autoshop_live_edit` 在刚才的 ST 程序第一行前加一行注释 `// 测试后台编辑`，保留原文并回读核对。不要保存或编译。

需要编译时再要求调用 `autoshop_live_compile`。**全部编译可能保存整个工程，即使编译失败。** 本模式只处理离线工程，不连接或下载到 PLC。

实测环境为中文 AutoShop 4.12.0.2、H5U 和 UTF-8 ST 编辑器，支持识别 USB 和 IPv4 网口的未登录状态。其他机型及版本请先核对兼容性。详见[使用条件、备份和排错](docs/USAGE.md#live)。

<a id="install"></a>
## 把这个仓库交给豆包或其他助手

复制下段文字，附上仓库地址。只发送链接通常只会触发网页摘要。私有仓库需先给同事读取权限，无法读取时可提供解压后的 README 和安装指南。

> 请用中文帮我安装此仓库的 Windows 试用版，先读 README.md、AGENTS.md 和 docs/INSTALL.md。先判断你是否能读取仓库、执行本机命令、注册本地 stdio MCP。只具备网页能力时，请一步一步指导我双击安装。能操作本机时先检查依赖，取得我对安装目标和客户端的确认后再安装。不要改系统策略、覆盖已有配置、上传工程或连接 PLC。最后分别报告本机自检、客户端连接和工具调用的实际结果。没有实际验证的步骤请注明。

## 资料检索（可选）

已有手册时，请另按[本地知识库安装指南](knowledge/SETUP.md)安装独立的 4 个检索工具。只需要知识库时可以跳过工程工具的安装。

## 三步开始

1. 准备 Windows 10/11、已合法安装的 AutoShop、[.NET 8 SDK 和 x86 运行时](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)。64 位电脑装 x64 SDK 和 **x86 .NET Runtime 8**。本版实测 AutoShop 4.12.0.2。
2. 在[发布页](https://github.com/Vectralrf/demo-test/releases/tag/v1.3.0-rc.14)下载以 `-source.zip` 结尾的附件，或在 GitHub 点 **Code → Download ZIP**，完整解压到可写目录。核对来源和脚本后双击 **Install.cmd**。未找到 AutoShop 或脚本受限时看[安装指南](docs/INSTALL.md)。默认安装到当前用户目录，生成配置片段，不改其他客户端。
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
