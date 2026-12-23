#Requires -Version 7.0
<#
.SYNOPSIS
根据 Git 提交记录为指定插件生成中文发行说明草稿。

.DESCRIPTION
标签命名为 <短名>-v<semver>，短名由 extension.json 的 id 去掉 wugesture. 前缀得到
（例如 wugesture.taskbar-control -> taskbar-control）。
脚本会：
  1. 读取 extensions/<Plugin>/extension.json，要求 version 等于 -NextVersion；
  2. 校验 -NextVersion 严格大于该插件已有的最大发行标签；
  3. 取上一个发行标签到 HEAD 的提交（没有历史标签则取 HEAD），
     按 Conventional Commit 前缀分为「新增」「修复」「改进」；
  4. 生成草稿到 release-notes/<短名>-v<版本>.md（或 -OutputPath）。

草稿仅供人工改写，不修改或提交任何文件。改写时只保留与上一版本的用户可见差异，
精简、面向用户；改写完成后须把最终正文完整交给用户审核，
确认无误后才能使用 scripts/tag-release.ps1 创建标签。
本脚本需在 PowerShell 7（pwsh）下运行。
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Plugin,
    [Parameter(Mandatory = $true)]
    [string]$NextVersion,
    [string]$OutputPath = "",
    [switch]$SkipFetch
)

$ErrorActionPreference = "Stop"

# 提交标题多为中文，统一按 UTF-8 解码 git 输出，避免写入草稿时乱码。
try {
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
} catch {
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$semverPattern = '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$'

function Invoke-NativeCommand {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Command,
        [string[]]$Arguments = @(),
        [string]$ErrorMessage = ""
    )

    $output = & $Command @Arguments
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        if ([string]::IsNullOrWhiteSpace($ErrorMessage)) {
            $ErrorMessage = "$Command 执行失败，退出码 $exitCode。"
        } else {
            $ErrorMessage = $ErrorMessage.Replace("{0}", [string]$exitCode)
        }

        throw $ErrorMessage
    }

    return $output
}

# 规范化版本号：去掉可选的 v 前缀。
function ConvertTo-NormalizedVersion {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Version
    )

    $normalized = $Version.Trim()
    if ($normalized.StartsWith("v") -or $normalized.StartsWith("V")) {
        $normalized = $normalized.Substring(1)
    }

    if ($normalized -notmatch $semverPattern) {
        throw "版本号 '$Version' 无效。请使用语义化版本，例如 1.1.0 或 v1.1.0。"
    }

    return $normalized
}

# 解析版本号：去掉预发布后缀，数字段补齐到 4 位，便于逐段比较。
function ConvertTo-ComparableVersion {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Version
    )

    $normalized = ConvertTo-NormalizedVersion -Version $Version
    $prerelease = ""
    $dashIndex = $normalized.IndexOf("-")
    if ($dashIndex -ge 0) {
        $prerelease = $normalized.Substring($dashIndex + 1)
        $normalized = $normalized.Substring(0, $dashIndex)
    }

    $numbers = @($normalized.Split(".") | ForEach-Object { [int]$_ })
    while ($numbers.Count -lt 4) {
        $numbers += 0
    }

    return [pscustomobject]@{
        Numbers    = $numbers
        Prerelease = $prerelease
    }
}

# 比较两个版本：Left 大于 Right 返回 1，小于返回 -1，相同返回 0。
# 数字段相同时，无预发布后缀的正式版大于带后缀的预发布版。
function Compare-Version {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Left,
        [Parameter(Mandatory = $true)]
        [string]$Right
    )

    $leftVersion = ConvertTo-ComparableVersion -Version $Left
    $rightVersion = ConvertTo-ComparableVersion -Version $Right
    for ($i = 0; $i -lt 4; $i++) {
        if ($leftVersion.Numbers[$i] -ne $rightVersion.Numbers[$i]) {
            if ($leftVersion.Numbers[$i] -gt $rightVersion.Numbers[$i]) {
                return 1
            }

            return -1
        }
    }

    if ([string]::IsNullOrEmpty($leftVersion.Prerelease) -and [string]::IsNullOrEmpty($rightVersion.Prerelease)) {
        return 0
    }

    if ([string]::IsNullOrEmpty($leftVersion.Prerelease)) {
        return 1
    }

    if ([string]::IsNullOrEmpty($rightVersion.Prerelease)) {
        return -1
    }

    return [Math]::Sign([string]::Compare($leftVersion.Prerelease, $rightVersion.Prerelease, [System.StringComparison]::OrdinalIgnoreCase))
}

