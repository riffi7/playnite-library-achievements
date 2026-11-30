$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$extension = Join-Path $root 'LibraryAchievements'
$manifestPath = Join-Path $extension 'extension.yaml'
$manifest = Get-Content -LiteralPath $manifestPath -Raw
$versionMatch = [regex]::Match($manifest, '(?m)^Version:\s*([0-9]+\.[0-9]+\.[0-9]+)\s*$')
if (!$versionMatch.Success) { throw 'Could not read a semantic version from extension.yaml.' }
$version = $versionMatch.Groups[1].Value
if ($env:GITHUB_REF_NAME -and $env:GITHUB_REF_NAME -ne "v$version") {
    throw "Tag '$env:GITHUB_REF_NAME' does not match extension version v$version."
}

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$powershellCandidates = @(
    (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\System.Management.Automation.dll'),
    (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Management.Automation')
)
$powershellReference = $powershellCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (!$powershellReference) {
    $gac = $powershellCandidates[1]
    if (Test-Path -LiteralPath $gac -PathType Container) {
        $powershellReference = Get-ChildItem -LiteralPath $gac -Filter 'System.Management.Automation.dll' -File -Recurse |
            Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
}
$outputDll = Join-Path $extension 'AchievementPanel.dll'
$resource = Join-Path $extension 'AchievementRow.xaml'
foreach ($required in @($compiler, $resource)) {
    if (!(Test-Path -LiteralPath $required -PathType Leaf)) { throw "Required build file not found: $required" }
}
if (!$powershellReference -or !(Test-Path -LiteralPath $powershellReference -PathType Leaf)) {
    throw 'System.Management.Automation.dll was not found in Windows PowerShell or the .NET Framework GAC.'
}

$references = @(
    $powershellReference,
    (Join-Path $framework 'System.Web.Extensions.dll'),
    (Join-Path $framework 'System.Windows.Forms.dll'),
    (Join-Path $framework 'System.Drawing.dll'),
    (Join-Path $framework 'WPF\WindowsBase.dll'),
    (Join-Path $framework 'WPF\PresentationCore.dll'),
    (Join-Path $framework 'WPF\PresentationFramework.dll'),
    (Join-Path $framework 'System.Xaml.dll')
)
foreach ($reference in $references) {
    if (!(Test-Path -LiteralPath $reference -PathType Leaf)) { throw "Required reference assembly not found: $reference" }
}

$sources = Get-ChildItem -LiteralPath $extension -Filter '*.cs' -File | Sort-Object Name | ForEach-Object { $_.FullName }
if (!$sources) { throw 'No C# source files found.' }
$arguments = @(
    '/nologo', '/target:library', "/out:$outputDll", "/resource:$resource,AchievementRow.xaml"
) + @($references | ForEach-Object { "/r:$_" }) + $sources
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw "C# compilation failed with exit code $LASTEXITCODE." }

$dist = Join-Path $root 'dist'
[void][IO.Directory]::CreateDirectory($dist)
$packagePath = Join-Path $dist ("LibraryAchievements_{0}.pext" -f $version.Replace('.', '_'))
if (Test-Path -LiteralPath $packagePath) { Remove-Item -LiteralPath $packagePath -Force }

Add-Type -AssemblyName System.IO.Compression
$stream = [IO.File]::Open($packagePath, [IO.FileMode]::CreateNew)
try {
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $false)
    try {
        $packageFiles = @(
            @{ Path = $manifestPath; Name = 'extension.yaml' },
            @{ Path = (Join-Path $extension 'LibraryAchievements.psm1'); Name = 'LibraryAchievements.psm1' },
            @{ Path = $outputDll; Name = 'AchievementPanel.dll' },
            @{ Path = (Join-Path $root 'LICENSE'); Name = 'LICENSE' }
        )
        foreach ($file in $packageFiles) {
            $entry = $archive.CreateEntry($file.Name, [IO.Compression.CompressionLevel]::Optimal)
            $input = [IO.File]::OpenRead($file.Path)
            $output = $entry.Open()
            try { $input.CopyTo($output) } finally { $output.Dispose(); $input.Dispose() }
        }
    } finally { $archive.Dispose() }
} finally { $stream.Dispose() }

Write-Host "Built $packagePath"

