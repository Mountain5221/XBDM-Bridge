# Requires PowerShell 7, Git and Gitleaks 8 on PATH. Runs locally and uploads nothing.
# Checks staged changes by default. Use -History to check every commit in the clone.
[CmdletBinding()]
param([switch]$History)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (-not (Get-Command gitleaks -CommandType Application -ErrorAction Ignore)) {
    throw 'Gitleaks is not on PATH. Install it from https://github.com/gitleaks/gitleaks/releases, then try again.'
}
$leaksFound = 3
Push-Location (Join-Path $PSScriptRoot '..')
try {
    # Findings are redacted, so the output does not repeat the secret.
    $common = @('--config', '.gitleaks.toml', '--redact', '--verbose', '--no-banner', '--exit-code', $leaksFound)
    if ($History) { & gitleaks git @common --log-opts=--all . }
    else { & gitleaks git @common --pre-commit --staged . }
    if ($LASTEXITCODE -eq $leaksFound) {
        throw 'Possible secret found. Remove it before committing. If it was already pushed, revoke or replace it first.'
    }
    if ($LASTEXITCODE -ne 0) { throw "Gitleaks could not finish (exit code $LASTEXITCODE)." }
    Write-Host 'No secrets found.'
}
finally { Pop-Location }
