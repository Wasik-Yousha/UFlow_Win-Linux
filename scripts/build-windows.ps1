# Build + test + publish UFlow on a Windows machine.
# Requires: .NET SDK 8 (https://dotnet.microsoft.com/download/dotnet/8.0)
# Output:   handoff\app\UFlow.exe (self-contained win-x64)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot\..

Write-Host "== restore ==" -ForegroundColor Cyan
dotnet restore UFlow.sln

Write-Host "== build ==" -ForegroundColor Cyan
dotnet build UFlow.sln -c Release --no-restore

Write-Host "== tests ==" -ForegroundColor Cyan
dotnet test tests/UFlow.Tests/UFlow.Tests.csproj -c Release --no-build

Write-Host "== publish ==" -ForegroundColor Cyan
dotnet publish src/UFlow/UFlow.csproj -c Release -r win-x64 `
    --self-contained true -o handoff/app

Write-Host "== entry-point check ==" -ForegroundColor Cyan
# Resolves every P/Invoke against the real user32/kernel32. A typo'd export
# name (CallNextHookExW, v0.3.2) otherwise only surfaces once per keystroke on
# a user's desktop.
$check = & handoff\app\UFlow.exe --self-check 2>&1 | Out-String
Write-Host $check
if ($check -notmatch 'PASS\s+all Win32 entry points resolve') {
    throw "Win32 entry point check did not pass - do not ship this build."
}

Write-Host ""
Write-Host "Done. Run:" -ForegroundColor Green
Write-Host "  handoff\app\UFlow.exe            (agent)"
Write-Host "  handoff\app\UFlow.exe --self-check   (diagnostics)"
