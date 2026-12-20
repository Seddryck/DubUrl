param(
    [Parameter(Mandatory)]
    [string] $TestDirectory,

    [Parameter(Mandatory)]
    [string] $Framework,

    [Parameter(Mandatory)]
    [string] $Feed,

    [Parameter(Mandatory)]
    [string] $Version,

    [Parameter(Mandatory)]
    [string[]] $Assemblies
)

$ErrorActionPreference = 'Stop'
foreach ($assembly in $Assemblies) {
    $packageId = if ($assembly -eq 'DubUrl.Compatibility') { 'DubUrl' } else { $assembly }
    $packagePath = Join-Path $Feed "$packageId.$Version.nupkg"
    $assemblyPath = Join-Path $TestDirectory "$assembly.dll"
    $archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $packagePath))
    try {
        $entry = $archive.GetEntry("lib/$Framework/$assembly.dll")
        if ($null -eq $entry) { throw "Package '$packageId' has no $assembly assembly for $Framework." }
        $stream = $entry.Open()
        try { $expectedHash = (Get-FileHash -InputStream $stream).Hash }
        finally { $stream.Dispose() }
        $actualHash = (Get-FileHash -LiteralPath $assemblyPath).Hash
        if ($actualHash -ne $expectedHash) { throw "Test assembly '$assemblyPath' differs from the validated package." }
    }
    finally { $archive.Dispose() }
}
