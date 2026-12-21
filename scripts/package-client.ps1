param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$ClientProj = Join-Path $RepoRoot "QuanLyCafe_Nhom8\QuanLyCafe_Nhom8.csproj"
$ClientOut = Join-Path $RepoRoot "QuanLyCafe_Nhom8\bin\$Configuration"
$DistRoot = Join-Path $RepoRoot "dist"
$AzureDir = Join-Path $DistRoot "CafeClient_Azure"
$LanDir = Join-Path $DistRoot "CafeClient_LAN"

function Find-MsBuild {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $found = & $vswhere -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" 2>$null | Select-Object -First 1
        if ($found -and (Test-Path $found)) { return @{ Tool = $found; Args = @() } }
    }
    if (Get-Command dotnet -ErrorAction SilentlyContinue) {
        return @{ Tool = "dotnet"; Args = @("msbuild") }
    }
    $fxMsBuild = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
    if (Test-Path $fxMsBuild) {
        return @{ Tool = $fxMsBuild; Args = @() }
    }
    throw "Không tìm thấy MSBuild (Visual Studio Build Tools hoặc dotnet SDK). Vui lòng mở Developer PowerShell hoặc build trực tiếp trong Visual Studio."
}

$mb = Find-MsBuild
Write-Host "[BUILD] Sử dụng: $($mb.Tool) $($mb.Args -join ' ')" -ForegroundColor Cyan

$buildArgs = @() + $mb.Args + @($ClientProj, "/t:Build", "/p:Configuration=$Configuration", "/p:Platform=AnyCPU", "/v:minimal")
& $mb.Tool @buildArgs
if ($LASTEXITCODE -ne 0) {
    throw "Build QuanLyCafe_Nhom8 ($Configuration) thất bại với mã lỗi $LASTEXITCODE."
}

if (-not (Test-Path (Join-Path $ClientOut "QuanLyCafe_Nhom8.exe"))) {
    throw "Không tìm thấy file output tại $ClientOut\QuanLyCafe_Nhom8.exe"
}

foreach ($dir in @($AzureDir, $LanDir)) {
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    Copy-Item -Path (Join-Path $ClientOut "*") -Destination $dir -Recurse -Force
    Get-ChildItem -Path $dir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
}

Copy-Item -Path (Join-Path $RepoRoot "QuanLyCafe_Nhom8\App.config.azure.example") -Destination (Join-Path $AzureDir "QuanLyCafe_Nhom8.exe.config") -Force
Copy-Item -Path (Join-Path $RepoRoot "QuanLyCafe_Nhom8\App.config.lan.example") -Destination (Join-Path $LanDir "QuanLyCafe_Nhom8.exe.config") -Force

Write-Host ""
Write-Host "[OK] Đã đóng gói 2 bản CafeClient ($Configuration):" -ForegroundColor Green
Write-Host "  - Azure VM (20.6.131.22:9000, TLS): $AzureDir"
Write-Host "  - LAN (UDP Discovery 9001, TLS)   : $LanDir"
Write-Host ""
Write-Host "LƯU Ý TRƯỚC KHI CHẠY DEMO:" -ForegroundColor Yellow
Write-Host "  1. Điền giá trị TlsCertThumbprint trong QuanLyCafe_Nhom8.exe.config nếu dùng chứng chỉ self-signed."
Write-Host "  2. Nếu test tạm chế độ plaintext, đổi UseTls sang 'false' khớp với CAFE_TLS_ENABLED=false ở Server."
Write-Host "  3. Xem checklist 5 ảnh thật cần chụp tại DOCS_TASK46_SCREENSHOTS.md."
