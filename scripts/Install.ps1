#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$AutoShopDir = $env:AUTOSHOP_DIR,
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA 'AutoShopMCP'),
    [ValidateSet('Manual','Codex','Claude')][string]$Client='Manual',
    [switch]$CheckOnly
)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$src = Split-Path $PSScriptRoot
$ver = (Get-Content -LiteralPath (Join-Path $src VERSION) -Raw).Trim()
if ($ver -notmatch '^\d+\.\d+\.\d+(-[0-9a-z.]+)?$') { throw '版本文件无效' }
if (!$env:LOCALAPPDATA) { throw '需要 Windows 用户环境' }
$dotnet = (Get-Command dotnet.exe -ErrorAction SilentlyContinue).Source
if (!$dotnet -or !(& $dotnet --list-sdks | Where-Object {$_ -match '^([89]|[1-9]\d+)\.'})) {
    throw '请安装 .NET 8 SDK 并重新打开终端。见 docs/INSTALL.md。'
}
$x86 = if ([Environment]::Is64BitOperatingSystem) { Join-Path ${env:ProgramFiles(x86)} 'dotnet\dotnet.exe' } else { $dotnet }
foreach ($hostPath in @($dotnet,$x86)) {
    if (!(Test-Path -LiteralPath $hostPath) -or !(& $hostPath --list-runtimes | Where-Object {$_ -match '^Microsoft\.NETCore\.App 8\.'})) {
        throw "缺少 .NET 8 运行时，请检查 $hostPath 。见 docs/INSTALL.md。"
    }
}
if ($AutoShopDir) {
    if (!(Test-Path -LiteralPath (Join-Path $AutoShopDir AutoShop.exe) -PathType Leaf)) { throw '请指定含 AutoShop.exe 的目录。' }
    $env:AUTOSHOP_DIR=(Get-Item -LiteralPath $AutoShopDir).FullName
}
Write-Host "依赖检查通过。AutoShop 由编译后的 doctor 进一步验证。版本 $ver"
if ($CheckOnly) { return }
$base=[IO.Path]::GetFullPath($InstallRoot)
$dest=Join-Path $base ($ver+'-'+[guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $dest | Out-Null
Write-Host "独立安装目录 $dest"
foreach ($component in 'McpServer','Worker') {
    $project=Join-Path $src "src\InovanceAutoshop.$component\InovanceAutoshop.$component.csproj"
    $out=if($component -eq 'Worker'){Join-Path $dest worker}else{$dest}
    & $dotnet build $project -c Release -o $out --nologo
    if ($LASTEXITCODE -ne 0) { throw "构建失败 $component，未注册客户端。" }
}
$exe=Join-Path $dest 'inovance-autoshop-mcp.exe'
$raw=& $exe cli autoshop_doctor
if ($LASTEXITCODE -ne 0) {throw 'AutoShop 检测失败。请确认本机安装或通过 -AutoShopDir 指定目录。'}
$d=$raw | ConvertFrom-Json
if (!$d.ok -or !$d.zeroGuiHeadlessReady -or ($d.loadedDlls.PSObject.Properties.Value -contains $false) -or ($d.stToolchain.PSObject.Properties.Value -contains $false)) {
    throw '原生 DLL 或 ST 编译依赖不完整，请修复 AutoShop 安装。'
}
$dir=$d.autoShopDir
$argList=@('serve','--autoshop-dir',$dir)
$name='inovance-autoshop-pro'
$config=@{mcpServers=@{$name=@{command=$exe;args=$argList}}}
[IO.File]::WriteAllText((Join-Path $dest 'mcp.json'),($config | ConvertTo-Json -Depth 6),(New-Object Text.UTF8Encoding($false)))
Copy-Item -LiteralPath (Join-Path $src LICENSE) -Destination $dest
Copy-Item -LiteralPath (Join-Path $src 'skills') -Destination $dest -Recurse
$check=Join-Path $dest 'check.json'
[IO.File]::WriteAllText($check,'{"pous":[{"name":"MAIN","il":"LD X0\nOUT Y0\nLD X1\nOUT Y00"}]}')
$res=& $exe --autoshop-dir $dir cli autoshop_review_project ("@"+$check)
if ($LASTEXITCODE -ne 0 -or !(($res | ConvertFrom-Json).findings.rule -contains 'MULTI_WRITE')) {throw '静态审查自检失败，未注册客户端。'}
Write-Host "本机自检通过。AutoShop $($d.autoShopVersion)；配置片段 $dest\mcp.json"
if ($Client -ne 'Manual') {
    $cli=Get-Command $Client.ToLowerInvariant() -ErrorAction Stop
    $ErrorActionPreference='Continue'
    $info=& $cli mcp get $name 2>&1
    $ErrorActionPreference='Stop'
    if ($LASTEXITCODE -eq 0) { throw '检测到同名服务，已保留原配置。请按升级指南切换。' }
    if (([string]::Join(' ',@($info))) -notmatch 'No MCP server (named|found)') { throw '无法确定客户端配置，已停止自动注册。请手动合并。' }
    if ($Client -eq 'Claude') { & $cli mcp add --transport stdio --scope user $name -- $exe @argList }
    else { & $cli mcp add $name -- $exe @argList }
    if ($LASTEXITCODE -ne 0) {throw '客户端注册失败，请使用 mcp.json 手动合并。'}
    Write-Host '已提交注册。请重启客户端并实际调用 autoshop_doctor 验证连接。'
} else { Write-Host '尚未连接 AI 客户端。请按 docs/INSTALL.md 合并配置，或直接使用 CLI。' }

