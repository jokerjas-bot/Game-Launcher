<#
Baut die fertigen Dateien in den Ordner "release":
  GameLauncher-Setup-<Version>.exe      Installer
  GameLauncher-<Version>-portabel.exe   einzelne EXE ohne Installation
Beide enthalten .NET. Gebraucht werden das .NET-8-SDK und Inno Setup 6.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'src\GameLauncher.App'
$release = Join-Path $root 'release'
$build = Join-Path $root 'artifacts\release'
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Encoding UTF8)).Project.PropertyGroup.Version

$iscc = @("$env:LOCALAPPDATA\Programs", ${env:ProgramFiles(x86)}, $env:ProgramFiles) |
    ForEach-Object { Join-Path $_ 'Inno Setup 6\ISCC.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 fehlt. Installieren mit: winget install JRSoftware.InnoSetup' }

function Invoke-Tool([string]$Tool, [string[]]$Arguments) {
    & $Tool $Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Tool ist fehlgeschlagen (Code $LASTEXITCODE)" }
}

# Reste älterer Läufe sollen nicht im Installer landen.
foreach ($folder in $build, $release) {
    if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
}
New-Item -ItemType Directory $release | Out-Null

Invoke-Tool 'dotnet' @('test', (Join-Path $root 'GameLauncher.sln'), '--nologo', '-v', 'quiet')

$common = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '--nologo', '-v', 'quiet',
    '-p:DebugType=none', '-p:DebugSymbols=false', '-p:PublishReadyToRun=true')
Invoke-Tool 'dotnet' ($common + @('-o', "$build\setup"))
Invoke-Tool 'dotnet' ($common + @('-o', "$build\portabel", '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true'))

Invoke-Tool $iscc @('/Qp', "/DAppVersion=$version", "/DSourceDir=$build\setup", "/DOutputDir=$release",
    (Join-Path $root 'installer\GameLauncher.iss'))
Copy-Item "$build\portabel\GameLauncher.exe" "$release\GameLauncher-$version-portabel.exe"

Get-ChildItem $release | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
