# Requires PowerShell 7 and the .NET 10 SDK.
# Publishes the Windows desktop and CLI together or the Linux CLI alone.
# Runs no tests: use validate.ps1 first. Creates no tag, release or upload.
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'linux-x64')]
    [string]$Runtime = 'win-x64',
    [string]$Output,
    [switch]$Zip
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

function Copy-RuntimeNotices {
    param([string]$Folder)
    # Review this floor against the current .NET servicing release before shipping.
    $minimum = [version]'10.0.16'
    $packs = @{ 'Microsoft.NETCore.App' = @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT') }
    if ($Runtime -eq 'win-x64') { $packs['Microsoft.WindowsDesktop.App'] = @('LICENSE') }
    $selected = $null
    foreach ($project in $projects) {
        $config = Get-Content -Raw -LiteralPath (Join-Path $Folder "$project.runtimeconfig.json") | ConvertFrom-Json
        $frameworks = @($config.runtimeOptions.includedFrameworks)
        $expected = @('Microsoft.NETCore.App')
        if ($project -eq 'XbdmBridge.App') { $expected += 'Microsoft.WindowsDesktop.App' }
        if (Compare-Object $expected @($frameworks.name)) { throw "Unexpected bundled frameworks for $project." }
        foreach ($framework in $frameworks) {
            $v = $framework.version
            if ($v -notmatch '^10\.0\.\d+$' -or [version]$v -lt $minimum) {
                throw "$project bundles $($framework.name) $v. Use a serviced .NET 10 SDK targeting at least $minimum."
            }
            if ($selected -and $selected -ne $v) { throw "Mixed runtime versions $selected and $v in shared output." }
            $selected = $v
            Write-Host "$project bundles $($framework.name) $v"
        }
    }

    # Follow NuGet's restore locations, including custom package caches.
    $assets = Get-Content -Raw -LiteralPath "src/$($projects[0])/obj/project.assets.json" | ConvertFrom-Json -AsHashtable
    foreach ($name in $packs.Keys) {
        $id = "$name.Runtime.$runtime".ToLowerInvariant()
        $pack = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $id $selected } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
        if (!$pack) { throw "Cannot find restored pack $id $selected." }
        $dest = Join-Path $Folder 'licenses' $name
        [IO.Directory]::CreateDirectory($dest) | Out-Null
        $files = @($packs[$name])
        if ($files -notcontains 'THIRD-PARTY-NOTICES.TXT' -and (Test-Path -LiteralPath (Join-Path $pack 'THIRD-PARTY-NOTICES.TXT'))) {
            $files += 'THIRD-PARTY-NOTICES.TXT'
        }
        foreach ($file in $files) {
            $source = Join-Path $pack $file
            if (!(Get-Item -LiteralPath $source).Length) { throw "Empty $file in $id $selected." }
            Copy-Item -LiteralPath $source -Destination $dest
        }
    }
}

