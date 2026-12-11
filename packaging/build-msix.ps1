# Builds the Microsoft Store package (MSIX) from an already published Fototeka.exe.
#   powershell -NoProfile -ExecutionPolicy Bypass -File packaging\build-msix.ps1 -Exe dist\1.0.0\Fototeka.exe -Version 1.0.0 -OutDir dist\1.0.0
# The package is unsigned: Partner Center signs Store submissions. Local test: Developer Mode on, then
#   Add-AppxPackage -Register <OutDir>\msix-layout\AppxManifest.xml   (run with -KeepLayout)
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$OutDir,
    [switch]$KeepLayout
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

# --- makeappx.exe from the Microsoft.Windows.SDK.BuildTools NuGet package (no Windows SDK install needed)
dotnet restore (Join-Path $PSScriptRoot 'Packaging.csproj') | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Restoring Microsoft.Windows.SDK.BuildTools failed' }
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$makeappx = Get-ChildItem (Join-Path $nuget 'microsoft.windows.sdk.buildtools') -Recurse -Filter makeappx.exe |
    Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $makeappx) { throw 'makeappx.exe not found in the BuildTools package' }

# --- identity (Partner Center -> Product identity)
$identity = Get-Content (Join-Path $PSScriptRoot 'store-identity.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($identity.IdentityName -like '*PLACEHOLDER*') {
    Write-Warning 'store-identity.json still has placeholder values: this package is for local tests only, not for the Store.'
}

# --- layout: exe, license texts, images, manifest
$layout = Join-Path $OutDir 'msix-layout'
if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }   # temporary folder of this build only
New-Item -ItemType Directory -Force (Join-Path $layout 'Assets') | Out-Null
Copy-Item $Exe (Join-Path $layout 'Fototeka.exe')
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $layout 'LICENSE.txt')
Copy-Item (Join-Path $root 'PRIVACY.md') (Join-Path $layout 'PRIVACY.md')
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') (Join-Path $layout 'THIRD-PARTY-NOTICES.md')

$py = (Get-Command py -ErrorAction Stop).Source
# needs Pillow (pip install pillow, or a folder with it in PYTHONPATH)
& $py (Join-Path $root 'tools\make_store_art.py') msix (Join-Path $layout 'Assets') | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'make_store_art.py failed' }

$manifest = Get-Content (Join-Path $PSScriptRoot 'AppxManifest.template.xml') -Raw -Encoding UTF8
$manifest = $manifest.Replace('{{IdentityName}}', $identity.IdentityName).
    Replace('{{Publisher}}', [System.Security.SecurityElement]::Escape($identity.Publisher)).
    Replace('{{PublisherDisplayName}}', [System.Security.SecurityElement]::Escape($identity.PublisherDisplayName)).
    Replace('{{Version}}', "$Version.0")
[System.IO.File]::WriteAllText((Join-Path $layout 'AppxManifest.xml'), $manifest, (New-Object System.Text.UTF8Encoding $false))

# --- pack
$msix = Join-Path $OutDir "KindtoolsFototeka-$Version.msix"
& $makeappx.FullName pack /o /d $layout /p $msix | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makeappx failed ($LASTEXITCODE)" }
if (-not $KeepLayout) { Remove-Item $layout -Recurse -Force }
$msix
