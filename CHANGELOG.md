# 更新日志

## 1.3.0-rc.14 · 梯形图导航与离线工程修复

- **梯形图切换**。AutoShop 保持打开且工程离线时，可从 `live_status` 的 `ladderPous` 选取独立 LD 程序，用 `live_open` 切换。已实测从 ST 切到已打开的 LD 页再切回。未打开页的工程树定位只通过模拟测试，默认关闭，仅在测试副本上明确传入 `session`、完整程序名和 `allowTreeOpen=true` 试用。暂不支持实时编辑梯形图。
- **系统库编译**。修复部分 H530 工程无界面编译前未注册 ST 机型的问题，减少 `TRIG.R_TRIG`、`TRIG.F_TRIG` 等实例被误报为“库函数未导入”的情况。仍依赖本机 AutoShop 的机型配置和系统库，缺失的第三方库仍需另行提供。
- **保护 FB／FC 接口**。以前只提交正文可能清空参数和内部变量。修改已有 H530 功能块或函数的正文时，省略 `parameters` 和 `variables` 即可保留原表。重建时需显式传入 `replaceParameters=true` 和完整参数表。传空表的旧脚本请先检查。
- **地址审查**。已有 H530 工程的 D／R 区按原生总位数计算结构体数组占用，避免把元素个数当作寄存器字数。宽度未知时不要据此判断无冲突，先核对 `last` 和 `WIDTH` 提示。此修复不包含 HMI 结构体数组逐字段导出。
- **兼容性**。改进扩展运动轴记录和 UTF-8／GBK 中文轴名读取。在 Worker 中拦截可能导致崩溃的 H3U 删除变量操作。

## 1.3.0-rc.13 · 计划冲突检查和失败回滚

- 新计划校验表文件或完整 EtherCat.dat 内容，旧计划须重新准备。同工程计划互斥应用。
- 结构体核对实际成员，运动轴使用临时工程核验 MaxMCID，写入或回读异常时尝试恢复 .hcp 和 EtherCat.dat。
- 从站功能仅生成内存预览，不向工程写入未分配映射的从站。
- 仅工程树打开期间处理目标窗口的精确匹配单按钮提示，其他对话框留给用户。
- 工具总数 39，新增计划冲突、双文件回滚、预览和弹窗匹配测试。

## 1.3.0-rc.12 · 受限半自动 EtherCAT 从站克隆

- 新增试验性 `autoshop_live_slave_prepare` / `autoshop_live_slave_apply`：仅克隆 `EtherCat.dat` 中已存在的同型号从站记录（不改型号/ESI），自动分配新节点号并改名称（可选 parent/slot），更新头部从站计数 0x10000009、重算 CRC，并在 apply 前检测 AutoShop 退出/自动备份工程。
- 必须显式 `confirmClone=true`；不重新分配 PDO/IO 过程数据、变量表或 0x19xx 配置块，仅限测试副本结构验证；真实设备请在 AutoShop 界面添加。

## 1.3.0-rc.11 · 半自动运动控制轴添加

- 新增 `autoshop_live_axis_prepare` / `autoshop_live_axis_apply`：读取现有运动轴，校验并追加新轴，退出 AutoShop 后合并现有轴调用 `configure_motion_axes` 重写 EtherCat.dat / MaxMCID 并自动备份工程。
- prepare 校验轴名/axisId 唯一、axisType、Virtual 可直接准备，Pulse/EtherCAT 必须显式 `confirmHardware=true`；apply 重新读取当前轴配置，若与准备时不一致则拒绝，防止覆盖手工改动。
- Worker 新增只读动作 `read_motion_axes`，供半自动流程核对现有运动轴。

## 1.3.0-rc.10 · 变量表半自动允许非 ST 页发起

- `live_variables_prepare` 不再要求当前活动页必须是 ST 子程序：当用户在 GVL_HMI / GVL_VAR / 功能块实例等变量表页面时也可直接准备；仅在当前页是 ST 时才检查未保存改动。

## 1.3.0-rc.9 · 半自动变量表与功能块实例编辑

- 新增 `autoshop_live_variables_prepare` / `autoshop_live_variables_apply`：照搬结构体半自动流程，支持全局变量表（GVL_HMI/GVL_Axis/GVL_VAR/GVL_IO/GVL_Cylinder/变量表等）变量增改与 `功能块实例.fbi` 实例新增（`isFbInstance=true` 或 dataType 为已有 FB 类型）。
- prepare 校验变量名/类型/重名并要求当前 ST 页无未保存改动，生成 planId（不写工程）；用户完全退出 AutoShop 后 apply 检测窗口与 .hcp 锁，调用现有 `upsert_variables` 离线写入并返回 backupPath。
- 不自动删除变量；变量表修改完成后仍需重开工程并用 `live_compile` 验证。

## 1.3.0-rc.8 · 半自动结构体编辑

- 新增 `autoshop_live_struct_prepare` / `autoshop_live_struct_apply`：针对打开中的工程提供半自动 STRUCT 编辑流程。prepare 校验成员（支持完整 `members` 或 `addMembers`）、要求当前 ST 页已保存并生成 planId；用户完全退出 AutoShop 后 apply 校验工程未被占用/未加锁，调用现有 `upsert_structs` 离线写入并返回 backupPath；最后用户重开工程用 live_compile 验证。
- 计划文件保存在 `%LOCALAPPDATA%\AutoShopShared\LiveStructPlans\<planId>.json`；apply 前会检测 AutoShop 窗口与 .hcp 文件锁，工程仍被占用时拒绝执行。

