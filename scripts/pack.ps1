#Requires -Version 7.0
<#
.SYNOPSIS
构建并打包 WuGesture 插件，生成可分发的 zip 压缩包。

.DESCRIPTION
对 extensions/ 下每个选中的插件目录，脚本会：
  1. 读取 extension.json（id、version、entryAssembly）；
  2. 按指定配置构建插件 .csproj；
  3. 校验构建输出不包含 WuGesture.Extensibility.dll
     （SDK 程序集运行时由宿主提供）；
  4. 在 artifacts/.stage/<id>/ 下组装压缩内容，使 zip 根目录为插件安装目录 <id>/，
     其中包含 <entryAssembly>、extension.json 与 README.md，
     输出到 artifacts/<id>-<version>.zip，并校验 zip 条目结构。

省略 -Plugin 时，会打包 extensions/ 下所有包含 extension.json 的目录。
本脚本需在 PowerShell 7（pwsh）下运行，避免 Windows PowerShell 5.1 按 GBK 解析 UTF-8 导致乱码。

.PARAMETER Plugin
一个或多个插件目录名（PascalCase，例如 TaskbarControl）。省略时打包全部插件。

.PARAMETER Configuration
构建配置，默认 Release。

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
$stagingRoot = Join-Path $artifactsRoot '.stage'

Add-Type -AssemblyName 'System.IO.Compression.ZipFile'

function Get-ManifestString {
    param(
        [Parameter(Mandatory = $true)] $Manifest,
        [Parameter(Mandatory = $true)] [string] $Name
    )

    $property = $Manifest.PSObject.Properties[$Name]
    if ($null -eq $property -or $null -eq $property.Value) {
        throw "extension.json 缺少必填字段「$Name」。"
    }

    $value = [string]$property.Value
    if ([string]::IsNullOrWhiteSpace($value)) {
        throw "extension.json 字段「$Name」不能为空。"
    }

    return $value
}

function Get-PluginDirectories {
    param(
        [Parameter()] [string[]] $Names
    )

    if (-not (Test-Path -LiteralPath $extensionsRoot -PathType Container)) {
        throw "未找到 extensions 目录：$extensionsRoot"
    }

    if ($null -ne $Names -and $Names.Count -gt 0) {
        $selected = @()
        foreach ($name in $Names) {
            if ([string]::IsNullOrWhiteSpace($name)) {
                throw '插件目录名不能为空。'
            }

            $directory = Join-Path $extensionsRoot $name
            if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
                throw "未找到插件目录：$directory"
            }

            $selected += (Get-Item -LiteralPath $directory)
        }

        return $selected
    }

    return @(Get-ChildItem -LiteralPath $extensionsRoot -Directory | Where-Object {
            Test-Path -LiteralPath (Join-Path $_.FullName 'extension.json') -PathType Leaf
        } | Sort-Object Name)
}

function Assert-PluginArchive {
    param(
        [Parameter(Mandatory = $true)] [string] $ZipPath,
        [Parameter(Mandatory = $true)] [string] $ExtensionId,
        [Parameter(Mandatory = $true)] [string] $EntryAssembly
    )

    $expectedFiles = @($EntryAssembly, 'extension.json', 'README.md') | Sort-Object
    $prefix = "$ExtensionId/"
    $archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $fileEntries = @()
        foreach ($entry in $archive.Entries) {
            $entryName = $entry.FullName.Replace('\', '/')
            if ([string]::IsNullOrEmpty($entryName)) {
                continue
            }

            # 允许顶层目录条目本身（<id>/）。
            if ($entryName -eq $prefix) {
                continue
            }

            if (-not $entryName.StartsWith($prefix, [System.StringComparison]::Ordinal)) {
                throw "压缩包条目不在「$prefix」目录下：$entryName"
            }

            $relativeName = $entryName.Substring($prefix.Length)
            if ($relativeName.Contains('/')) {
                throw "压缩包不应包含嵌套子目录：$entryName"
            }

            $fileEntries += $relativeName
        }

        $actualFiles = @($fileEntries | Sort-Object)
        if ($actualFiles -ccontains 'WuGesture.Extensibility.dll') {
            throw "压缩包不得包含 WuGesture.Extensibility.dll。"
        }

        $missing = @($expectedFiles | Where-Object { $actualFiles -cnotcontains $_ })
        if ($missing.Count -gt 0) {
            throw "压缩包缺少必需文件：$($missing -join '、')"
        }

        $extra = @($actualFiles | Where-Object { $expectedFiles -cnotcontains $_ })
        if ($extra.Count -gt 0) {
            throw "压缩包包含多余文件：$($extra -join '、')"
        }
    }
    finally {
        $archive.Dispose()
    }
}

