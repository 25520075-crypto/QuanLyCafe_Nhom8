# Run from PowerShell with Visual Studio / Build Tools and restored project packages.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$csc = & $vswhere -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Roslyn\csc.exe' | Select-Object -First 1
if (!$csc) { throw 'Visual Studio Roslyn compiler not found.' }

$sources = @(
    (Join-Path $root 'Protocol\Models.cs')
    (Join-Path $root 'QuanLyCafe_Nhom8\Services\OfflineOutboxService.cs')
    (Join-Path $root 'tests\OfflineOutboxTests.cs')
)
$bin = Join-Path ([IO.Path]::GetTempPath()) ('CafeOfflineTests-' + [guid]::NewGuid().ToString('N'))
$exe = Join-Path $bin 'OfflineOutboxTests.exe'
$json = Join-Path $bin 'Newtonsoft.Json.dll'
New-Item -ItemType Directory -Path $bin | Out-Null
try {
    Copy-Item -LiteralPath (Join-Path $root 'packages\Newtonsoft.Json.13.0.4\lib\net45\Newtonsoft.Json.dll') -Destination $json
    & $csc /nologo /codepage:65001 "/out:$exe" "/reference:$json" @sources
    if ($LASTEXITCODE) { throw 'Test compilation failed.' }
    & $exe
    if ($LASTEXITCODE) { throw 'Offline tests failed.' }
}
finally {
    foreach ($file in @($exe, $json)) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
    Remove-Item -LiteralPath $bin
}
