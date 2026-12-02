param(
    [ValidateSet('trimmed', 'selfcontained', 'aot')]
    [string]$Mode = 'trimmed',
    [string]$Output = 'artifacts/agent/linux-x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $project = 'src/Monitor.Agent/Monitor.Agent.csproj'
    $common = @('publish', $project, '-c', 'Release', '-r', 'linux-x64')
    switch ($Mode) {
        'aot' {
            # 注意：Windows 上 cross-OS NativeAOT 不被支持（Cross-OS native compilation is not supported）。
            # 需要在 Linux 构建机执行：dotnet publish ... -p:PublishAot=true
            Write-Host 'Publishing NativeAOT (requires Linux build host) ...'
            dotnet @common -p:PublishAot=true -p:StripSymbols=true -p:DebugType=none -o $Output
            if ($LASTEXITCODE -ne 0) {
                throw 'AOT 发布失败：请在 Linux 构建机执行（Windows 不支持 cross-OS NativeAOT）。可改用 -Mode trimmed。'
            }
        }
        'selfcontained' {
            Write-Host 'Publishing self-contained single-file agent ...'
            dotnet @common -p:PublishSingleFile=true -p:SelfContained=true -p:PublishTrimmed=false -p:DebugType=none -o $Output
            if ($LASTEXITCODE -ne 0) { throw 'Agent 发布失败' }
        }
        default {
            Write-Host 'Publishing trimmed self-contained single-file agent ...'
            dotnet @common -p:PublishSingleFile=true -p:SelfContained=true -p:PublishTrimmed=true -p:TrimMode=partial -p:DebugType=none -o $Output
            if ($LASTEXITCODE -ne 0) { throw 'Agent 发布失败' }
        }
    }

    $binary = Join-Path $Output 'monitor-agent'
    if (-not (Test-Path $binary)) { throw "找不到 Agent 二进制: $binary" }
    $size = [math]::Round((Get-Item $binary).Length / 1MB, 1)
    Write-Host "Agent 已生成: $binary ($size MiB)"
} finally {
    Pop-Location
}