function Get-ManifestString {
    param(
        [Parameter(Mandatory = $true)] $Manifest,
        [Parameter(Mandatory = $true)] [string] $Name
    )

    $property = $Manifest.PSObject.Properties[$Name]
    if ($null -eq $property -or $null -eq $property.Value) {
        throw "extension.json 缺少必填字段「$Name」。"
    }

    $value = ([string]$property.Value).Trim()
    if ([string]::IsNullOrWhiteSpace($value)) {
        throw "extension.json 字段「$Name」不能为空。"
    }

    return $value
}

$NextVersion = ConvertTo-NormalizedVersion -Version $NextVersion

$extensionsRoot = Join-Path $repoRoot "extensions"
$pluginDirectory = Join-Path $extensionsRoot $Plugin
$manifestPath = Join-Path $pluginDirectory "extension.json"
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw "未找到插件清单：$manifestPath。请确认 -Plugin 是 extensions/ 下的插件目录名（例如 TaskbarControl）。"
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$id = Get-ManifestString -Manifest $manifest -Name "id"
$manifestVersion = Get-ManifestString -Manifest $manifest -Name "version"
$displayName = Get-ManifestString -Manifest $manifest -Name "name"

# 发版前应先把 extension.json 升到目标版本，确保标签版本与清单一致（release.yml 也会校验）。
if ($manifestVersion -ne $NextVersion) {
    throw "extension.json 中的 version 为 '$manifestVersion'，与 NextVersion '$NextVersion' 不一致。请先把 extensions/$Plugin/extension.json 的 version 更新为 '$NextVersion'，再重新生成草稿。"
}

$idPrefix = "wugesture."
$shortName = if ($id.StartsWith($idPrefix, [System.StringComparison]::Ordinal)) {
    $id.Substring($idPrefix.Length)
} else {
    $id
}
if ($shortName -notmatch '^[a-z0-9]+(?:-[a-z0-9]+)*$') {
    throw "无法从扩展 id '$id' 推导合法短名 '$shortName'：短名只能包含小写字母、数字和短横线。"
}

