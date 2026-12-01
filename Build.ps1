[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The 64-bit .NET Framework C# compiler was not found. Build on Windows 11 x64.'
}

$source = Join-Path $PSScriptRoot 'src'
$dist = Join-Path $PSScriptRoot 'dist'
$exe = Join-Path $dist 'ScreenStats.exe'
$manifest = Join-Path $source 'ScreenStats.manifest'
$icon = Join-Path $PSScriptRoot 'assets\ScreenStats.ico'
$readme = Join-Path $PSScriptRoot 'README.md'
$sources = Get-ChildItem -LiteralPath $source -Filter '*.cs' -File | Sort-Object Name | Select-Object -ExpandProperty FullName
$references = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll' | ForEach-Object {
    '/reference:' + (Join-Path $framework $_)
}

New-Item -ItemType Directory -Path $dist -Force | Out-Null
& $compiler /nologo /noconfig /target:winexe /platform:x64 /langversion:5 /optimize+ /warnaserror+ `
    "/out:$exe" "/win32manifest:$manifest" "/win32icon:$icon" @references @sources
if ($LASTEXITCODE -ne 0) {
    throw "C# compiler exited with code $LASTEXITCODE."
}

$version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
$zipName = "ScreenStats-v$version-win-x64.zip"
$zip = Join-Path $dist $zipName
Compress-Archive -LiteralPath $exe, $readme -DestinationPath $zip -Force
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$zip.sha256" -Value "$hash  $zipName" -Encoding Ascii

Write-Host "Built $exe"
Write-Host "Packed $zip"
