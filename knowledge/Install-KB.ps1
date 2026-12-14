#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [string]$HomeDir=(Join-Path $env:LOCALAPPDATA 'AutoShopKnowledge'),
    [string]$Python='python.exe',
    [switch]$UseExistingPython,
    [switch]$RegisterCodex
)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$src=(Get-Item -LiteralPath $Source).FullName
$base=[IO.Path]::GetFullPath($HomeDir)
if ($base.StartsWith($src.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase) -or $base -eq $src) { throw '索引目录必须位于资料目录外。' }
$runtime=Join-Path $base '1.2.0-rc.1'
$db=Join-Path $base 'data'
$py=(Get-Command $Python -ErrorAction Stop).Source
& $py -c 'import sys; assert sys.version_info >= (3,11)'
if($LASTEXITCODE){ throw '需要 Python 3.11 或更新版本。' }
if((Get-ChildItem -LiteralPath $src -File -Filter *.chm -Recurse | Select-Object -First 1) -and !(Get-Command 7z.exe -ErrorAction SilentlyContinue) -and !(Test-Path "$env:ProgramFiles\7-Zip\7z.exe")) { throw '检测到 CHM，请先安装 7-Zip。' }
if(!(Test-Path -LiteralPath $runtime)){New-Item -ItemType Directory -Path $runtime | Out-Null}
if(!$UseExistingPython){
    $venv=Join-Path $base 'venv'
    if(!(Test-Path "$venv\Scripts\python.exe")){
        & $py -m venv $venv
        if($LASTEXITCODE){throw '无法建立虚拟环境。'}
    }
    $py=Join-Path $venv 'Scripts\python.exe'
    & $py -m pip install --only-binary=:all: 'pypdfium2==5.8.0'
    if($LASTEXITCODE){throw 'PDFium 安装失败。'}
}
foreach($file in 'extract.py','build.py','server.py','catalog.json'){
    $from=Join-Path $PSScriptRoot $file
    $to=Join-Path $runtime $file
    if(Test-Path -LiteralPath $to) {
        if((Get-FileHash -LiteralPath $to).Hash -ne (Get-FileHash -LiteralPath $from).Hash){ throw "安装位置已有不同版本，请另选 HomeDir：$to" }
    } else {Copy-Item -LiteralPath $from -Destination $to}
}
& $py -X utf8 "$runtime\build.py" $src $db
if($LASTEXITCODE){throw '建库未完成，未注册客户端。'}
$server=Join-Path $runtime 'server.py'
& $py -X utf8 $server $db kb_status
if($LASTEXITCODE){throw '自检失败。'}
$config=@{mcpServers=@{'inovance-knowledge'=@{command=$py;args=@('-X','utf8',$server,$db)}}}
$fragment=Join-Path $base 'knowledge.mcp.json'
[IO.File]::WriteAllText($fragment,($config | ConvertTo-Json -Depth 6),(New-Object Text.UTF8Encoding($false)))
Write-Host "本地配置片段 $fragment"
if($RegisterCodex){
    $cli=Get-Command codex -ErrorAction Stop
    $ErrorActionPreference='Continue'
    $msg=& $cli mcp get inovance-knowledge 2>&1
    $ErrorActionPreference='Stop'
    if(!$LASTEXITCODE){Write-Host '同名服务已存在，保留原配置。请核对路径。';return}
    if(($msg -join ' ') -notmatch 'No MCP server named'){throw '无法确认现有配置，请手动合并。'}
    & $cli mcp add inovance-knowledge -- $py -X utf8 $server $db
    if($LASTEXITCODE){throw '注册失败，可使用配置片段。'}
}
