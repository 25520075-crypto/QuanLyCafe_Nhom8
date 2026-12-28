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
        $found = & $vswhere -latest -prerelease -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" 2>$null | Select-Object -First 1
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

function New-ClientConfig([string]$TemplatePath, [string]$TargetPath) {
    # Giữ các binding redirect do MSBuild tạo, chỉ thay cấu hình theo môi trường.
    $config = [xml]::new()
    $config.Load((Join-Path $ClientOut "QuanLyCafe_Nhom8.exe.config"))
    $template = [xml]::new()
    $template.Load($TemplatePath)
    $defaults = $template.SelectSingleNode("/configuration/appSettings")
    if (-not $defaults) { throw "Thiếu appSettings trong $TemplatePath" }

    $settings = $config.ImportNode($defaults, $true)
    if (Test-Path -LiteralPath $TargetPath -PathType Leaf) {
        $existing = [xml]::new()
        $existing.Load($TargetPath)
        $saved = $existing.SelectSingleNode("/configuration/appSettings")
        if ($saved) {
            $settings = $config.ImportNode($saved, $true)
            $keys = @($saved.SelectNodes("add") | ForEach-Object { $_.GetAttribute("key") })
            foreach ($entry in $defaults.SelectNodes("add")) {
                if ($keys -notcontains $entry.GetAttribute("key")) {
                    [void]$settings.AppendChild($config.ImportNode($entry, $true))
                }
            }
        }
    }
    [void]$config.DocumentElement.ReplaceChild($settings, $config.SelectSingleNode("/configuration/appSettings"))
    return $config
}

$mb = Find-MsBuild
Write-Host "[BUILD] Sử dụng: $($mb.Tool) $($mb.Args -join ' ')" -ForegroundColor Cyan

# Dự án dùng packages.config và HintPath tương đối đến thư mục packages ở gốc repo.
$buildArgs = @() + $mb.Args + @(
    $ClientProj, "/restore", "/p:RestorePackagesConfig=true", "/p:RestoreRepositoryPath=$RepoRoot\packages",
    "/t:Build", "/p:Configuration=$Configuration", "/p:Platform=AnyCPU", "/v:minimal"
)
& $mb.Tool @buildArgs
if ($LASTEXITCODE -ne 0) {
    throw "Build QuanLyCafe_Nhom8 ($Configuration) thất bại với mã lỗi $LASTEXITCODE."
}

# Kiểm tra cả DLL phụ thuộc của QR offline, không chép DLL cũ còn sót trong bin.
$project = [xml]::new()
$project.Load($ClientProj)
$names = @("QuanLyCafe_Nhom8.exe", "Protocol.dll") + @(
    $project.GetElementsByTagName("HintPath") | ForEach-Object { [IO.Path]::GetFileName($_.InnerText) }
)
foreach ($name in $names + "QuanLyCafe_Nhom8.exe.config") {
    if (-not (Test-Path -LiteralPath (Join-Path $ClientOut $name) -PathType Leaf)) {
        throw "Không tìm thấy $name trong $ClientOut"
    }
}

$binaries = $names | ForEach-Object { Get-Item -LiteralPath (Join-Path $ClientOut $_) }
$targets = @(
    @{ Directory = $AzureDir; Profile = "azure" }
    @{ Directory = $LanDir; Profile = "lan" }
)

# Kiểm tra cả hai cấu hình trước khi ghi đè bất kỳ bản phát hành nào.
foreach ($target in $targets) {
    $dir = $target.Directory
    $target.ConfigPath = Join-Path $dir "QuanLyCafe_Nhom8.exe.config"
    $paths = @($DistRoot, $dir, $target.ConfigPath) + @($binaries | ForEach-Object { Join-Path $dir $_.Name })
    foreach ($path in $paths) {
        if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Đường dẫn đóng gói là liên kết. Hãy kiểm tra $path"
        }
    }
    $sample = Join-Path $RepoRoot "QuanLyCafe_Nhom8\App.config.$($target.Profile).example"
    $target.Config = New-ClientConfig -TemplatePath $sample -TargetPath $target.ConfigPath
}
foreach ($target in $targets) {
    New-Item -ItemType Directory -Path $target.Directory -Force | Out-Null
    Copy-Item -LiteralPath $binaries.FullName -Destination $target.Directory -Force
    $target.Config.Save($target.ConfigPath)
}

Write-Host ""
Write-Host "[OK] Đã đóng gói 2 bản CafeClient ($Configuration)" -ForegroundColor Green
Write-Host "  - Azure VM  $AzureDir"
Write-Host "  - LAN       $LanDir"
Write-Host "Máy client cần .NET Framework 4.8, không cần cài SQL Server."
Write-Host "Kiểm tra cấu hình kết nối trong từng tệp QuanLyCafe_Nhom8.exe.config trước khi chạy." -ForegroundColor Yellow
Write-Host "Nếu dùng chứng chỉ tự ký, hãy điền TlsCertThumbprint."
