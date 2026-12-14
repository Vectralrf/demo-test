# 从草稿到离线工程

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
