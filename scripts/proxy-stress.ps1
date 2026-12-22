# Run only the loopback proxy workload. No real console or external address is used.
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
Push-Location (Join-Path $PSScriptRoot '..')
try {
    & dotnet test tests/XbdmBridge.Tests/XbdmBridge.Tests.csproj -c $Configuration --filter 'Category=ProxyStress' --logger 'console;verbosity=detailed'
    if ($LASTEXITCODE -ne 0) { throw "Proxy stress tests failed with exit code $LASTEXITCODE." }
}
finally { Pop-Location }
