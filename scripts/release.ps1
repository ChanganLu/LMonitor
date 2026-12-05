param(
    [string]$Version = '0.9.1',
    [string]$Runtime = 'win-x64',
    [string]$AgentMode = 'trimmed'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $release = Join-Path $root 'artifacts/release'
    if (Test-Path $release) { Remove-Item $release -Recurse -Force }
    $single = Join-Path $release 'single-file'
    $framework = Join-Path $release 'framework-dependent'
    $folder = Join-Path $release 'self-contained-folder'
    New-Item -ItemType Directory -Force $single, $framework, $folder, $release | Out-Null

    & (Join-Path $PSScriptRoot 'build-agent.ps1') -Mode $AgentMode
    if ($LASTEXITCODE -ne 0) { throw 'Agent build failed' }

    $project = 'src/Monitor.Cli/Monitor.Cli.csproj'
    $common = @('publish', $project, '-c', 'Release', '-r', $Runtime,
        "-p:Version=$Version", '-p:DebugType=none', '-p:DebugSymbols=false')

    Write-Host 'Publishing self-contained single-file exe ...'
    dotnet @common --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $single
    if ($LASTEXITCODE -ne 0) { throw 'self-contained publish failed' }

    Write-Host 'Publishing framework-dependent single-file exe ...'
    dotnet @common --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $framework
    if ($LASTEXITCODE -ne 0) { throw 'framework-dependent publish failed' }

    Write-Host 'Publishing self-contained folder ...'
    dotnet @common --self-contained true -p:PublishSingleFile=false -o $folder
    if ($LASTEXITCODE -ne 0) { throw 'folder publish failed' }

    $docs = @('README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md')
    foreach ($doc in $docs) {
        $src = Join-Path $root $doc
        if (Test-Path $src) {
            Copy-Item $src $single -Force
            Copy-Item $src $framework -Force
            Copy-Item $src $folder -Force
        }
    }
    New-Item -ItemType Directory -Force (Join-Path $single 'samples'), (Join-Path $framework 'samples'), (Join-Path $folder 'samples') | Out-Null
    Copy-Item 'samples/*.json' (Join-Path $single 'samples') -Force
    Copy-Item 'samples/*.json' (Join-Path $framework 'samples') -Force
    Copy-Item 'samples/*.json' (Join-Path $folder 'samples') -Force

    @"
LMonitor $Version — Windows x64 framework-dependent build

Requirements:
  .NET 8 Desktop Runtime (x64)
  https://dotnet.microsoft.com/download/dotnet/8.0/runtime/desktop

Run Monitor.exe. For a no-runtime install, use the self-contained build.
"@ | Set-Content (Join-Path $framework 'RUNTIME-REQUIREMENTS.txt') -Encoding UTF8

    $singleExe = Join-Path $single 'Monitor.exe'
    if (-not (Test-Path $singleExe)) { throw "missing $singleExe" }
    $rawExe = Join-Path $release "LMonitor-$Version-win-x64.exe"
    Copy-Item $singleExe $rawExe -Force

    $zipNames = @(
        @{ Stage = $framework; Name = "LMonitor-$Version-win-x64-framework-dependent.zip" },
        @{ Stage = $folder; Name = "LMonitor-$Version-win-x64-folder.zip" }
    )
    foreach ($entry in $zipNames) {
        $dest = Join-Path $release $entry.Name
        if (Test-Path $dest) { Remove-Item $dest -Force }
        Compress-Archive -Path (Join-Path $entry.Stage '*') -DestinationPath $dest -CompressionLevel Optimal
        Write-Host "created $dest"
    }

    $checksums = @()
    foreach ($path in @($rawExe) + ($zipNames | ForEach-Object { Join-Path $release $_.Name })) {
        $hash = Get-FileHash $path -Algorithm SHA256
        $checksums += "$($hash.Hash.ToLowerInvariant())  $(Split-Path -Leaf $path)"
    }
    $checksums | Set-Content (Join-Path $release 'SHA256SUMS.txt') -Encoding ASCII
    Write-Host "release assets:"
    Get-ChildItem $release -File | Select-Object Name, @{n = 'MiB'; e = { [math]::Round($_.Length / 1MB, 1) } }
} finally {
    Pop-Location
}
