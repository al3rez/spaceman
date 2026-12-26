#requires -Version 7.4
# Offline packaging only. The caller supplies the publisher's RSA provider.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [Security.Cryptography.RSA] $SigningKey,
    [Parameter(Mandatory)] [ValidatePattern('\A[A-Za-z0-9_+-][A-Za-z0-9_.+-]{0,127}\z')] [string] $Version,
    [Parameter(Mandatory)] [ValidateSet('stable','dev')] [string] $Channel,
    [Parameter(Mandatory)] [string] $Feed,
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [ValidateRange(1,9007199254740991)] [long] $Sequence = 1,
    [ValidateRange(0,100)] [int] $Rollout = 100
)
$ErrorActionPreference = 'Stop'
if ($Feed -cnotmatch '\Ahttps://[a-z0-9.-]+/release/spaceman/\z' -or ([uri]$Feed).AbsoluteUri -cne $Feed) {throw 'Invalid publisher feed'}
if ($SigningKey.KeySize -lt 3072) { throw 'The publisher key must be at least 3072 bits.' }
$key = [Convert]::ToBase64String($SigningKey.ExportSubjectPublicKeyInfo())
$Channel = $Channel.ToLowerInvariant()
$out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $out) { throw 'Use a fresh staging folder.' }
$dist = Join-Path $out 'Spaceman-Windows-x64'
$null = New-Item -ItemType Directory -Path $out
& (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $dist -ReleaseKey $key -ReleaseFeed $Feed -ReleaseVersion $Version -ReleaseChannel $Channel
$agent = Join-Path $dist 'Spaceman-Agent.exe'
$probe = Start-Process -FilePath $agent -ArgumentList @('--check-release',$Channel,$Version,$Feed,$key) -WindowStyle Hidden -PassThru
if (!$probe.WaitForExit(30000) -or $probe.ExitCode -ne 0) { throw 'Missing or mismatched release metadata.' }
$files = @('LICENSE','windows.md','spaceman.exe','spaceman.dll','Spaceman-Agent.exe')
$statement = "spaceman/desktop/windows-x64`n$Channel`n$Version`n"
foreach ($file in $files) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $dist $file) -Algorithm SHA256).Hash.ToLowerInvariant()
    $statement += "$file $hash`n"
}
$signature = $SigningKey.SignData([Text.Encoding]::UTF8.GetBytes($statement), [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pss)
$folder = Join-Path $out 'files'
$null = New-Item -ItemType Directory -Path $folder
$temp = Join-Path $out 'archive.zip'
$zip = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in $files) {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $dist $file), "Spaceman-Windows-x64/$file")
    }
    $entry = $zip.CreateEntry('Spaceman-Windows-x64/release.sig').Open()
    try { $entry.Write($signature,0,$signature.Length) } finally { $entry.Dispose() }
} finally { $zip.Dispose() }
$digest = (Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item -LiteralPath $temp).Length
if ($size -gt 256MB) { throw 'Package exceeds the release size limit.' }
$archive = Join-Path $folder "$digest.zip"
Move-Item -LiteralPath $temp -Destination $archive
$verify = Start-Process -FilePath $agent -ArgumentList @('--verify-release', $Channel, $Version, $digest, $size, ('"' + $archive + '"')) -WindowStyle Hidden -PassThru
if (!$verify.WaitForExit(30000) -or $verify.ExitCode -ne 0) { throw 'Packaged release verification failed.' }
$desktop = Join-Path $out 'desktop'
$null = New-Item -ItemType Directory -Path $desktop
@{
    schema=1; app='spaceman'; artifact='desktop'; channel=$Channel; sequence=$Sequence
    published_at=[DateTimeOffset]::UtcNow.ToString('o')
    release=@{
        version=$Version; rollout_percent=$Rollout; distributions=@(@{kind='direct'})
        targets=@{'windows-x64'=@{url="../files/$digest.zip";size=$size;sha256=$digest}}
    }
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $desktop "$Channel.json") -Encoding utf8NoBOM
Write-Output "Verified $Channel package prepared in $out. No files were published."
