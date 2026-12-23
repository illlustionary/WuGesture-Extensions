#Requires -Version 7.0
<#
.SYNOPSIS
生成全局插件索引（catalog.json），供客户端发现与下载各插件的最新发行版。

.DESCRIPTION
根据仓库 extensions/*/extension.json、本次发版 zip 与上一份 catalog.json，生成本地索引文件：
  1. 读取 ExtensionsDirectory 下每个子目录的 extension.json（无清单的目录跳过）；
  2. 当前发版插件（id 忽略大小写等于 -PluginId）的条目从本次 zip 计算 downloadUrl、sha256 与 size；
  3. 其他插件的展示字段从各自清单派生，downloadUrl、sha256、size 沿用上一份 catalog.json 中同 id 条目；
     仓库内存在但既非本次发版、又找不到历史索引条目的扩展会让脚本报错失败（禁止静默漏项）；
  4. 以 UTF-8（无 BOM）写入 -OutputPath，plugins 按 id 的 Ordinal 升序排列。

本脚本不联网、不调用宿主代码、不依赖任何外部模块，可在本地直接运行。
catalog.json 是派生文件，不入库，由 release 工作流上传为 Release 资产。
本脚本需在 PowerShell 7（pwsh）下运行，避免 Windows PowerShell 5.1 按 GBK 解析 UTF-8 导致乱码。

.PARAMETER PluginId
本次发版的插件 id（例如 wugesture.taskbar-control）。

.PARAMETER Version
本次发版的版本号，必须与对应清单的 version 完全相等（例如 1.1.4）。

.PARAMETER ZipPath
本次发版的 zip 路径（必须存在且非空），用于计算 size 与 sha256。

.PARAMETER Repository
GitHub 仓库，形如 owner/repo（例如 illlustionary/WuGesture-Extensions）。

.PARAMETER Tag
本次发版的标签（例如 taskbar-control-v1.1.4），用于拼接 downloadUrl。

.PARAMETER OutputPath
输出 JSON 路径（例如 artifacts/catalog.json），父目录不存在时自动创建。

.PARAMETER PreviousCatalogPath
上一份 catalog.json 的路径。省略或为空时视为无历史索引，所有非当前插件均按未发布跳过。

.PARAMETER ExtensionsDirectory
扩展目录路径，默认使用仓库根目录下的 extensions。

.EXAMPLE
./scripts/generate-catalog.ps1 -PluginId wugesture.taskbar-control -Version 1.1.4 -ZipPath artifacts/wugesture.taskbar-control-1.1.4.zip -Repository illlustionary/WuGesture-Extensions -Tag taskbar-control-v1.1.4 -OutputPath artifacts/catalog.json

.EXAMPLE
./scripts/generate-catalog.ps1 -PluginId wugesture.taskbar-control -Version 1.1.4 -ZipPath artifacts/wugesture.taskbar-control-1.1.4.zip -Repository illlustionary/WuGesture-Extensions -Tag taskbar-control-v1.1.4 -OutputPath artifacts/catalog.json -PreviousCatalogPath artifacts/previous-catalog.json
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [AllowEmptyString()]
    [string] $PluginId,

    [Parameter(Mandatory = $true)]
    [AllowEmptyString()]
    [string] $Version,

    [Parameter(Mandatory = $true)]
    [AllowEmptyString()]
    [string] $ZipPath,

    [Parameter(Mandatory = $true)]
    [AllowEmptyString()]
    [string] $Repository,

    [Parameter(Mandatory = $true)]
    [AllowEmptyString()]
    [string] $Tag,

    [Parameter(Mandatory = $true)]
    [AllowEmptyString()]
    [string] $OutputPath,

    [Parameter()]
    [AllowEmptyString()]
    [string] $PreviousCatalogPath = '',

    [Parameter()]
    [AllowEmptyString()]
    [string] $ExtensionsDirectory = 'extensions'
)

$ErrorActionPreference = 'Stop'

$script:repoRoot = Split-Path -Parent $PSScriptRoot

function Resolve-UserPath {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path
    )

    return $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
}

function Assert-RequiredParameter {
    param(
        [AllowEmptyString()]
        [string] $Value,
        [Parameter(Mandatory = $true)]
        [string] $Name
    )

    if ([string]::IsNullOrWhiteSpace($Value)) {
        throw "参数 -$Name 不能为空。"
    }

    return $Value.Trim()
}

function Read-JsonDocument {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path,
        [Parameter(Mandatory = $true)]
        [string] $Description
    )

    try {
        $raw = Get-Content -LiteralPath $Path -Raw -Encoding UTF8
        $document = ConvertFrom-Json -InputObject $raw
    }
    catch {
        throw "无法解析${Description}：$Path（$($_.Exception.Message)）"
    }

    if ($null -eq $document -or $document -isnot [pscustomobject]) {
        throw "${Description}的顶层必须是 JSON 对象：$Path"
    }

    return $document
}

function Get-RequiredManifestString {
    param(
        [Parameter(Mandatory = $true)]
        $Manifest,
        [Parameter(Mandatory = $true)]
        [string] $Name,
        [Parameter(Mandatory = $true)]
        [string] $ManifestPath
    )

    $property = $Manifest.PSObject.Properties[$Name]
    if ($null -eq $property -or $null -eq $property.Value) {
        throw "清单 $ManifestPath 缺少必填字段「$Name」。"
    }

    if ($property.Value -isnot [string]) {
        throw "清单 $ManifestPath 的字段「$Name」必须是字符串。"
    }

    $value = $property.Value.Trim()
    if ([string]::IsNullOrWhiteSpace($value)) {
        throw "清单 $ManifestPath 的字段「$Name」不能为空。"
    }

    return $value
}

function Get-OptionalManifestString {
    param(
        [Parameter(Mandatory = $true)]
        $Manifest,
        [Parameter(Mandatory = $true)]
        [string] $Name,
        [Parameter(Mandatory = $true)]
        [string] $ManifestPath
    )

    $property = $Manifest.PSObject.Properties[$Name]
    if ($null -eq $property -or $null -eq $property.Value) {
        return $null
    }

    if ($property.Value -isnot [string]) {
        throw "清单 $ManifestPath 的字段「$Name」必须是字符串。"
    }

    $value = $property.Value.Trim()
    if ($value.Length -eq 0) {
        return $null
    }

    return $value
}

function Get-ManifestKeywords {
    param(
        [Parameter(Mandatory = $true)]
        $Manifest,
        [Parameter(Mandatory = $true)]
        [string] $ManifestPath
    )

    $property = $Manifest.PSObject.Properties['keywords']
    if ($null -eq $property -or $null -eq $property.Value) {
        return $null
    }

    if ($property.Value -isnot [array]) {
        throw "清单 $ManifestPath 的字段「keywords」必须是字符串数组。"
    }

    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $result = [System.Collections.Generic.List[string]]::new()
    foreach ($item in $property.Value) {
        if ($item -isnot [string]) {
            throw "清单 $ManifestPath 的字段「keywords」必须仅包含字符串。"
        }

        $keyword = $item.Trim()
        if ($keyword.Length -eq 0) {
            continue
        }

        if (-not $seen.Add($keyword)) {
            continue
        }

        $result.Add($keyword)
        if ($result.Count -ge 8) {
            break
        }
    }

    if ($result.Count -eq 0) {
        return $null
    }

    return , $result.ToArray()
}

function Get-ManifestApiVersion {
    param(
        [Parameter(Mandatory = $true)]
        $Manifest,
        [Parameter(Mandatory = $true)]
        [string] $ManifestPath
    )

    $property = $Manifest.PSObject.Properties['apiVersion']
    if ($null -eq $property -or $null -eq $property.Value) {
        return $null
    }

    $value = $property.Value
    if (($value -isnot [int]) -and ($value -isnot [long])) {
        throw "清单 $ManifestPath 的字段「apiVersion」必须是整数。"
    }

    if ($value -lt [int]::MinValue -or $value -gt [int]::MaxValue) {
        throw "清单 $ManifestPath 的字段「apiVersion」超出整数范围：$value"
    }

    return [int] $value
}

function Get-ManifestDisplayFields {
    param(
        [Parameter(Mandatory = $true)]
        $Manifest,
        [Parameter(Mandatory = $true)]
        [string] $ManifestPath
    )

    $fields = [ordered]@{
        id      = Get-RequiredManifestString -Manifest $Manifest -Name 'id' -ManifestPath $ManifestPath
        name    = Get-RequiredManifestString -Manifest $Manifest -Name 'name' -ManifestPath $ManifestPath
        version = Get-RequiredManifestString -Manifest $Manifest -Name 'version' -ManifestPath $ManifestPath
    }

    foreach ($optionalName in @('author', 'description', 'license', 'homepage')) {
        $value = Get-OptionalManifestString -Manifest $Manifest -Name $optionalName -ManifestPath $ManifestPath
        if ($null -ne $value) {
            $fields[$optionalName] = $value
        }
    }

    $keywords = Get-ManifestKeywords -Manifest $Manifest -ManifestPath $ManifestPath
    if ($null -ne $keywords) {
        $fields['keywords'] = $keywords
    }

    return , $fields
}

function Read-PreviousCatalog {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "未找到上一份插件索引：$Path"
    }

    $root = Read-JsonDocument -Path $Path -Description '上一份插件索引'

    $schemaProperty = $root.PSObject.Properties['schemaVersion']
    if ($null -eq $schemaProperty -or $null -eq $schemaProperty.Value) {
        throw "上一份插件索引 $Path 缺少 schemaVersion 字段。"
    }

    $schemaVersion = $schemaProperty.Value
    $isInteger = ($schemaVersion -is [int]) -or ($schemaVersion -is [long])
    if (-not $isInteger -or $schemaVersion -ne 1) {
        throw "上一份插件索引 $Path 的 schemaVersion 必须为整数 1。"
    }

    $pluginsProperty = $root.PSObject.Properties['plugins']
    if ($null -eq $pluginsProperty -or $null -eq $pluginsProperty.Value -or $pluginsProperty.Value -isnot [array]) {
        throw "上一份插件索引 $Path 的 plugins 必须是数组。"
    }

    $pluginsById = [System.Collections.Generic.Dictionary[string, object]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $index = 0
    foreach ($plugin in $pluginsProperty.Value) {
        if ($null -eq $plugin -or $plugin -isnot [pscustomobject]) {
            throw "上一份插件索引 $Path 的 plugins[$index] 必须是对象。"
        }

        $idProperty = $plugin.PSObject.Properties['id']
        if ($null -eq $idProperty -or $idProperty.Value -isnot [string] -or [string]::IsNullOrWhiteSpace($idProperty.Value)) {
            throw "上一份插件索引 $Path 的 plugins[$index] 缺少有效的 id。"
        }

        $previousId = $idProperty.Value.Trim()
        if (-not $pluginsById.ContainsKey($previousId)) {
            $pluginsById[$previousId] = $plugin
        }

        $index++
    }

    return , $pluginsById
}

function Get-PreviousReleaseFields {
    param(
        [Parameter(Mandatory = $true)]
        $PreviousPlugin,
        [Parameter(Mandatory = $true)]
        [string] $PluginId,
        [Parameter(Mandatory = $true)]
        [string] $PreviousCatalogPath
    )

    $urlProperty = $PreviousPlugin.PSObject.Properties['downloadUrl']
    if ($null -eq $urlProperty -or $urlProperty.Value -isnot [string]) {
        throw "上一份插件索引 $PreviousCatalogPath 中插件「$PluginId」缺少有效的 downloadUrl。"
    }

    $downloadUrl = $urlProperty.Value.Trim()
    if ($downloadUrl -notmatch '^https://github\.com/') {
        throw "上一份插件索引 $PreviousCatalogPath 中插件「$PluginId」的 downloadUrl 无效：$downloadUrl"
    }

    $shaProperty = $PreviousPlugin.PSObject.Properties['sha256']
    if ($null -eq $shaProperty -or $shaProperty.Value -isnot [string]) {
        throw "上一份插件索引 $PreviousCatalogPath 中插件「$PluginId」缺少有效的 sha256。"
    }

    $sha256 = $shaProperty.Value.Trim()
    if ($sha256 -notmatch '^[0-9a-fA-F]{64}$') {
        throw "上一份插件索引 $PreviousCatalogPath 中插件「$PluginId」的 sha256 无效：$sha256"
    }

    $sha256 = $sha256.ToLowerInvariant()

    $sizeProperty = $PreviousPlugin.PSObject.Properties['size']
    if ($null -eq $sizeProperty -or $null -eq $sizeProperty.Value) {
        throw "上一份插件索引 $PreviousCatalogPath 中插件「$PluginId」缺少有效的 size。"
    }

    $sizeValue = $sizeProperty.Value
    $isNumeric = ($sizeValue -is [int]) -or ($sizeValue -is [long]) -or ($sizeValue -is [double]) -or ($sizeValue -is [decimal])
    if (-not $isNumeric -or $sizeValue -lt 0) {
        throw "上一份插件索引 $PreviousCatalogPath 中插件「$PluginId」的 size 必须是非负数：$sizeValue"
    }

    if (($sizeValue -is [double]) -or ($sizeValue -is [decimal])) {
        if ($sizeValue -ne [math]::Truncate([double] $sizeValue) -or $sizeValue -gt [long]::MaxValue) {
            throw "上一份插件索引 $PreviousCatalogPath 中插件「$PluginId」的 size 必须是非负整数：$sizeValue"
        }
    }

    try {
        $size = [long] $sizeValue
    }
    catch {
        throw "上一份插件索引 $PreviousCatalogPath 中插件「$PluginId」的 size 无效：$sizeValue"
    }

    return [pscustomobject]@{
        DownloadUrl = $downloadUrl
        Sha256      = $sha256
        Size        = $size
    }
}

function New-CatalogEntry {
    param(
        [Parameter(Mandatory = $true)]
        $Record,
        [Parameter(Mandatory = $true)]
        [string] $DownloadUrl,
        [Parameter(Mandatory = $true)]
        [string] $Sha256,
        [Parameter(Mandatory = $true)]
        [long] $Size
    )

    $entry = [ordered]@{}
    foreach ($key in $Record.DisplayFields.Keys) {
        $entry[$key] = $Record.DisplayFields[$key]
    }

    $entry['downloadUrl'] = $DownloadUrl
    $entry['sha256'] = $Sha256
    $entry['size'] = $Size

    $minHostVersion = Get-OptionalManifestString -Manifest $Record.Manifest -Name 'minHostVersion' -ManifestPath $Record.Path
    if ($null -ne $minHostVersion) {
        $entry['minHostVersion'] = $minHostVersion
    }

    $apiVersion = Get-ManifestApiVersion -Manifest $Record.Manifest -ManifestPath $Record.Path
    if ($null -ne $apiVersion) {
        $entry['apiVersion'] = $apiVersion
    }

    return , $entry
}

# 1. 校验参数。
$pluginId = Assert-RequiredParameter -Value $PluginId -Name 'PluginId'
$version = Assert-RequiredParameter -Value $Version -Name 'Version'
$zipPathValue = Assert-RequiredParameter -Value $ZipPath -Name 'ZipPath'
$repository = Assert-RequiredParameter -Value $Repository -Name 'Repository'
$tag = Assert-RequiredParameter -Value $Tag -Name 'Tag'
$outputPathValue = Assert-RequiredParameter -Value $OutputPath -Name 'OutputPath'

if ($repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
    throw "参数 -Repository 无效：$repository。应为 owner/repo 形式，例如 illlustionary/WuGesture-Extensions。"
}

if ($tag -match '\s') {
    throw "参数 -Tag 不能包含空白字符：$tag"
}

# 2. 校验本次发版的 zip 并计算大小与哈希。
$zipFullPath = Resolve-UserPath $zipPathValue
if (-not (Test-Path -LiteralPath $zipFullPath -PathType Leaf)) {
    throw "未找到本次发版的 zip 文件：$zipFullPath"
}

$zipItem = Get-Item -LiteralPath $zipFullPath
if ($zipItem.Length -le 0) {
    throw "本次发版的 zip 文件为空：$zipFullPath"
}

$zipBaseName = Split-Path -Leaf $zipFullPath
$zipSize = [long] $zipItem.Length
$zipSha256 = (Get-FileHash -LiteralPath $zipFullPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($zipSha256 -notmatch '^[0-9a-f]{64}$') {
    throw "无法计算 zip 文件的 SHA-256：$zipFullPath"
}

$downloadUrl = "https://github.com/$repository/releases/download/$tag/$zipBaseName"
if (-not $downloadUrl.StartsWith('https://github.com/', [System.StringComparison]::Ordinal)) {
    throw "生成的 downloadUrl 必须以 https://github.com/ 开头：$downloadUrl"
}

# 3. 校验输出路径。
$outputFullPath = Resolve-UserPath $outputPathValue
if (Test-Path -LiteralPath $outputFullPath -PathType Container) {
    throw "输出路径指向目录而非文件：$outputFullPath"
}

$outputDirectory = [System.IO.Path]::GetDirectoryName($outputFullPath)
if (-not [string]::IsNullOrEmpty($outputDirectory)) {
    if (Test-Path -LiteralPath $outputDirectory -PathType Leaf) {
        throw "输出目录路径已被文件占用：$outputDirectory"
    }

    if (-not (Test-Path -LiteralPath $outputDirectory -PathType Container)) {
        New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
    }
}

# 4. 确定扩展目录。
if ($PSBoundParameters.ContainsKey('ExtensionsDirectory')) {
    $extensionsValue = Assert-RequiredParameter -Value $ExtensionsDirectory -Name 'ExtensionsDirectory'
    $extensionsRoot = Resolve-UserPath $extensionsValue
}
else {
    $extensionsRoot = Join-Path $script:repoRoot 'extensions'
}

if (-not (Test-Path -LiteralPath $extensionsRoot -PathType Container)) {
    throw "未找到扩展目录：$extensionsRoot"
}

# 5. 读取扩展目录下所有子目录的 extension.json。
$manifestPaths = [System.Collections.Generic.List[string]]::new()
foreach ($directory in @(Get-ChildItem -LiteralPath $extensionsRoot -Directory | Sort-Object -Property Name)) {
    $manifestPath = Join-Path $directory.FullName 'extension.json'
    if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
        $manifestPaths.Add($manifestPath)
    }
}

if ($manifestPaths.Count -eq 0) {
    throw "扩展目录 $extensionsRoot 下未找到任何 extension.json 清单。"
}

$records = [System.Collections.Generic.List[object]]::new()
$seenIds = [System.Collections.Generic.Dictionary[string, string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($manifestPath in $manifestPaths) {
    $manifest = Read-JsonDocument -Path $manifestPath -Description '扩展清单'
    $displayFields = Get-ManifestDisplayFields -Manifest $manifest -ManifestPath $manifestPath
    $recordId = $displayFields['id']
    $recordVersion = $displayFields['version']

    if ($seenIds.ContainsKey($recordId)) {
        throw "扩展清单中存在重复的插件 id「$recordId」：$($seenIds[$recordId]) 与 $manifestPath。"
    }

    $seenIds[$recordId] = $manifestPath
    $records.Add([pscustomobject]@{
            Path          = $manifestPath
            Id            = $recordId
            Version       = $recordVersion
            Manifest      = $manifest
            DisplayFields = $displayFields
        })
}

# 6. 定位本次发版的插件并校验版本。
$currentRecord = $null
foreach ($record in $records) {
    if ([string]::Equals($record.Id, $pluginId, [System.StringComparison]::OrdinalIgnoreCase)) {
        $currentRecord = $record
        break
    }
}

if ($null -eq $currentRecord) {
    throw "扩展目录 $extensionsRoot 中未找到 id 为「$pluginId」的扩展清单。"
}

if (-not [string]::Equals($currentRecord.Version, $version, [System.StringComparison]::Ordinal)) {
    throw "参数 -Version「$version」与插件「$($currentRecord.Id)」清单 $($currentRecord.Path) 中的 version「$($currentRecord.Version)」不一致。"
}

# 7. 读取上一份插件索引（可选）。
$previousPlugins = $null
$previousCatalogFullPath = ''
if (-not [string]::IsNullOrWhiteSpace($PreviousCatalogPath)) {
    $previousCatalogFullPath = Resolve-UserPath ($PreviousCatalogPath.Trim())
    $previousPlugins = Read-PreviousCatalog -Path $previousCatalogFullPath
}

# 8. 组装条目，按 id 的 Ordinal 升序排列。
$entriesById = [System.Collections.Generic.SortedDictionary[string, object]]::new([System.StringComparer]::Ordinal)
foreach ($record in $records) {
    if ([string]::Equals($record.Id, $currentRecord.Id, [System.StringComparison]::OrdinalIgnoreCase)) {
        $entry = New-CatalogEntry -Record $record -DownloadUrl $downloadUrl -Sha256 $zipSha256 -Size $zipSize
    }
    else {
        if ($null -eq $previousPlugins) {
            throw "插件「$($record.Id)」($($record.Version)) 不是本次发版插件，且未提供上一份插件索引，无法取得 downloadUrl/sha256/size；禁止静默漏项，请先发布该插件或仅保留本次发版插件。"
        }

        if (-not $previousPlugins.ContainsKey($record.Id)) {
            throw "插件「$($record.Id)」($($record.Version)) 不是本次发版插件，且不在上一份插件索引中，无法取得 downloadUrl/sha256/size；禁止静默漏项，请先发布该插件或移除其清单。"
        }

        $releaseFields = Get-PreviousReleaseFields -PreviousPlugin $previousPlugins[$record.Id] -PluginId $record.Id -PreviousCatalogPath $previousCatalogFullPath
        $entry = New-CatalogEntry -Record $record -DownloadUrl $releaseFields.DownloadUrl -Sha256 $releaseFields.Sha256 -Size $releaseFields.Size
    }

    $entriesById[$record.Id] = $entry
}

$catalog = [ordered]@{
    schemaVersion = 1
    plugins       = @($entriesById.Values)
}

$json = ConvertTo-Json -InputObject $catalog -Depth 10
if ([string]::IsNullOrWhiteSpace($json)) {
    throw '生成的插件索引内容为空。'
}

[System.IO.File]::WriteAllText($outputFullPath, $json + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))

Write-Host "已生成插件索引：$outputFullPath（共 $($entriesById.Count) 个插件，当前插件 $($currentRecord.Id) $($currentRecord.Version)）。"
