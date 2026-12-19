[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Version,

    [Parameter(Mandatory)]
    [string] $NuGetDirectory
)

$ErrorActionPreference = 'Stop'

$packages = @(
    @{ Id = 'DubUrl'; Assembly = 'DubUrl.Compatibility' },
    @{ Id = 'DubUrl.Core'; Assembly = 'DubUrl.Core' },
    @{ Id = 'DubUrl.Querying'; Assembly = 'DubUrl.Querying' },
    @{ Id = 'DubUrl.MicroOrm'; Assembly = 'DubUrl.MicroOrm' },
    @{ Id = 'DubUrl.OleDb'; Assembly = 'DubUrl.OleDb' },
    @{ Id = 'DubUrl.Extensions'; Assembly = 'DubUrl.Extensions' },
    @{ Id = 'DubUrl.Adomd'; Assembly = 'DubUrl.Adomd' },
    @{ Id = 'DubUrl.Adbc'; Assembly = 'DubUrl.Adbc' },
    @{ Id = 'DubUrl.BulkCopy'; Assembly = 'DubUrl.BulkCopy' },
    @{ Id = 'DubUrl.Parser'; Assembly = 'DubUrl.Parser' }
)
$frameworks = @('net8.0', 'net9.0', 'net10.0')

function Assert-Condition {
    param(
        [Parameter(Mandatory)]
        [bool] $Condition,

        [Parameter(Mandatory)]
        [string] $Message
    )

    if (-not $Condition) {
        throw $Message
    }
}

$packageFiles = @(Get-ChildItem -LiteralPath $NuGetDirectory -Filter '*.nupkg' -File)
$symbolPackageFiles = @(Get-ChildItem -LiteralPath $NuGetDirectory -Filter '*.snupkg' -File)

Assert-Condition ($packageFiles.Count -eq $packages.Count) "Expected $($packages.Count) NuGet packages, found $($packageFiles.Count)."
Assert-Condition ($symbolPackageFiles.Count -eq $packages.Count) "Expected $($packages.Count) symbol packages, found $($symbolPackageFiles.Count)."

foreach ($package in $packages) {
    $packagePath = Join-Path $NuGetDirectory "$($package.Id).$Version.nupkg"
    $symbolPath = Join-Path $NuGetDirectory "$($package.Id).$Version.snupkg"

    Assert-Condition (Test-Path -LiteralPath $packagePath -PathType Leaf) "Missing package '$packagePath'."
    if ($package.Assembly) {
        Assert-Condition (Test-Path -LiteralPath $symbolPath -PathType Leaf) "Missing symbol package '$symbolPath'."
    }

    $archive = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $packagePath))
    try {
        $entries = @($archive.Entries.FullName)
        Assert-Condition ($entries -contains "$($package.Id).nuspec") "Package '$($package.Id)' has no matching nuspec."

        foreach ($framework in $frameworks) {
            $assemblyPath = "lib/$framework/$($package.Assembly).dll"
            Assert-Condition ($entries -contains $assemblyPath) "Package '$($package.Id)' has no assembly at '$assemblyPath'."
        }
        $reader = [IO.StreamReader]::new($archive.GetEntry("$($package.Id).nuspec").Open())
        try { [xml] $specification = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $dependencies = @($specification.SelectNodes("//*[local-name()='dependency']") | ForEach-Object { $_.id })
        if ($package.Id -in @('DubUrl', 'DubUrl.Core', 'DubUrl.Querying', 'DubUrl.MicroOrm')) {
            $expectedDependency = @{
                'DubUrl' = 'DubUrl.MicroOrm'
                'DubUrl.Core' = 'DubUrl.Parser'
                'DubUrl.Querying' = 'DubUrl.Core'
                'DubUrl.MicroOrm' = 'DubUrl.Querying'
            }[$package.Id]
            foreach ($framework in $frameworks) {
                $dependency = $specification.SelectSingleNode(
                    "//*[local-name()='group' and @targetFramework='$framework']/*[local-name()='dependency' and @id='$expectedDependency']")
                Assert-Condition ($dependency.version -eq $Version) "$($package.Id) must depend on $expectedDependency $Version for $framework."
            }
        }
        if ($package.Id -eq 'DubUrl.Core') {
            Assert-Condition ('DubUrl.Querying' -notin $dependencies -and 'DubUrl.MicroOrm' -notin $dependencies -and 'Didot.Core' -notin $dependencies) 'Core must remain independent of querying implementation.'
            Assert-Condition (@($dependencies | Where-Object { $_ -like 'DubUrl.Provider.*' }).Count -eq 0) 'DubUrl.Core must not bring provider implementations.'
            Assert-Condition ($entries -contains 'buildTransitive/DubUrl.Core.targets') "DubUrl.Core package is missing its single-file dependency discovery target."
            foreach ($framework in $frameworks) {
                $parserDependency = $specification.SelectSingleNode(
                    "//*[local-name()='group' and @targetFramework='$framework']/*[local-name()='dependency' and @id='DubUrl.Parser']")
                Assert-Condition ($parserDependency.version -eq $Version) "DubUrl.Core must depend on DubUrl.Parser $Version for $framework."
            }
        }

    }
    finally {
        $archive.Dispose()
    }
}

Write-Host "Validated $($packageFiles.Count) packages and $($symbolPackageFiles.Count) symbol packages for version $Version."
