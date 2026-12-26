# Run in PowerShell 7. No server, database or WinForms session required.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Add-Type -Path @(
    (Join-Path $root 'Protocol/Models.cs')
    (Join-Path $root 'QuanLyCafe_Nhom8/Services/PosBillRules.cs')
    (Join-Path $root 'tests/PosBillRulesTests.cs')
)
[PosBillRulesTests]::Run()
