# Requires PowerShell 7 and the .NET 10 SDK.
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
function Invoke-Checked {
    param([string]$Executable, [string[]]$Arguments)
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Executable exited with code $LASTEXITCODE"
    }
}

Push-Location (Join-Path $PSScriptRoot '..')
try {
    Invoke-Checked dotnet @('--info')
    $target = if ($IsLinux) { 'tests/XbdmBridge.Tests/XbdmBridge.Tests.csproj' } else { 'XbdmBridge.slnx' }
    Invoke-Checked dotnet @('restore', $target)
    Invoke-Checked dotnet @('build', $target, '-c', $Configuration, '--no-restore')
    Invoke-Checked dotnet @('test', $target, '-c', $Configuration, '--no-build', '--no-restore')
    $cli = Join-Path $PWD "src/XbdmBridge.Cli/bin/$Configuration/net10.0/XbdmBridge.Cli.dll"
    $help = & dotnet $cli --help
    if ($LASTEXITCODE -ne 0 -or ($help -join "`n") -notmatch 'capture --target IPV4') {
        throw 'CLI help smoke test failed.'
    }
    $expectedVersion = ([xml](Get-Content -Raw 'Directory.Build.props')).Project.PropertyGroup.Version
    if ([string]::IsNullOrWhiteSpace($expectedVersion)) { throw 'Directory.Build.props has no Version.' }
    $version = & dotnet $cli --version
    if ($LASTEXITCODE -ne 0 -or ($version -join "`n") -notmatch "^$([regex]::Escape($expectedVersion))") {
        throw 'CLI version smoke test failed.'
    }
    & dotnet $cli serve --port 0
    if ($LASTEXITCODE -ne 1) { throw 'Retired CLI serve must fail with exit code 1.' }
    & dotnet $cli --unexpected
    if ($LASTEXITCODE -ne 1) { throw 'CLI unknown argument must fail with exit code 1.' }

    $samples = @(
        'references-local/sample.dll',
        'captures-local/session.pcap',
        'sessions-local/session.json',
        'profiles-local/example.json',
        'data/research.sqlite',
        'sample.z01',
        'recording.jsonl',
        'archive.json',
        'exports/session.json',
        'capture-address.txt',
        'save-file-copies.txt',
        'error-logs/error-example.txt',
        'sample.xex',
        'src/XbdmBridge.Core/bin/sample.dll',
        'tests/XbdmBridge.Tests/obj/sample.json',
        'cpukey.txt',
        'signing.pfx',
        'signing.snk',
        'private.pem',
        'server.key',
        'id_rsa',
        'nand.img',
        'crash.mdmp',
        'default.xbe',
        'sdk.lib',
        'capture.cap',
        'capture.etl',
        'capture.har',
        'debug.log',
        'msbuild.binlog',
        'exports/.xbdmbridge-sample.tmp'
    )
    foreach ($sample in $samples) {
        & git check-ignore --quiet --no-index -- $sample
        if ($LASTEXITCODE -ne 0) { throw "Expected ignored path: $sample" }
    }
    $hidden = @(& git ls-files --cached --ignored --exclude-standard)
    if ($LASTEXITCODE -ne 0) { throw 'Could not check tracked files against the ignore rules.' }
    if ($hidden) { throw "Ignore rules match tracked files:`n$($hidden -join "`n")" }
    Write-Host 'Build, tests, CLI smoke checks and ignore checks passed.'
}
finally {
    Pop-Location
}
