# 从草稿到离线工程

<a id="live"></a>
## 打开工程时编辑 ST 和编译

升级后让客户端指向新版程序，重启客户端或重连 MCP。工具列表应包含下表中的实时工具。先用获准的测试副本，确认客户端可以处理源码。读取当前编辑器会把未保存内容交给客户端。

| 工具 | 输入与行为 |
| --- | --- |
| `autoshop_live_status` | 无参数。逐个核对工程目录、当前程序和 `session`。切换页面要求 `offline=true`。`ladderPous` 列出可定位的独立梯形图程序。编辑 ST 还要求 `st=true`。 |
| `autoshop_live_open` | 传完整程序名和当前 session，切换后使用返回的新 session。支持 ST 和 LD，可带 `.LD` 后缀。返回 `language=LD`、`navigationOnly=true` 表示已定位梯形图页，不能调用 ST 编辑工具。未打开的 ST 或 LD 页仅在测试副本上显式传 `allowTreeOpen=true` 试用，工具向工程树发送定向双击消息。若弹窗或超时，请停止并人工检查。 |
| `autoshop_live_verify` | 传 session 和可选的 expectedRevision，检查 matchesExpected 和 suspicious。 |
| `autoshop_live_history` | 查看当前程序的备份记录，最多保留 100 份。 |
| `autoshop_live_restore` | 传 session、当前 revision 和 backup、stepsBack、atTime 三者之一。仅恢复同工程同程序的 rc.4 新格式非空备份，恢复前自动备份当前正文。旧版备份仅供人工核对。 |
| `autoshop_live_read` | 传入 `session`，获取当前正文、版本 `revision` 和未保存标记 `modified`。 |
| `autoshop_live_edit` | 传入 `session`、最新 `revision`、只出现一次的非空原文 `before` 和替换文本 `after`。保留换行，写入后核对正文。 |
| `autoshop_live_compile` | 传入 `session` 和最新 `revision`。确认允许保存整个工程后，才向已核验的 AutoShop 程序版本请求全部编译。 |

**写入与恢复**　编辑会移动 ST 编辑框内的插入点。可以操作其他窗口，写入时请勿同时在同一编辑框打字或改变选区。每次替换前会把该页原文以明文保存在 `%LOCALAPPDATA%\AutoShopShared\LiveBackups`，返回值里的 `backup` 指向对应文件。需要恢复时先核对备份和当前内容，再在编辑器内恢复。备份只含正文，不可直接覆盖工程中的二进制文件。

**归档快照**　read_pou 和 inspect_project 若返回 snapshotPath，请同时查看 snapshotUtc 和 warning。快照可能早于编辑器内容，核对当前页用 live_read。

**排错**

- 找不到窗口或 `st=false` 时，确认使用中文 AutoShop 4.12.0.2，打开含 `.hcp` 的工程目录，显示对应独立 `.ST` 文件的可编辑 UTF-8 程序页。归档快照不能反映当前未保存改动。
- `offline=false` 表示未能确认离线。检查窗口是否有对话框，并确认界面同时显示“未登录”和“未连接”。rc.2 已修复 IPv4 网口误判。不要绕过检查或直接改写打开的工程文件。
- 版本冲突、切换程序页或写入超时时，重新查询状态并回读，核对差异后再决定是否继续。
- 编译可能保存其他程序页。工具检查两个新生成的非空 PRG 文件，已修改的 ST 还需本次成功诊断。未改动的 ST 可能复用上次结果。改回原文后若提示未确认，检查 AutoShop 输出，不要反复发起编译。编译通过不代表完成现场验证。

## 半自动修改与从站预览

先保存工程副本。准备时生成 planId，退出 AutoShop 后再应用。rc.12 及更早版本的旧计划需要重新准备。应用前如果表文件、成员或总线配置变化，请按最新内容重新核对计划，不要重复提交。

| 功能 | 准备工具 | 应用工具 | 结果 |
| --- | --- | --- | --- |
| 结构体 | autoshop_live_struct_prepare | autoshop_live_struct_apply | 复核现有成员后更新结构体 |
| 变量和实例 | autoshop_live_variables_prepare | autoshop_live_variables_apply | 核对表文件后增改 |
| 运动轴 | autoshop_live_axis_prepare | autoshop_live_axis_apply | 先在临时副本核对 MaxMCID，写入后回读，异常时尝试恢复两份文件 |
| EtherCAT 从站 | autoshop_live_slave_prepare | autoshop_live_slave_apply | 仅内存预览，返回 previewOnly=true，工程保持不变 |

**从站预览不分配 PDO 和 IO 地址。** 即使返回 ok=true，也只代表预览成功。实际从站请通过 AutoShop 设备库添加并核对映射。工程修改后请重新打开副本、编译和检查诊断。若回滚失败，请用返回的工程备份恢复。

## 试用顺序

1. 请求 autoshop_doctor、autoshop_list_models，确认目标型号和原生依赖。不要凭系列名称假设支持所有能力。
2. 用 autoshop_review_project 预检草稿。审查旧工程可传 projectPath，工具可能解包并生成工作文件。先复制整个项目至空目录。
3. 在独立临时目录用 autoshop_build_project 构建。使用明确的 model、pous 和绝对 projectPath。新建默认拒绝重名。strictReview=true 会阻断告警。自动纠错仅在明确开启 autoFix=true 后对指定 ST 子程序部分缺分号情形重试一次。
4. 检查 ok、compileCompleted、errorCount 和本轮非空 PRG。带 HMI 导出时还要检查 compile 内层。使用 inspect_project 回读。没有实机或仿真验证时只报告离线结果。

## 编程约定（通用试行）

- MAIN 组织调用次序，每个子程序明确职责和条件。全局变量按接口和用途分组，写明单位、来源和写入方。
- 一个梯形图网络表达一个意图，使用中文注释。不要为排版改变执行顺序。位地址按机型校验，寄存器检查类型宽度和数组跨度。
- 多处写入、未见复位、未引用变量需结合条件、外部接口与间接引用复核。不要自动删除变量或重排实际点位。
- 工程变更前记录基线，逐项审查修改。用合成案例验证边界条件，设备投入使用前由负责工程师按现场流程验证。

## 备份与恢复

对已有工程批量修改须显式设置 incremental=true。只提交要改变的对象，POU 按完整程序体替换。保留返回的 backupPath 和原工程包。遇到归档与工作目录冲突时保留双方，先确认哪份内容有效。独立写入操作会保存修改。备份不等于事务回滚。

在仓库根目录运行，替换为实际备份路径和不存在的目标目录。

~~~powershell
.\skills\inovance-autoshop\Restore-AutoShop.ps1 -BackupPath "D:\Example\snapshot" -Destination "D:\Example\Recovered"
~~~

恢复后分别核对工程包与 workspace 中的文件。确认前保留原文件和备份。
