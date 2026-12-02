param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [string]$AgentMode = 'trimmed'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    & (Join-Path $PSScriptRoot 'build-agent.ps1') -Mode $AgentMode
    if ($LASTEXITCODE -ne 0) { throw 'Agent 构建失败' }

    Write-Host 'Publishing Monitor.exe (WPF, self-contained single file) ...'
    dotnet publish src/Monitor.Cli/Monitor.Cli.csproj -c $Configuration -r $Runtime --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
        -o dist
    if ($LASTEXITCODE -ne 0) { throw 'Monitor.exe 发布失败' }

    $exe = Join-Path $root 'dist/Monitor.exe'
    if (-not (Test-Path $exe)) { throw "找不到输出: $exe" }
    $size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
    Write-Host "打包完成: $exe ($size MiB)"
} finally {
    Pop-Location
}
