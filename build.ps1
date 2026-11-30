$ErrorActionPreference = 'Stop'

$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$output = Join-Path $PSScriptRoot 'dist'
$executable = Join-Path $output 'N-Presence.exe'
New-Item -ItemType Directory -Force -Path $output | Out-Null

& $compiler /nologo /target:winexe /optimize+ /platform:anycpu `
    "/out:$executable" `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.Web.Extensions.dll `
    (Join-Path $PSScriptRoot 'NPresence.cs')

if ($LASTEXITCODE -ne 0) { throw "C# compiler failed with exit code $LASTEXITCODE" }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'config.json') -Destination (Join-Path $output 'config.json') -Force
Write-Host "Built $output\N-Presence.exe"
