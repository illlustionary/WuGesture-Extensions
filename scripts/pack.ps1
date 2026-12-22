<#
.SYNOPSIS
Builds and packages WuGesture plugins into distributable zip archives.

.DESCRIPTION
For each selected plugin directory under "extensions/", the script:
  1. reads extension.json (id, version, entryAssembly);
  2. builds the plugin .csproj in the requested configuration;
  3. verifies the build output does not contain WuGesture.Extensibility.dll
     (the SDK assembly is provided by the host at runtime);
  4. zips <entryAssembly>, extension.json and README.md directly at the zip root
     into artifacts/<id>-<version>.zip.

When -Plugin is omitted, every directory under extensions/ that contains an
extension.json file is packed.

.PARAMETER Plugin
One or more plugin directory names (PascalCase, for example TaskbarControl).
Omit to pack all plugins.

.PARAMETER Configuration
Build configuration. Defaults to Release.

.EXAMPLE
./scripts/pack.ps1 -Plugin TaskbarControl

.EXAMPLE
./scripts/pack.ps1 -Plugin TaskbarControl -Configuration Release

.EXAMPLE
./scripts/pack.ps1
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string[]] $Plugin,

    [Parameter()]
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$extensionsRoot = Join-Path $repoRoot 'extensions'
$artifactsRoot = Join-Path $repoRoot 'artifacts'

function Get-ManifestString {
    param(
        [Parameter(Mandatory = $true)] $Manifest,
        [Parameter(Mandatory = $true)] [string] $Name
    )

    $property = $Manifest.PSObject.Properties[$Name]
    if ($null -eq $property -or $null -eq $property.Value) {
        throw "extension.json is missing required field '$Name'."
    }

    $value = [string]$property.Value
    if ([string]::IsNullOrWhiteSpace($value)) {
        throw "extension.json field '$Name' must not be empty."
    }

    return $value
}

function Get-PluginDirectories {
    param(
        [Parameter()] [string[]] $Names
    )

    if (-not (Test-Path -LiteralPath $extensionsRoot -PathType Container)) {
        throw "Extensions directory not found: $extensionsRoot"
    }

    if ($null -ne $Names -and $Names.Count -gt 0) {
        $selected = @()
        foreach ($name in $Names) {
            if ([string]::IsNullOrWhiteSpace($name)) {
                throw 'Plugin name must not be empty.'
            }

            $directory = Join-Path $extensionsRoot $name
            if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
                throw "Plugin directory not found: $directory"
            }

            $selected += (Get-Item -LiteralPath $directory)
        }

        return $selected
    }

    return @(Get-ChildItem -LiteralPath $extensionsRoot -Directory | Where-Object {
            Test-Path -LiteralPath (Join-Path $_.FullName 'extension.json') -PathType Leaf
        } | Sort-Object Name)
}

function Invoke-PackPlugin {
    param(
        [Parameter(Mandatory = $true)] [System.IO.DirectoryInfo] $PluginDirectory
    )

    $pluginDirectoryPath = $PluginDirectory.FullName
    $manifestPath = Join-Path $pluginDirectoryPath 'extension.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        throw "Manifest not found: $manifestPath"
    }

    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $id = Get-ManifestString -Manifest $manifest -Name 'id'
    $version = Get-ManifestString -Manifest $manifest -Name 'version'
    $entryAssembly = Get-ManifestString -Manifest $manifest -Name 'entryAssembly'

    if ($id -notmatch '^[a-z0-9][a-z0-9.-]{1,63}$') {
        throw "extension.json id is invalid: $id"
    }

    if ($entryAssembly.IndexOfAny([char[]]@('\', '/')) -ge 0 -or $entryAssembly -eq '.' -or $entryAssembly -eq '..') {
        throw "extension.json entryAssembly must be a plain file name: $entryAssembly"
    }

    $projectFiles = @(Get-ChildItem -LiteralPath $pluginDirectoryPath -Filter '*.csproj' -File)
    if ($projectFiles.Count -ne 1) {
        throw "Expected exactly one .csproj in $pluginDirectoryPath, found $($projectFiles.Count)."
    }

    $projectPath = $projectFiles[0].FullName
    Write-Host "[$id] Building $projectPath ($Configuration)..."
    & dotnet build $projectPath -c $Configuration --nologo -warnaserror | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed for $projectPath (exit code $LASTEXITCODE)."
    }

    # Locate the build output folder that contains the entry assembly (there must be exactly one).
    $binConfigurationPath = Join-Path (Join-Path $pluginDirectoryPath 'bin') $Configuration
    if (-not (Test-Path -LiteralPath $binConfigurationPath -PathType Container)) {
        throw "Build output directory not found: $binConfigurationPath. Was the plugin csproj built?"
    }

    $outputCandidates = @(Get-ChildItem -LiteralPath $binConfigurationPath -Directory | Where-Object {
            Test-Path -LiteralPath (Join-Path $_.FullName $entryAssembly) -PathType Leaf
        })
    if ($outputCandidates.Count -ne 1) {
        throw "Expected exactly one build output directory containing $entryAssembly under $binConfigurationPath, found $($outputCandidates.Count)."
    }

    $outputDirectory = $outputCandidates[0].FullName

    # The SDK assembly must come from the host at runtime; it must never ship inside a plugin.
    $sdkAssemblyPath = Join-Path $outputDirectory 'WuGesture.Extensibility.dll'
    if (Test-Path -LiteralPath $sdkAssemblyPath -PathType Leaf) {
        throw "Build output must not contain WuGesture.Extensibility.dll: $outputDirectory. Check that the WuGesture.Extensibility ProjectReference (WuGestureSdkProject) has Private=false."
    }

    $entryAssemblyPath = Join-Path $outputDirectory $entryAssembly
    $readmePath = Join-Path $pluginDirectoryPath 'README.md'
    if (-not (Test-Path -LiteralPath $readmePath -PathType Leaf)) {
        throw "README.md not found: $readmePath"
    }

    $artifactsDirectory = New-Item -ItemType Directory -Force -Path $artifactsRoot
    $zipPath = Join-Path $artifactsDirectory.FullName ("{0}-{1}.zip" -f $id, $version)
    if (Test-Path -LiteralPath $zipPath -PathType Leaf) {
        Remove-Item -LiteralPath $zipPath -Force
    }

    $stagingDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ('wugesture-ext-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $stagingDirectory | Out-Null
    try {
        Copy-Item -LiteralPath $entryAssemblyPath -Destination (Join-Path $stagingDirectory $entryAssembly)
        Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $stagingDirectory 'extension.json')
        Copy-Item -LiteralPath $readmePath -Destination (Join-Path $stagingDirectory 'README.md')

        # Archive the staging contents so the three files sit directly at the zip root.
        Compress-Archive -Path (Join-Path $stagingDirectory '*') -DestinationPath $zipPath -Force
    }
    finally {
        Remove-Item -LiteralPath $stagingDirectory -Recurse -Force -ErrorAction SilentlyContinue
    }

    Write-Host "[$id] Packed $version -> $zipPath"
    return $zipPath
}

$pluginDirectories = @(Get-PluginDirectories -Names $Plugin)
if ($pluginDirectories.Count -eq 0) {
    throw "No plugins found under $extensionsRoot."
}

$packedArchives = @()
foreach ($pluginDirectory in $pluginDirectories) {
    $packedArchives += (Invoke-PackPlugin -PluginDirectory $pluginDirectory)
}

Write-Host "Packed $($packedArchives.Count) plugin(s)."

# Emit only the zip paths to the pipeline so callers can capture them.
$packedArchives
