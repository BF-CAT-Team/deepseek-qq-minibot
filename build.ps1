# 一键构建 / 测试 / 发布

param(
    [switch]$Test,
    [switch]$Publish
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

Write-Host '== 构建 ==' -ForegroundColor Cyan
dotnet build ChatBot.slnx -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if ($Test) {
    Write-Host '== 测试 ==' -ForegroundColor Cyan
    dotnet run --project tests/Bot.Tests -c Release --no-build
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if ($Publish) {
    Write-Host '== 发布：完整自包含版 ==' -ForegroundColor Cyan
    dotnet publish src/Bot.App -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -o publish --nologo -v q
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    # 精简版是框架依赖单文件：目标机器需已安装 .NET 10 Desktop Runtime 与 ASP.NET Core Runtime。
    # 先发到临时目录，再改名放进 publish，和完整版共用同一份 publish\data。
    Write-Host '== 发布：精简框架依赖版 ==' -ForegroundColor Cyan
    $liteStage = Join-Path $root 'obj\publish-lite'
    if (Test-Path $liteStage) { Remove-Item -LiteralPath $liteStage -Recurse -Force }
    dotnet publish src/Bot.App -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None `
        -o $liteStage --nologo -v q
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $liteExe = Join-Path $root 'publish\Bot.App-lite.exe'
    Copy-Item -LiteralPath (Join-Path $liteStage 'Bot.App.exe') -Destination $liteExe -Force
    Remove-Item -LiteralPath $liteStage -Recurse -Force

    # 不含 OCR 的精简框架依赖版：单独项目（NO_OCR）编译，不引用 Windows SDK WinRT 投影，体积最小。
    Write-Host '== 发布：精简版（不含 OCR）==' -ForegroundColor Cyan
    $noOcrStage = Join-Path $root 'obj\publish-lite-noocr'
    if (Test-Path $noOcrStage) { Remove-Item -LiteralPath $noOcrStage -Recurse -Force }
    dotnet publish src/Bot.App.NoOcr -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None `
        -o $noOcrStage --nologo -v q
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $noOcrExe = Join-Path $root 'publish\Bot.App-lite-noocr.exe'
    Copy-Item -LiteralPath (Join-Path $noOcrStage 'Bot.App.exe') -Destination $noOcrExe -Force
    Remove-Item -LiteralPath $noOcrStage -Recurse -Force

    Get-ChildItem publish -Filter *.pdb | Remove-Item -Force
    $exe = Join-Path $root 'publish\Bot.App.exe'
    Write-Host ("完整自包含版：{0}（{1:N1} MB）" -f $exe, ((Get-Item $exe).Length / 1MB)) -ForegroundColor Green
    Write-Host ("精简框架依赖版：{0}（{1:N1} MB，需要 .NET 10 Desktop + ASP.NET Core Runtime）" -f $liteExe, ((Get-Item $liteExe).Length / 1MB)) -ForegroundColor Green
    Write-Host ("精简无 OCR 版：{0}（{1:N1} MB，需要 .NET 10 Desktop + ASP.NET Core Runtime，不含 Windows OCR）" -f $noOcrExe, ((Get-Item $noOcrExe).Length / 1MB)) -ForegroundColor Green
}
