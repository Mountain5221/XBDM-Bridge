# Requires PowerShell 7 and the .NET 10 SDK.
# Publishes the desktop app and CLI as one self-contained Windows x64 folder.
# Runs no tests: use validate.ps1 first. Creates no tag, release or upload.
[CmdletBinding()]
param(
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
    $packs = @{
        'Microsoft.NETCore.App' = @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')
        'Microsoft.WindowsDesktop.App' = @('LICENSE')
    }
    $selected = $null
    foreach ($project in 'XbdmBridge.App', 'XbdmBridge.Cli') {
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
    $assets = Get-Content -Raw -LiteralPath 'src/XbdmBridge.App/obj/project.assets.json' | ConvertFrom-Json -AsHashtable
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
$runtime = 'win-x64'
$version = ([xml](Get-Content -Raw (Join-Path $repository 'Directory.Build.props'))).Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($version)) { throw 'Directory.Build.props has no Version.' }

$name = "XbdmBridge-$version-$runtime"
if ([string]::IsNullOrWhiteSpace($Output)) {
    $Output = Join-Path $repository "artifacts/publish/$name"
}
$Output = [System.IO.Path]::GetFullPath($Output)
$zipPath = "$Output.zip"
if (Test-Path -LiteralPath $Output) { throw "Output folder already exists: $Output. Remove it or pass -Output." }
if ($Zip -and (Test-Path -LiteralPath $zipPath)) { throw "Zip already exists: $zipPath. Remove it or pass -Output." }

Push-Location $repository
try {
    $common = @('-c', 'Release', '-r', $runtime, '--self-contained', 'true', '-p:PublishReadyToRun=false',
        '-p:DebugType=None', '-p:DebugSymbols=false', '-p:CopyOutputSymbolsToPublishDirectory=false', '-o', $Output)
    Invoke-Checked dotnet (@('publish', 'src/XbdmBridge.App/XbdmBridge.App.csproj') + $common)
    Invoke-Checked dotnet (@('publish', 'src/XbdmBridge.Cli/XbdmBridge.Cli.csproj') + $common)
    Copy-RuntimeNotices $Output
    Copy-Item -LiteralPath (Join-Path $repository 'LICENSE') -Destination (Join-Path $Output 'LICENSE.txt')
    # Release documentation: a README for downloaded copies plus the user guides, flat beside the programs.
    Copy-Item -LiteralPath (Join-Path $repository 'docs/RELEASE_README.md') -Destination (Join-Path $Output 'README.md')
    foreach ($guide in 'GETTING_STARTED.md', 'TRANSPORT.md', 'PRIVACY.md') {
        Copy-Item -LiteralPath (Join-Path $repository "docs/$guide") -Destination (Join-Path $Output $guide)
    }
    if (Get-ChildItem -LiteralPath $Output -Recurse -File -Filter '*.pdb') {
        throw 'Unexpected debug symbols in package.'
    }
    Test-PackageLinks $Output

    foreach ($exe in 'XbdmBridge.App.exe', 'XbdmBridge.Cli.exe') {
        if (-not (Test-Path -LiteralPath (Join-Path $Output $exe))) { throw "Publish did not produce $exe." }
    }
    $reported = & (Join-Path $Output 'XbdmBridge.Cli.exe') --version
    if ($LASTEXITCODE -ne 0 -or ($reported -join "`n") -notmatch "^$([regex]::Escape($version))") {
        throw "Published CLI reported '$reported', expected $version."
    }

    if ($Zip) {
        Compress-Archive -Path (Join-Path $Output '*') -DestinationPath $zipPath
        Write-Host "Zip: $zipPath"
    }
    Write-Host "Published XBDM Bridge $version to $Output"
    Write-Host 'Default storage: inside this checkout the app uses the checkout folder; copied elsewhere it uses %LOCALAPPDATA%\XbdmBridge. Settings can switch to Portable or a Custom folder.'
}
finally {
    Pop-Location
}
