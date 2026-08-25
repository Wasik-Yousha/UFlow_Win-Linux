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

Write-Host ""
Write-Host "Done. Run:" -ForegroundColor Green
Write-Host "  handoff\app\UFlow.exe            (agent)"
Write-Host "  handoff\app\UFlow.exe --self-check   (diagnostics)"
