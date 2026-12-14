# 安装、连接与回退

## 环境检查

- Windows 10/11，普通用户即可。安装汇川 AutoShop 后先确认软件可在本机使用。[汇川官网](https://www.inovance.com/)提供厂商入口，授权及版本由使用者确认。
- 从 [Microsoft .NET 8 下载页](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0) 安装 SDK 和 32 位 .NET Runtime。64 位电脑既要 x64 的 .NET 8 运行环境，也要 x86 运行时。较新 SDK 还需能构建 net8.0。首次还原依赖可能需要网络。
- 在解压目录打开 PowerShell。以下命令在仓库根目录运行。检查不安装服务，完整 doctor 检测在构建后执行。

~~~powershell
powershell.exe -NoProfile -File .\scripts\Install.ps1 -CheckOnly
~~~

## 安装一次即可

双击 Install.cmd 等同于下方第一条命令。根据需要**任选一条**。自定义目录请替换为含 AutoShop.exe 的文件夹。脚本会在源码目录生成 bin 和 obj，在当前用户 LocalAppData 下新建独立版本目录。不会下载厂商软件或修改系统策略。

~~~powershell
powershell.exe -NoProfile -File .\scripts\Install.ps1
powershell.exe -NoProfile -File .\scripts\Install.ps1 -AutoShopDir "D:\Inovance\AutoShop"
powershell.exe -NoProfile -File .\scripts\Install.ps1 -Client Codex
powershell.exe -NoProfile -File .\scripts\Install.ps1 -Client Claude
~~~

<a id="clients"></a>
## 连接客户端

**豆包或其他桌面助手**：先看当前客户端是否明确支持自定义本地 stdio MCP。若支持，打开安装结果中的 mcp.json，将服务项合并到已有 mcpServers；表单方式则填写 command 和 args，数组中各项分开填写。保留其他服务。若只有远程 URL 输入框，请用下方 CLI 或其他支持 stdio 的客户端，勿把本地服务暴露到公网。暂未验证豆包具体版本。

**Codex / Claude Code**：已安装相应 CLI 且同意注册时可使用上面的 -Client 参数。自动注册的名称为 inovance-autoshop-pro。若已双击安装，在安装结果目录打开 PowerShell，执行第一段，再按客户端选一条命令。执行前检查同名项，保留原配置。Claude Code 使用用户范围。参考 [Codex MCP](https://developers.openai.com/codex/mcp/) 和 [Claude Code MCP](https://code.claude.com/docs/en/mcp)。

~~~powershell
$cfg = Get-Content -Raw -Encoding UTF8 .\mcp.json | ConvertFrom-Json
$service = $cfg.mcpServers.'inovance-autoshop-pro'
$exe = $service.command
$dir = $service.args[2]
~~~

~~~powershell
codex mcp add inovance-autoshop-pro -- "$exe" serve --autoshop-dir "$dir"
claude mcp add --transport stdio --scope user inovance-autoshop-pro -- "$exe" serve --autoshop-dir "$dir"
~~~

完全退出并重启所选客户端。只启用一个版本，避免工具名冲突。运行 README 的两项验证。可选技能位于安装目录的 skills/inovance-autoshop，可按客户端规则导入，先备份旧版本。MCP 服务无需技能也可工作。

## 没有 MCP 时的本地自检

在安装结果目录执行上面的配置读取段，然后运行下列命令。每条单独执行。不要将本机配置文件发给别人。

~~~powershell
& $exe --autoshop-dir "$dir" cli autoshop_doctor
& $exe --autoshop-dir "$dir" cli autoshop_review_project '@check.json'
& $exe cli list-tools
~~~

## 故障排查

| 现象 | 检查顺序 |
|---|---|
| 提示脚本被禁止 | 确认来源并查看组织策略。下载文件可能被 Windows 标记。请由管理员按组织流程审核或签名，勿关闭系统防护。可按 UPSTREAM.md 的 Build 部分手动构建。 |
| dotnet 未找到 | 安装 SDK，重新打开终端，检查 dotnet --list-sdks。 |
| Worker 启动失败 | 检查 x86 .NET 8、AutoShop.exe 所在目录和本机软件完整性，不从他人电脑复制 DLL。 |
| 构建失败 | 核对依赖源、磁盘权限和 SDK；优先使用新解压目录。 |
| 未显示工具 | 确认是 stdio、绝对路径、各参数分开、配置作用域正确，完全重启客户端。 |
| 只出现 CLI 成功 | 还未证明客户端已连接。使用 README 的实际调用测试。 |
| 同名服务已存在 | 新版目录已保留。先记录旧项，再手动切换 command 和 args。 |

## 更新、回退和卸载

保留原安装目录及旧配置副本，下载指定版本后以 Manual 模式并排安装。自检成功后只替换该服务的命令与参数，重启并复测。失败则恢复旧项并重启。卸载时先在客户端停用和移除该服务；确认无引用后由用户决定是否清理对应版本目录。保留项目、备份和资料。