# Fails when a Markdown file in the folder links to a relative file that is not in the folder.
# Web links (scheme:) and same-page anchors (#) are not checked.
function Test-PackageLinks {
    param([string]$Folder)
    $broken = foreach ($file in Get-ChildItem -LiteralPath $Folder -Filter '*.md' -File) {
        foreach ($match in [regex]::Matches((Get-Content -Raw -LiteralPath $file.FullName), '\]\(([^)\s]+)\)')) {
            $target = $match.Groups[1].Value
            if ($target -match '^[a-zA-Z][a-zA-Z0-9+.-]*:' -or $target.StartsWith('#')) { continue }
            $path = $target.Split('#')[0]
            if (-not (Test-Path -LiteralPath (Join-Path $Folder $path))) { "$($file.Name) -> $target" }
        }
    }
    if ($broken) { throw "Release documentation has links to files not in the package:`n$($broken -join "`n")" }
}

$repository = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$linux = $Runtime -eq 'linux-x64'
if ($linux -and (!$IsLinux -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64')) {
    throw 'Publish linux-x64 on Linux x64 to verify the executable.'
}
if ($linux -and $Zip) { throw 'Linux packages use tar.gz. Omit -Zip.' }
[string[]]$projects = if ($linux) { 'XbdmBridge.Cli' } else { 'XbdmBridge.App', 'XbdmBridge.Cli' }
$cli = if ($linux) { 'XbdmBridge.Cli' } else { 'XbdmBridge.Cli.exe' }
$readme = if ($linux) { 'LINUX_README.md' } else { 'RELEASE_README.md' }
$version = ([xml](Get-Content -Raw (Join-Path $repository 'Directory.Build.props'))).Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($version)) { throw 'Directory.Build.props has no Version.' }

$name = "XbdmBridge-$version-$runtime"
if ([string]::IsNullOrWhiteSpace($Output)) {
    $Output = Join-Path $repository "artifacts/publish/$name"
}
$Output = [System.IO.Path]::GetFullPath($Output)
$archive = if ($linux) { "$Output.tar.gz" } else { "$Output.zip" }
if (Test-Path -LiteralPath $Output) { throw "Output folder already exists: $Output. Remove it or pass -Output." }
if (($linux -or $Zip) -and (Test-Path -LiteralPath $archive)) { throw "Archive already exists: $archive. Remove it or pass -Output." }

Push-Location $repository
try {
    $common = @('-c', 'Release', '-r', $runtime, '--self-contained', 'true', '-p:PublishReadyToRun=false',
        '-p:DebugType=None', '-p:DebugSymbols=false', '-p:CopyOutputSymbolsToPublishDirectory=false', '-o', $Output)
    foreach ($project in $projects) {
        Invoke-Checked dotnet (@('publish', "src/$project/$project.csproj") + $common)
    }
    Copy-RuntimeNotices $Output
    Copy-Item -LiteralPath (Join-Path $repository 'LICENSE') -Destination (Join-Path $Output 'LICENSE.txt')
    # Release documentation: a README for downloaded copies plus the user guides, flat beside the programs.
    Copy-Item -LiteralPath (Join-Path $repository "docs/$readme") -Destination (Join-Path $Output 'README.md')
    foreach ($guide in 'GETTING_STARTED.md', 'TRANSPORT.md', 'PRIVACY.md', 'PROTOCOL_EVIDENCE.md') {
        Copy-Item -LiteralPath (Join-Path $repository "docs/$guide") -Destination (Join-Path $Output $guide)
    }
    if (Get-ChildItem -LiteralPath $Output -Recurse -File -Filter '*.pdb') {
        throw 'Unexpected debug symbols in package.'
    }
    Test-PackageLinks $Output

    if (!$linux -and !(Test-Path -LiteralPath (Join-Path $Output 'XbdmBridge.App.exe'))) {
        throw 'Publish did not produce XbdmBridge.App.exe.'
    }
    $reported = & (Join-Path $Output $cli) --version
    if ($LASTEXITCODE -ne 0 -or ($reported -join "`n") -notmatch "^$([regex]::Escape($version))") {
        throw "Published CLI reported '$reported', expected $version."
    }

    if ($linux) {
        Invoke-Checked tar @('-czf', $archive, '-C', (Split-Path -Parent $Output), '--', (Split-Path -Leaf $Output))
        Write-Host "Archive: $archive"
    } elseif ($Zip) {
        Compress-Archive -Path (Join-Path $Output '*') -DestinationPath $archive
        Write-Host "Zip: $archive"
    }
    Write-Host "Published XBDM Bridge $version to $Output"
    if ($linux) { Write-Host 'Run ./XbdmBridge.Cli recordings to see the active research root.' }
    else { Write-Host 'Default storage: %LOCALAPPDATA%\XbdmBridge. Settings can switch to Portable or a Custom folder.' }
}
finally {
    Pop-Location
}
