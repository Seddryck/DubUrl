param(
    [Parameter(Mandatory)][string] $CoreVersion,
    [Parameter(Mandatory)][string] $ProviderVersion
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$feed = Join-Path $root 'artifacts/consumer-feed'
$patterns = (@('DubUrl', 'DubUrl.Core', 'DubUrl.Parser', 'DubUrl.Querying', 'DubUrl.MicroOrm', 'DubUrl.Extensions', 'DubUrl.Adbc', 'DubUrl.BulkCopy', 'DubUrl.Provider.*', 'DubUrl.Authentication.*') | ForEach-Object { "<package pattern='$_'/>" }) -join ''
if (Test-Path "$feed/DubUrl.QueryModel.*.nupkg") { $patterns += '<package pattern="DubUrl.QueryModel" />' }
$escaped = [Security.SecurityElement]::Escape($feed)
$config = Join-Path $root 'NuGet.Config'
"<configuration><packageSources><clear/><add key='candidate' value='$escaped'/><add key='nuget.org' value='https://api.nuget.org/v3/index.json'/></packageSources><packageSourceMapping><packageSource key='candidate'>$patterns</packageSource><packageSource key='nuget.org'><package pattern='*'/></packageSource></packageSourceMapping></configuration>" | Set-Content $config
foreach ($id in @('DubUrl.Core', 'DubUrl.BulkCopy')) {
    if (!(Test-Path (Join-Path $feed "$id.$CoreVersion.nupkg"))) { throw "Missing $id candidate." }
}
if (!(Test-Path (Join-Path $feed "DubUrl.Provider.DuckDb.$ProviderVersion.nupkg"))) { throw 'Missing provider candidate.' }
"NUGET_PACKAGES=$(Join-Path $env:RUNNER_TEMP 'consumer-test-packages')" >> $env:GITHUB_ENV
"DubUrlBulkCopyVersion=$CoreVersion" >> $env:GITHUB_ENV
"DubUrlProviderVersion=$ProviderVersion" >> $env:GITHUB_ENV

"QA_CONSUMER_VERSION=$CoreVersion" >> $env:GITHUB_ENV
