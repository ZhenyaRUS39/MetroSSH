param([switch]$Offline)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_NOLOGO = '1'
$dotnet = 'dotnet.exe'
if (Test-Path .local/dotnet/dotnet.exe) {
    $env:DOTNET_ROOT = (Resolve-Path .local/dotnet).Path
    $dotnet = "$env:DOTNET_ROOT/dotnet.exe"
}
& ./prepare.ps1
if (!$Offline) {
    & $dotnet restore -r win-x64 -p:PublishSingleFile=true -p:SelfContained=true --locked-mode
    if ($LASTEXITCODE) {throw 'Restore failed'}
}
& $dotnet publish --no-restore -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DesktopSmoke=false -o dist
if ($LASTEXITCODE) {throw 'Publish failed'}
$packages = $(if ($env:NUGET_PACKAGES) {$env:NUGET_PACKAGES} else {"$env:USERPROFILE/.nuget/packages"})
$runtime = (Get-Content packages.lock.json -Raw | ConvertFrom-Json).dependencies.'net10.0-windows7.0'.'Microsoft.NET.ILLink.Tasks'.resolved
$licenses = @(
    'SSH.NET-LICENSE.txt',
    'web/vendor/LICENSE-xterm.txt',
    'web/vendor/LICENSE-addon-fit.txt',
    "$packages/bouncycastle.cryptography/2.7.0/LICENSE.md",
    "$packages/microsoft.web.webview2/1.0.3650.58/LICENSE.txt",
    "$packages/microsoft.web.webview2/1.0.3650.58/NOTICE.txt",
    "$packages/microsoft.netcore.app.runtime.win-x64/$runtime/LICENSE.TXT",
    "$packages/microsoft.netcore.app.runtime.win-x64/$runtime/THIRD-PARTY-NOTICES.TXT",
    "$packages/microsoft.windowsdesktop.app.runtime.win-x64/$runtime/LICENSE",
    "$packages/microsoft.extensions.dependencyinjection.abstractions/8.0.2/LICENSE.TXT",
    "$packages/microsoft.extensions.logging.abstractions/8.0.3/LICENSE.TXT"
)
$lines = foreach ($license in $licenses) {
    '--------- ' + $license.Replace("$packages/",'') + ' ---------'
    Get-Content -LiteralPath $license -Raw -Encoding utf8
}
Set-Content -LiteralPath dist/NOTICE.txt -Value $lines -Encoding utf8
Copy-Item README.md dist/README.md -Force
Compress-Archive -LiteralPath dist/MetroSSH.exe,dist/README.md,dist/NOTICE.txt -DestinationPath dist/MetroSSH-win-x64.zip -Force
Get-FileHash dist/MetroSSH.exe,dist/MetroSSH-win-x64.zip -Algorithm SHA256 | Format-List
