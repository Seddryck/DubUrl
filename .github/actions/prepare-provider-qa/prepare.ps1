$ErrorActionPreference = 'Stop'
$workspace = $env:GITHUB_WORKSPACE
if ([string]::IsNullOrWhiteSpace($workspace)) { throw 'GITHUB_WORKSPACE is required.' }

$feed = Join-Path $workspace 'artifacts/core-candidate-feed'
$tempRoot = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$packages = Join-Path $tempRoot ('dqa-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
$coreRoot = Join-Path $workspace '.qa-core'
$version = $env:QA_CORE_VERSION
$requiredPackages = @('DubUrl', 'DubUrl.Core', 'DubUrl.Querying', 'DubUrl.MicroOrm', 'DubUrl.Parser')
$candidatePackages = $requiredPackages + @('DubUrl.OleDb', 'DubUrl.Adomd', 'DubUrl.Extensions', 'DubUrl.BulkCopy', 'DubUrl.Adbc')
& (Join-Path $coreRoot '.github/scripts/Validate-ReleaseArtifacts.ps1') -Version $version -NuGetDirectory $feed
foreach ($id in @('DubUrl.Adomd', 'DubUrl.OleDb', 'DubUrl.BulkCopy')) {
    $package = Join-Path $workspace "artifacts/extension-candidate-feed/$id.$version.nupkg"
    if (!(Test-Path -LiteralPath $package)) { throw "Missing extracted candidate package: $id" }
    Copy-Item -LiteralPath $package -Destination $feed
}

# Exact package ID mappings take precedence over wildcard mappings.
if (Test-Path "$workspace/artifacts/query-model-feed/DubUrl.QueryModel.*.nupkg") {
    Copy-Item "$workspace/artifacts/query-model-feed/DubUrl.QueryModel.*.nupkg" -Destination $feed
}
$candidateMapping = ($candidatePackages | ForEach-Object { '      <package pattern="{0}" />' -f $_ }) -join [Environment]::NewLine
if (Test-Path "$feed/DubUrl.QueryModel.*.nupkg") { $candidateMapping += '<package pattern="DubUrl.QueryModel" />' }
$schemaMapping = '<packageSource key="schema"><package pattern="DubUrl.Schema" /><package pattern="DubUrl.Schema.Documents" /></packageSource>'
$escapedFeed = [Security.SecurityElement]::Escape($feed)
$schemaFeed = Join-Path $workspace 'artifacts/schema-feed'
New-Item -ItemType Directory -Force $schemaFeed | Out-Null
$escapedSchemaFeed = [Security.SecurityElement]::Escape($schemaFeed)
$config = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="$escapedFeed" />
    <add key="schema" value="$escapedSchemaFeed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="candidate">
$candidateMapping
    </packageSource>
    $schemaMapping
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@
Set-Content -LiteralPath (Join-Path $workspace 'NuGet.Config') -Value $config

# A fresh global package folder prevents restore from reusing the published package with the same ID and version.
$env:NUGET_PACKAGES = $packages
Add-Content -LiteralPath $env:GITHUB_ENV -Value "NUGET_PACKAGES=$packages"
$env:DubUrlVersion = $version
Add-Content -LiteralPath $env:GITHUB_ENV -Value "DubUrlVersion=$version"
Add-Content -LiteralPath $env:GITHUB_ENV -Value "QA_CORE_VERSION=$version"
& (Join-Path $workspace 'build/Initialize-SchemaQa.ps1') -DubUrlVersion $version
if (!(Get-ChildItem -LiteralPath $schemaFeed -Filter 'DubUrl.Schema.*.nupkg' -File)) {
    # Provider checkouts using published Schema packages leave the candidate feed empty.
    Set-Content -LiteralPath (Join-Path $workspace 'NuGet.Config') -Value $config.Replace($schemaMapping, '')
}

$qaProject = Join-Path $workspace 'QA/DubUrl.Provider.QA'
if (!(Test-Path -LiteralPath $qaProject)) {
    $qaProject = Join-Path $workspace 'QA/DubUrl.ProviderTesting'
}
dotnet restore $qaProject --nologo
if ($LASTEXITCODE) { throw 'Could not restore the candidate QA dependencies.' }

foreach ($id in $candidatePackages) {
    $packed = Join-Path $feed "$id.$version.nupkg"
    $packageId = $id.ToLowerInvariant()
    $restoredVersion = $version.ToLowerInvariant()
    $restored = Join-Path $packages "$packageId/$restoredVersion/$packageId.$restoredVersion.nupkg"
    if (!(Test-Path -LiteralPath $restored)) {
        if ($id -in $requiredPackages) { throw "Required candidate package '$id' was not restored." }
        # Other Core-family packages may only be used by individual provider projects.
        continue
    }
    if ((Get-FileHash -LiteralPath $packed).Hash -ne (Get-FileHash -LiteralPath $restored).Hash) {
        throw "Restored package '$id' does not match the candidate."
    }
}
