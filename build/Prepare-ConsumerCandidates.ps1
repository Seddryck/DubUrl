[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $CoreVersion,
    [Parameter(Mandatory)][string] $ProviderVersion,
    [Parameter(Mandatory)][string] $BulkCopyRoot,
    [Parameter(Mandatory)][string] $ProviderRoot
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$feed = Join-Path $root 'artifacts/consumer-feed'
$packageIds = & "$PSScriptRoot/Pack-CoreCandidate.ps1" -CoreVersion $CoreVersion -Feed $feed
if ($env:QUERY_MODEL_FEED) {
    Copy-Item "$env:QUERY_MODEL_FEED/DubUrl.QueryModel.*.nupkg" -Destination $feed
    $packageIds += 'DubUrl.QueryModel'
}
$config = Join-Path $root 'artifacts/consumer-feed/NuGet.Config'
$patterns = (@($packageIds) + 'DubUrl.BulkCopy' | ForEach-Object { "<package pattern='$_'/>" }) -join ''
$escaped = [Security.SecurityElement]::Escape($feed)
"<configuration><packageSources><clear/><add key='candidate' value='$escaped'/><add key='nuget.org' value='https://api.nuget.org/v3/index.json'/></packageSources><packageSourceMapping><packageSource key='candidate'>$patterns</packageSource><packageSource key='nuget.org'><package pattern='*'/></packageSource></packageSourceMapping></configuration>" | Set-Content $config
$env:NUGET_PACKAGES = Join-Path $env:RUNNER_TEMP 'consumer-candidate-packages'
$env:RestoreConfigFile = $config
$env:DubUrlVersion = $CoreVersion
$env:DubUrlBulkCopyVersion = $CoreVersion
dotnet pack (Join-Path $BulkCopyRoot 'DubUrl.BulkCopy/DubUrl.BulkCopy.csproj') -c Release "-p:Version=$CoreVersion" -p:ContinuousIntegrationBuild=true -o $feed --nologo
if ($LASTEXITCODE) { throw 'BulkCopy candidate pack failed.' }
$providerFeed = Join-Path $root 'artifacts/provider-candidate-feed'
& (Join-Path $ProviderRoot 'build/Pack-Providers.ps1') -Version $ProviderVersion -OutputDirectory $providerFeed
Get-ChildItem $providerFeed -Filter '*.nupkg' | Copy-Item -Destination $feed
Write-Host "Core: $(git -C $root rev-parse HEAD); BulkCopy: $(git -C $BulkCopyRoot rev-parse HEAD); Providers: $(git -C $ProviderRoot rev-parse HEAD); Core and BulkCopy version: $CoreVersion; provider version: $ProviderVersion"
