[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')][string] $CoreVersion,
    [Parameter(Mandatory)][string] $Feed
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
New-Item -ItemType Directory -Force $Feed | Out-Null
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
    dotnet pack $project -c Release "-p:Version=$CoreVersion" -p:ContinuousIntegrationBuild=true -o $Feed --nologo -v quiet | Out-Host
    if ($LASTEXITCODE -or !(Test-Path (Join-Path $Feed "$($entry.Key).$CoreVersion.nupkg"))) {
        throw "Packing $($entry.Key) failed."
    }
}
$projects.Keys
