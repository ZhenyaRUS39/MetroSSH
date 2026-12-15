$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
New-Item .local,web/vendor -ItemType Directory -Force | Out-Null
function Get-TerminalPackage($Name,$Version,$Integrity) {
    $file = ".local/$Name-$Version.tgz"
    if (!(Test-Path $file)) {
        curl.exe -fsSL --retry 3 "https://registry.npmjs.org/@xterm/$Name/-/$Name-$Version.tgz" -o $file
        if ($LASTEXITCODE) {throw "Download failed: $Name"}
    }
    $sha = [Security.Cryptography.SHA512]::Create()
    try { $hash = [Convert]::ToBase64String($sha.ComputeHash([IO.File]::ReadAllBytes((Resolve-Path $file).Path))) }
    finally { $sha.Dispose() }
    if ($hash -ne $Integrity) { throw "Invalid checksum: $Name" }
    $dir = ".local/$Name"
    New-Item $dir -ItemType Directory -Force | Out-Null
    tar.exe -xf $file -C $dir
    if ($LASTEXITCODE) {throw "Cannot unpack $file"}
    Copy-Item "$dir/package/lib/$Name.js" web/vendor
    Copy-Item "$dir/package/LICENSE" "web/vendor/LICENSE-$Name.txt"
    if ($Name -eq 'xterm') {Copy-Item "$dir/package/css/xterm.css" web/vendor}
}
Get-TerminalPackage 'xterm' '6.0.0' 'TQwDdQGtwwDt+2cgKDLn0IRaSxYu1tSUjgKarSDkUM0ZNiSRXFpjxEsvc/Zgc5kq5omJ+V0a8/kIM2WD3sMOYg=='
Get-TerminalPackage 'addon-fit' '0.11.0' 'jYcgT6xtVYhnhgxh3QgYDnnNMYTcf8ElbxxFzX0IZo+vabQqSPAjC3c1wJrKB5E19VwQei89QCiZZP86DCPF7g=='