$tag = "$shortName-v$NextVersion"

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $repoRoot "release-notes\$tag.md"
} elseif (-not [System.IO.Path]::IsPathRooted($OutputPath)) {
    $OutputPath = Join-Path (Get-Location).Path $OutputPath
}
$OutputPath = [System.IO.Path]::GetFullPath($OutputPath)
$relativeNotesPath = ([System.IO.Path]::GetRelativePath($repoRoot, $OutputPath)).Replace("\", "/")

Push-Location -LiteralPath $repoRoot
try {
    if ($SkipFetch) {
        Write-Host "已跳过从 origin 拉取标签（-SkipFetch）。"
    } else {
        Write-Host "正在从 origin 拉取标签..."
        Invoke-NativeCommand -Command git -Arguments @("fetch", "origin", "--tags", "--quiet") -ErrorMessage "无法从 origin 拉取标签（git fetch 退出码 {0}）。请检查网络，或传入 -SkipFetch 仅使用本地标签。" | Out-Null
    }

    $allTags = @(Invoke-NativeCommand -Command git -Arguments @("tag", "--list", "$shortName-v*") -ErrorMessage "无法列出 Git 标签（git tag 退出码 {0}）。")
    $pluginTagPattern = '^' + [regex]::Escape($shortName) + '-v(?<version>\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)$'
    $previousTag = $null
    $previousVersion = $null
    foreach ($candidate in $allTags) {
        $trimmedTag = ([string]$candidate).Trim()
        if ($trimmedTag -notmatch $pluginTagPattern) {
            continue
        }

        $candidateVersion = $Matches['version']
        if ($null -eq $previousVersion -or (Compare-Version -Left $candidateVersion -Right $previousVersion) -gt 0) {
            $previousVersion = $candidateVersion
            $previousTag = $trimmedTag
        }
    }

    if ($null -ne $previousTag) {
        if ((Compare-Version -Left $NextVersion -Right $previousVersion) -le 0) {
            $previousNumbers = (ConvertTo-ComparableVersion -Version $previousVersion).Numbers
            $nextPatch = "$($previousNumbers[0]).$($previousNumbers[1]).$($previousNumbers[2] + 1)"
            $nextMinor = "$($previousNumbers[0]).$($previousNumbers[1] + 1).0"
            throw "NextVersion '$NextVersion' 必须大于插件 '$shortName' 的上一发行标签 '$previousTag'。请显式指定更高版本：修复或小型改进用 -NextVersion $nextPatch，新功能用 -NextVersion $nextMinor。"
        }
    } else {
        Write-Warning "未找到插件 '$shortName' 的历史发行标签，草稿将基于 HEAD 的全部提交生成。"
    }

    $commitRange = if ($null -eq $previousTag) { "HEAD" } else { "$previousTag..HEAD" }
    $logLines = @(Invoke-NativeCommand -Command git -Arguments @("log", $commitRange, "--pretty=format:%h%x09%s") -ErrorMessage "无法读取提交范围 $commitRange 的提交记录（git log 退出码 {0}）。")

    $groups = [ordered]@{
        "新增" = @()
        "修复" = @()
        "改进" = @()
    }
    $commitCount = 0

    foreach ($line in $logLines) {
        if ([string]::IsNullOrWhiteSpace($line)) {
            continue
        }

        $commitCount++
        $parts = ([string]$line).Split("`t", 2)
        $hash = $parts[0].Trim()
        $subject = if ($parts.Count -gt 1) { $parts[1].Trim() } else { "" }
        $type = ""
        if ($subject -match "^(?<type>[A-Za-z]+)(?:\([^)]*\))?!?:\s*(?<text>.+)$") {
            $type = $Matches["type"].ToLowerInvariant()
        }

        $entry = "- $subject ($hash)"
        switch ($type) {
            "feat" { $groups["新增"] += $entry }
            "fix" { $groups["修复"] += $entry }
            default { $groups["改进"] += $entry }
        }
    }

    # 草稿标记必须与 scripts/tag-release.ps1 和 release.yml 的校验保持一致。
    $draftLines = @()
    $draftLines += '<!-- 草稿：由 scripts/draft-release-notes.ps1 生成，仅供人工改写，请勿直接提交或发布；改写时只保留与上一版本的用户可见差异，精简、面向用户；发布前删除本注释、提交流水与末尾「参考」区（发布前删除）。 -->'
    $draftLines += ""
    $draftLines += "# $displayName v$NextVersion 更新说明"
    $draftLines += ""

    foreach ($groupName in $groups.Keys) {
        $draftLines += "## $groupName"
        $draftLines += ""
        if ($groups[$groupName].Count -eq 0) {
            $draftLines += "- 无"
        } else {
            $draftLines += $groups[$groupName]
        }
        $draftLines += ""
    }

    $previousTagDisplay = if ($null -eq $previousTag) { "无" } else { $previousTag }
    $draftLines += "---"
    $draftLines += ""
    $draftLines += "## 参考（发布前删除）"
    $draftLines += ""
    $draftLines += "- 上一发行标签：$previousTagDisplay"
    $draftLines += "- 提交范围：$commitRange"
    $draftLines += "- 生成时间：$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"

    $outputDirectory = Split-Path -Parent $OutputPath
    if (-not [string]::IsNullOrWhiteSpace($outputDirectory) -and -not (Test-Path -LiteralPath $outputDirectory)) {
        New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
    }

    Set-Content -LiteralPath $OutputPath -Value $draftLines -Encoding utf8

    Write-Host "发行说明草稿已生成：$OutputPath"
    Write-Host "标签：$tag"
    Write-Host "提交范围：$commitRange（共 $commitCount 个提交）"
    Write-Host "提醒：本脚本只写草稿，不会修改或提交任何文件；草稿保留在本地 release-notes/（已被 .gitignore 忽略，请勿 git add -f）。"
    Write-Host "后续步骤："
    Write-Host "  1. 审核并改写 $relativeNotesPath 为面向用户的说明：只保留与上一版本的用户可见差异，精简表述，删除顶部注释、提交流水与末尾「参考」区。"
    Write-Host "  2. 把最终正文完整展示给用户审核，确认无误后才能创建并推送标签。"
    Write-Host "  3. 确认后执行：pwsh -NoProfile -File scripts/tag-release.ps1 -Plugin $Plugin -Version $NextVersion"
} finally {
    Pop-Location
}