## 1.3.0-rc.7 · 备份保留策略

- 每个工程+程序的 LiveBackups 快照只保留最新 100 份，每次 save_backup 后自动清理更早的有效快照（仅删除同工程同程序且通过校验的快照，不影响其他程序/工程和旧格式文件）。
- `live_history` 返回新增 `retentionLimit: 100`；清理失败不影响编辑写入。
- 新增单元测试验证按程序/工程隔离的 100 份保留策略。

## 1.3.0-rc.6 · 多步回退与时间点回退

- 新增 `autoshop_live_history`：列出当前工程/程序的 LiveBackups 有效快照（新→旧，含 stepsBack、时间、revision、路径、是否与当前正文相同）。
- `autoshop_live_restore` 支持三选一：`backup` 路径、`stepsBack=N`（N=1 撤销最近一次 live_edit/live_restore，N=3 回到 3 次操作前）、`atTime='yyyy-MM-dd HH:mm:ss'`（取该时刻之后第一次操作前的快照，即该时刻的正文状态）。
- 返回新增 `restoredFrom`（来源备份、时间、revision）；恢复前仍会先备份当前正文，因此恢复操作本身也可被再次撤销。

## 1.3.0-rc.5 · 工程树打开的弹框处理

- `live_open(allowTreeOpen=true)` 增加弹框处理：后台线程点击工程树节点期间，主线程轮询本项目 AutoShop 进程的顶层模态对话框；仅对已知的良性提示“试图执行的操作不受支持。”自动发送 IDOK 关闭，避免调用阻塞 15 秒并导致 `offline` 变 false；其他任何对话框一律不关闭，立即返回对话框文字并停止。
- 返回结果新增 `dismissedDialogs` 记录已自动关闭的提示。

## 1.3.0-rc.4 · 实时编辑保护和诊断

- 恢复检查路径、链接、工程、程序与正文校验值。拒绝空文件、损坏文件和旧格式。
- 诊断缺失、空白或不可读时不报成功，发现新错误立即返回。归档快照同时报告来源、时间和过期提示。
- 切页前后实际比较前台窗口。工程树打开仅供测试副本显式启用，部分环境可能出现不支持的操作提示。
- 增加恢复、诊断、归档快照和实时接口回归用例。

## 1.3.0-rc.3 · 实时编辑可靠性增强

- `live_compile` 等待并轮询全部编译产物，按本轮新生成的 `STTemp/*.rst` 汇总成功/失败单元与行列诊断；修复旧版只查中文 POU 名 `.rst` 导致永远无法确认成功的问题；超时 120 秒并返回产物状态。
- 新增 `live_open`（在已打开的程序页之间切换）、`live_verify`（回读校验 revision 并扫描 Tab/控制符断词损坏，如 `ELS<Tab>E`）、`live_restore`（按 LiveBackups 备份整体恢复编辑器正文）。
- `live_status` 增加 `pous` 与 `openTabs`；`live_edit` 增加 `matchMode='trimTrailingWhitespace'` 与更具体的未匹配提示；备份文件名包含程序名。
- `read_pou` / `inspect_project` 在 `.hcp` 被 AutoShop 占用或 `.hcpp` 工作目录冲突时，自动读取同目录 `.hcpp` 快照并在临时目录解包，不再报文件占用 / Archive changed。
- 技能文档更新：实时模式标准流程、备份与回读校验规则、同名多程序全名要求、离线 headless 编译边界。

## 1.3.0-rc.2 · 打开工程时编辑和编译 ST

- 增加 4 个工具，支持查询窗口、读取当前 ST、按原文替换和请求全部编译。后台写入不模拟鼠标键盘，不使用剪贴板。
- 写入前检查离线状态、程序页、正文版本和选区，备份原文，写入后回读。编译可能保存整个工程。
- 修复 rc.1 将 IPv4 网口的未登录状态误判为无法离线编辑的问题。增加 USB、IPv4 和异常状态测试。
- [使用示例与限制](docs/USAGE.md#live)。独立知识库版本不变。

## 1.2.0-rc.1 · 本地知识库

- 独立的检索、文档清单、覆盖统计和原文回读工具。支持离线索引和按内容增量更新。无需附带厂商资料。

## 1.1.0-rc.2 · 资料索引

- 新增 56 项官网检索入口和机器可读目录。未打包手册、公司工程或签名链接。安装流程与 rc.1 一致。


## 1.1.0-rc.1 · 本地试用候选版

- 工程保护：写入快照、独立恢复、归档冲突提示及增量构建。
- 编译：修正嵌套结果、排除旧产物，增加中文诊断和有限的 ST 自动复编。
- 审查：新增 autoshop_review_project，检查重名、范围重叠、多个写入点及部分梯形图问题。
- 安装：Windows 用户级并排安装、本机自检、可选 Codex 和 Claude Code 注册，提供 AI 阅读入口及问题模板。
- 已知限制：H3U 删除变量会触发已知崩溃，暂勿使用。未验证豆包客户端直连。资料中心提供 56 项官网检索入口，直链下载未验证，未包含知识库引擎。

## 1.0.0 · 上游基线

来自 [上游提交 4d66a09](https://github.com/jkdodin2003/inovance-autoshop-mcp/tree/4d66a09672400d1234964ebcb222e57a8ba64a12)。本包保留源码及 JSON 示例规格，不附预编译示例工程。
