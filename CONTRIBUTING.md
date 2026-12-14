# 反馈及长期维护

同事请在 Issues 搜索相似问题，选择“故障反馈”或“功能建议”。先在临时目录用虚构变量和最少网络复现。只提供版本、错误摘要和脱敏步骤。安全问题按 SECURITY.md 处理。

维护者按数据丢失、编译误判、功能缺陷、使用体验分类。每次修复关联 Issue、补复现测试、核对旧工程副本、记录验证环境与未覆盖范围，更新 VERSION、技能版本和 CHANGELOG。先发布候选版，确认回退可用后再标记稳定版。

## 维护者验证

在独立检出目录运行。需要 SDK 和测试依赖。第一组只跑静态审查；第二组需要本机 AutoShop，排除已知的 H3U 删除变量崩溃用例。不要把排除项统计为通过。

~~~powershell
dotnet build InovanceAutoshopMcp.sln -c Release
dotnet test -c Release --no-build --filter "FullyQualifiedName~ReviewTests"
dotnet test -c Release --no-build --filter "FullyQualifiedName!~LiveAutoShop_H3U"
~~~

发布前在干净目录解压试装，核对 doctor、工具列表、草稿自检、旧版并行和手动回退。审查待提交清单和历史，排除本地配置、公司资料、备份及二进制。核实厂商许可，保留上游声明。上传、打标签及变更可见性分别由仓库所有者确认。