function Invoke-PackPlugin {
    param(
        [Parameter(Mandatory = $true)] [System.IO.DirectoryInfo] $PluginDirectory
    )

    $pluginDirectoryPath = $PluginDirectory.FullName
    $manifestPath = Join-Path $pluginDirectoryPath 'extension.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        throw "未找到清单文件：$manifestPath"
    }

    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $id = Get-ManifestString -Manifest $manifest -Name 'id'
    $version = Get-ManifestString -Manifest $manifest -Name 'version'
    $entryAssembly = Get-ManifestString -Manifest $manifest -Name 'entryAssembly'

    if ($id -notmatch '^[a-z0-9][a-z0-9.-]{1,63}$') {
        throw "extension.json 中的 id 无效：$id"
    }

    if ($entryAssembly.IndexOfAny([char[]]@('\', '/')) -ge 0 -or $entryAssembly -eq '.' -or $entryAssembly -eq '..') {
        throw "extension.json 中的 entryAssembly 必须是纯文件名：$entryAssembly"
    }

    $projectFiles = @(Get-ChildItem -LiteralPath $pluginDirectoryPath -Filter '*.csproj' -File)
    if ($projectFiles.Count -ne 1) {
        throw "目录 $pluginDirectoryPath 中应恰好有一个 .csproj，实际找到 $($projectFiles.Count) 个。"
    }

    $projectPath = $projectFiles[0].FullName
    Write-Host "[$id] 正在构建 $projectPath（$Configuration）..."
    & dotnet build $projectPath -c $Configuration --nologo -warnaserror | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build 构建失败：$projectPath（退出码 $LASTEXITCODE）。"
    }

    # 定位包含入口程序集的构建输出目录（必须恰好有一个）。
    $binConfigurationPath = Join-Path (Join-Path $pluginDirectoryPath 'bin') $Configuration
    if (-not (Test-Path -LiteralPath $binConfigurationPath -PathType Container)) {
        throw "未找到构建输出目录：$binConfigurationPath。请确认插件工程已成功构建。"
    }

    $outputCandidates = @(Get-ChildItem -LiteralPath $binConfigurationPath -Directory | Where-Object {
            Test-Path -LiteralPath (Join-Path $_.FullName $entryAssembly) -PathType Leaf
        })
    if ($outputCandidates.Count -ne 1) {
        throw "在 $binConfigurationPath 下应恰好有一个包含 $entryAssembly 的构建输出目录，实际找到 $($outputCandidates.Count) 个。"
    }

    $outputDirectory = $outputCandidates[0].FullName

    # SDK 程序集运行时由宿主提供，绝不能打进插件压缩包。
    $sdkAssemblyPath = Join-Path $outputDirectory 'WuGesture.Extensibility.dll'
    if (Test-Path -LiteralPath $sdkAssemblyPath -PathType Leaf) {
        throw "构建输出不得包含 WuGesture.Extensibility.dll：$outputDirectory。请检查 WuGesture.Extensibility 的 ProjectReference（WuGestureSdkProject）是否设置了 Private=false。"
    }

    $entryAssemblyPath = Join-Path $outputDirectory $entryAssembly
    $readmePath = Join-Path $pluginDirectoryPath 'README.md'
    if (-not (Test-Path -LiteralPath $readmePath -PathType Leaf)) {
        throw "未找到 README.md：$readmePath"
    }

    $artifactsDirectory = New-Item -ItemType Directory -Force -Path $artifactsRoot
    $zipPath = Join-Path $artifactsDirectory.FullName ("{0}-{1}.zip" -f $id, $version)
    if (Test-Path -LiteralPath $zipPath -PathType Leaf) {
        Remove-Item -LiteralPath $zipPath -Force
    }

    # 每次打包前先清理该插件可能残留的 staging，确保重复运行不会混入旧文件。
    $stagingDirectory = Join-Path $stagingRoot $id
    if (Test-Path -LiteralPath $stagingDirectory) {
        Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
    }

    $pluginStageDirectory = Join-Path $stagingDirectory $id
    New-Item -ItemType Directory -Force -Path $pluginStageDirectory | Out-Null
    $packed = $false
    try {
        Copy-Item -LiteralPath $entryAssemblyPath -Destination (Join-Path $pluginStageDirectory $entryAssembly)
        Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $pluginStageDirectory 'extension.json')
        Copy-Item -LiteralPath $readmePath -Destination (Join-Path $pluginStageDirectory 'README.md')

        # 压缩 staging 根目录，使 zip 根目录只有一个 <id>/ 文件夹，其中是三个插件文件。
        [System.IO.Compression.ZipFile]::CreateFromDirectory(
            $stagingDirectory,
            $zipPath,
            [System.IO.Compression.CompressionLevel]::Optimal,
            $false)
        Assert-PluginArchive -ZipPath $zipPath -ExtensionId $id -EntryAssembly $entryAssembly
        $packed = $true
    }
    catch {
        if (-not $packed -and (Test-Path -LiteralPath $zipPath -PathType Leaf)) {
            Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
        }

        throw
    }
    finally {
        if (Test-Path -LiteralPath $stagingDirectory) {
            Remove-Item -LiteralPath $stagingDirectory -Recurse -Force -ErrorAction SilentlyContinue
        }

        # 清理空的 artifacts/.stage 根目录。
        if (Test-Path -LiteralPath $stagingRoot) {
            $remainingStageEntries = @(Get-ChildItem -LiteralPath $stagingRoot -Force -ErrorAction SilentlyContinue)
            if ($remainingStageEntries.Count -eq 0) {
                Remove-Item -LiteralPath $stagingRoot -Force -ErrorAction SilentlyContinue
            }
        }
    }

    Write-Host "[$id] 已打包 $version -> $zipPath"
    return $zipPath
}

$pluginDirectories = @(Get-PluginDirectories -Names $Plugin)
if ($pluginDirectories.Count -eq 0) {
    throw "在 $extensionsRoot 下未找到任何插件。"
}

$packedArchives = @()
foreach ($pluginDirectory in $pluginDirectories) {
    $packedArchives += (Invoke-PackPlugin -PluginDirectory $pluginDirectory)
}

Write-Host "已打包 $($packedArchives.Count) 个插件。"

# 仅把 zip 路径输出到管道，便于调用方捕获。
$packedArchives
