#requires -Version 7.4
# Run after build.ps1. These test executables never enter the desktop agent.
[CmdletBinding()]
param([Parameter(Mandatory)] [string]$WorkDirectory)
$ErrorActionPreference='Stop'
$root = [IO.Path]::GetFullPath($WorkDirectory)
if (Test-Path -LiteralPath $root) { throw "Use a new test directory." }
$src = Join-Path $root 'fixture'
$null = New-Item -ItemType Directory -Path $src
Copy-Item "$PSScriptRoot/Agent/*.cs","$PSScriptRoot/Agent/Agent.csproj","$PSScriptRoot/tests/ReleaseFixture.cs" -Destination $src
# Eliminate the desktop entry point from the disposable copy as a second guard.
$program = Join-Path $src 'Program.cs'
$code = [IO.File]::ReadAllText($program)
if (!$code.Contains('static int Main(string[] args)')) { throw 'Unexpected entry point.' }
[IO.File]::WriteAllText($program, $code.Replace('static int Main(string[] args)', 'static int UnusedDesktopMain(string[] args)'))
$agent = 'Spaceman-Agent.exe'
$names = @('LICENSE','windows.md','spaceman.exe','spaceman.dll',$agent)
$rsa = [Security.Cryptography.RSA]::Create(3072)
try {
    $key = [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo())
    foreach ($version in @('old','next')) {
        $dir = Join-Path $root $version
        dotnet publish "$src/Agent.csproj" -c Release -r win-x64 --self-contained true -o $dir -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:StartupObject=Spaceman.ReleaseFixture "-p:SpacemanReleaseVersion=$version" "-p:SpacemanReleaseKey=$key" -p:SpacemanReleaseChannel=stable "-p:SpacemanReleaseFeed=https://updates.invalid/release/spaceman/"
        if ($LASTEXITCODE) { throw 'Could not build the private test executable.' }
        Copy-Item "$PSScriptRoot/target/release/spaceman.dll" -Destination $dir
        Copy-Item "$PSScriptRoot/target/release/spaceman-cli.exe" -Destination "$dir/spaceman.exe"
        Set-Content "$dir/LICENSE","$dir/windows.md" -Value "fixture $version"
        $statement = "spaceman/desktop/windows-x64`nstable`n$version`n"
        foreach($file in $names) {
            $hash = (Get-FileHash -LiteralPath (Join-Path $dir $file) -Algorithm SHA256).Hash.ToLowerInvariant()
            $statement += "$file $hash`n"
        }
        $sig = $rsa.SignData([Text.Encoding]::UTF8.GetBytes($statement), [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pss)
        [IO.File]::WriteAllBytes((Join-Path $dir 'release.sig'), $sig)
    }
} finally { $rsa.Dispose() }
$package = Join-Path $root 'update.zip'
$zip = [IO.Compression.ZipFile]::Open($package,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in $names + 'release.sig') {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,"$root/next/$file","Spaceman-Windows-x64/$file",[IO.Compression.CompressionLevel]::Fastest)
    }
} finally { $zip.Dispose() }
if ((Get-FileHash "$root/old/$agent").Hash -eq (Get-FileHash "$root/next/$agent").Hash) { throw "Release identities must differ." }
$proc = Start-Process -FilePath "$root/old/$agent" -ArgumentList @('--exercise',('"'+$package+'"'),'next') -WindowStyle Hidden -PassThru
if (!$proc.WaitForExit(40000) -or $proc.ExitCode -ne 0) { throw "Test update failed ($($proc.ExitCode)). See $root/old." }
for($i=0; $i -lt 120 -and !(Test-Path "$root/old/launched.txt"); $i++){
    if (Test-Path "$root/old/.spaceman-update-*/helper-result.txt") { throw "Helper failed. Check the update staging folder." }
    Start-Sleep -Milliseconds 250
}
if ((Get-Content "$root/old/launched.txt" -Raw) -cne 'next') { throw "Updated process did not confirm restart." }
foreach ($file in $names + 'release.sig') {
    if ((Get-FileHash "$root/old/$file").Hash -ne (Get-FileHash "$root/next/$file").Hash) { throw "Updated $file differs." }
}
if (Get-ChildItem -Path "$root/old/.spaceman-update-*" -Directory) { throw 'Staging directory was not removed.' }
$receipt = Get-Content "$root/old/.spaceman-installed.json" -Raw | ConvertFrom-Json
if ($receipt.sha256 -ne (Get-FileHash $package).Hash -or $receipt.agent -ne (Get-FileHash "$root/next/$agent").Hash) {throw 'Receipt mismatch.'}
Write-Output 'PASS Private signed two-process handoff, file replacement, release probe, restart, receipt and cleanup.'
