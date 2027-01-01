# Run after validate.ps1 on the target platform. Stage only the verified archive, checksum and notes.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('win-x64', 'linux-x64')]
    [string]$Runtime,
    [Parameter(Mandatory)]
    [string]$Output
)

$ErrorActionPreference = 'Stop'
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw "Release output already exists: $Output" }
$root = Join-Path $PSScriptRoot '..'
$version = ([xml](Get-Content -Raw (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a release version in Directory.Build.props.' }
$notes = Join-Path $root 'docs/RELEASE_NOTES.md'
$heading = Get-Content -LiteralPath $notes -TotalCount 1
if ($heading -cne "## What's new in XBDM Bridge $version") {
    throw "Update docs/RELEASE_NOTES.md for $version before packaging."
}

$windows = $Runtime -eq 'win-x64'
$name = "XbdmBridge-$version-$Runtime"
$originalDataHome = $env:XDG_DATA_HOME
$work = [IO.Directory]::CreateTempSubdirectory('xbdmbridge-release-')
try {
    $folder = Join-Path $work.FullName $name
    & "$PSScriptRoot/publish.ps1" -Runtime $Runtime -Output $folder -Zip:$windows
    $extract = Join-Path $work.FullName 'extracted'
    if ($windows) {
        $archive = "$folder.zip"
        Expand-Archive -LiteralPath $archive -DestinationPath $extract
        $package = $extract
        $cli = Join-Path $package 'XbdmBridge.Cli.exe'
        if (!(Test-Path -LiteralPath (Join-Path $package 'XbdmBridge.App.exe') -PathType Leaf)) {
            throw 'The Windows ZIP is missing the desktop app.'
        }
    } else {
        $archive = "$folder.tar.gz"
        [IO.Directory]::CreateDirectory($extract) | Out-Null
        & tar -xzf $archive -C $extract
        if ($LASTEXITCODE -ne 0) { throw 'Could not extract the Linux archive.' }
        $package = Join-Path $extract $name
        $cli = Join-Path $package 'XbdmBridge.Cli'
        if (Test-Path -LiteralPath (Join-Path $package 'XbdmBridge.App.dll')) {
            throw 'Unexpected desktop app in the Linux package.'
        }
    }

    foreach ($file in 'LICENSE.txt', 'licenses/Microsoft.NETCore.App/LICENSE.TXT',
        'licenses/Microsoft.NETCore.App/THIRD-PARTY-NOTICES.TXT') {
        if (!(Get-Item -LiteralPath (Join-Path $package $file)).Length) { throw "Empty package file: $file" }
    }
    $reported = & $cli --version
    if ($LASTEXITCODE -ne 0 -or ($reported -split '\+')[0] -cne $version) {
        throw "Extracted CLI reported '$reported', expected $version."
    }
    & $cli --help | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Extracted CLI help failed.' }
    if (!$windows) {
        $env:XDG_DATA_HOME = Join-Path $work.FullName 'practice'
        & $cli practice
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath "$env:XDG_DATA_HOME/XbdmBridge/sessions-local")) {
            throw 'The Linux CLI did not create a practice recording in its default data folder.'
        }
    }

    [IO.Directory]::CreateDirectory($Output) | Out-Null
    $asset = Join-Path $Output (Split-Path -Leaf $archive)
    Copy-Item -LiteralPath $archive -Destination $asset
    $hash = (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$asset.sha256" -Encoding ascii -Value "$hash  $(Split-Path -Leaf $asset)"
    Copy-Item -LiteralPath $notes -Destination $Output
    Write-Host "Verified $name and staged the release files in $Output"
}
finally {
    $env:XDG_DATA_HOME = $originalDataHome
    $work.Delete($true)
}
