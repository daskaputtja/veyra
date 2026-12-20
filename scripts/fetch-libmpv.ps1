<#
.SYNOPSIS
  Downloads libmpv (libmpv-2.dll) from the shinchiro/mpv-winbuild-cmake GitHub releases into
  src/Veyra.App/native, where the app build picks it up.
.NOTES
  Needs the GitHub CLI (gh) and 7-Zip, both present on GitHub's Windows runners.
#>
param(
    [string]$Destination = (Join-Path $PSScriptRoot '..\src\Veyra.App\native'),
    [ValidateSet('x86_64', 'aarch64')][string]$Arch = 'x86_64'
)
$ErrorActionPreference = 'Stop'
$repo = 'shinchiro/mpv-winbuild-cmake'
$assets = gh release view --repo $repo --json assets,tagName | ConvertFrom-Json
$asset = $assets.assets | Where-Object { $_.name -match "^mpv-dev-$Arch-\d{8}-git-[0-9a-f]+\.7z$" } | Select-Object -First 1
if (-not $asset) { throw "No mpv-dev-$Arch asset found in $repo release $($assets.tagName)." }
Write-Host "libmpv: $($asset.name) from release $($assets.tagName)"
$work = Join-Path ([IO.Path]::GetTempPath()) ("libmpv-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $work | Out-Null
gh release download $assets.tagName --repo $repo --pattern $asset.name --dir $work
7z x (Join-Path $work $asset.name) "-o$work\x" -y | Out-Null
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$dll = Get-ChildItem -Path "$work\x" -Recurse -Filter 'libmpv-2.dll' | Select-Object -First 1
if (-not $dll) { throw 'libmpv-2.dll not found in the archive.' }
Copy-Item $dll.FullName (Join-Path $Destination 'libmpv-2.dll') -Force
"$($asset.name)" | Set-Content (Join-Path $Destination 'libmpv.version.txt')
Write-Host "libmpv-2.dll -> $Destination"
