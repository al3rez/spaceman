[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'),
    [string]$ReleaseKey = '', [string]$ReleaseFeed = '',
    [string]$ReleaseVersion = '', [string]$ReleaseChannel = ''
)
$ErrorActionPreference = 'Stop'
$destination = [IO.Path]::GetFullPath($OutputDirectory)
$oldFlags = $env:RUSTFLAGS
$oldTarget = $env:CARGO_TARGET_DIR
Push-Location $PSScriptRoot
try {
    $env:RUSTFLAGS = '-C target-feature=+crt-static'
    $env:CARGO_TARGET_DIR = Join-Path $PSScriptRoot 'target'
    cargo test --locked
    if ($LASTEXITCODE) { throw 'Rust tests failed' }
    cargo build --locked --release
    if ($LASTEXITCODE) { throw 'Rust build failed' }
    $stamp = @("-p:SpacemanReleaseKey=$ReleaseKey", "-p:SpacemanReleaseFeed=$ReleaseFeed",
        "-p:SpacemanReleaseChannel=$ReleaseChannel", "-p:SpacemanReleaseVersion=$ReleaseVersion")
    dotnet publish Agent/Agent.csproj -c Release -r win-x64 --self-contained true -o $destination -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None @stamp
    if ($LASTEXITCODE) { throw 'Agent publish failed' }
    Copy-Item -LiteralPath 'target/release/spaceman-cli.exe' -Destination (Join-Path $destination 'spaceman.exe')
    Copy-Item -LiteralPath 'target/release/spaceman.dll','../LICENSE','../docs/windows.md' -Destination $destination
    $checks = Join-Path $PSScriptRoot 'checks'
    New-Item -ItemType Directory -Force -Path $checks | Out-Null
    $report = Join-Path $checks "windows-$([guid]::NewGuid()).txt"
    $p = Start-Process -FilePath (Join-Path $destination 'Spaceman-Agent.exe') -ArgumentList @('--self-test', ('"'+$report+'"')) -WindowStyle Hidden -PassThru
    # The opt-in browser checks also start another private Chrome window for handoff.
    $timeout = if ($env:SPACEMAN_TEST_CHROME -eq '1') { 90000 } else { 60000 }
    if (!$p.WaitForExit($timeout)) { throw 'Windows checks timed out' }
    Get-Content -LiteralPath $report
    if ($p.ExitCode) { throw 'Windows checks failed' }
    Write-Output "Portable build in $destination"
} finally {
    $env:RUSTFLAGS = $oldFlags
    $env:CARGO_TARGET_DIR = $oldTarget
    Pop-Location
}
