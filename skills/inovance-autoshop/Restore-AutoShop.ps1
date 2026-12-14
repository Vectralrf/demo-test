[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BackupPath,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference = 'Stop'
$source = (Get-Item -LiteralPath $BackupPath).FullName
if (Test-Path -LiteralPath $Destination) { throw 'Choose a new destination. Existing files will not be replaced.' }
$archive = @(Get-ChildItem -LiteralPath $source -File -Filter '*.hcpp')
$zip = Join-Path $source 'workspace.zip'
if ($archive.Count -gt 1 -or ($archive.Count -eq 0 -and !(Test-Path -LiteralPath $zip))) { throw 'Invalid AutoShop backup.' }
$target = (New-Item -ItemType Directory -Path $Destination).FullName
if ($archive.Count -eq 1) {
    $saved = Join-Path $target $archive[0].Name
    Copy-Item -LiteralPath $archive[0].FullName -Destination $saved
    if ((Get-FileHash -LiteralPath $saved).Hash -ne (Get-FileHash -LiteralPath $archive[0].FullName).Hash) { throw 'Archive restore verification failed.' }
}
if (Test-Path -LiteralPath $zip) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory($zip, (Join-Path $target 'workspace'))
}
Get-ChildItem -LiteralPath $target
