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
New-Item -ItemType Directory -Force $feed | Out-Null
$projects = [ordered]@{
    'DubUrl.Parser' = 'DubUrl.Parser'
    'DubUrl.Core' = 'DubUrl.Core'
    'DubUrl.Querying' = 'DubUrl.Querying'
    'DubUrl.MicroOrm' = 'DubUrl.MicroOrm'
    'DubUrl' = 'DubUrl.Compatibility'
    'DubUrl.Extensions' = 'DubUrl.Extensions'
    'DubUrl.Adbc' = 'DubUrl.Adbc'
}
foreach ($entry in $projects.GetEnumerator()) {
    $project = Join-Path $root "$($entry.Value)/$($entry.Value).csproj"
    dotnet pack $project -c Release "-p:Version=$CoreVersion" -p:ContinuousIntegrationBuild=true -o $feed --nologo
    if ($LASTEXITCODE -or !(Test-Path (Join-Path $feed "$($entry.Key).$CoreVersion.nupkg"))) {
        throw "Packing $($entry.Key) failed."
    }
}
$config = Join-Path $root 'artifacts/consumer-feed/NuGet.Config'
$patterns = (@($projects.Keys) + 'DubUrl.BulkCopy' | ForEach-Object { "<package pattern='$_'/>" }) -join ''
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
