#Requires -Version 7.0
<#
.SYNOPSIS
由本地发行说明创建插件发行附注标签并推送。

.DESCRIPTION
标签命名为 <短名>-v<semver>，短名由 extension.json 的 id 去掉 wugesture. 前缀得到。
本脚本不负责运行发行门禁：执行前须按 AGENTS.md 在本地跑完构建、测试、格式与打包门禁，
并确认发行说明已经用户审核通过。脚本会：
  1. 要求 extension.json 的 version 等于 -Version；
  2. 要求说明文件存在、非空且不含任何草稿标记；
  3. 拒绝覆盖本地或 origin 上已存在的同名标签；
  4. 若 origin/main..HEAD 有未推送提交则打印警告（不阻断，但建议先 push main）；
  5. 用 git tag -a --cleanup=verbatim 创建附注标签；默认推送到 origin，
     推送失败时删除刚创建的本地标签并报错。

说明文件不会被修改或删除。本脚本需在 PowerShell 7（pwsh）下运行。
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Plugin,
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [string]$NotesPath = "",
    [switch]$SkipPush
)

$ErrorActionPreference = "Stop"

# 说明正文多为中文，统一按 UTF-8 解码 git 输出，避免控制台乱码。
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

    & $Command @Arguments
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        if ([string]::IsNullOrWhiteSpace($ErrorMessage)) {
            $ErrorMessage = "$Command 执行失败，退出码 $exitCode。"
        } else {
            $ErrorMessage = $ErrorMessage.Replace("{0}", [string]$exitCode)
        }

        throw $ErrorMessage
    }
}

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
        throw "版本号 '$Version' 无效。请使用语义化版本，例如 1.0.0 或 v1.0.0。"
    }

    return $normalized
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

$Version = ConvertTo-NormalizedVersion -Version $Version

$extensionsRoot = Join-Path $repoRoot "extensions"
$pluginDirectory = Join-Path $extensionsRoot $Plugin
$manifestPath = Join-Path $pluginDirectory "extension.json"
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw "未找到插件清单：$manifestPath。请确认 -Plugin 是 extensions/ 下的插件目录名（例如 TaskbarControl）。"
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$id = Get-ManifestString -Manifest $manifest -Name "id"
$manifestVersion = Get-ManifestString -Manifest $manifest -Name "version"

if ($manifestVersion -ne $Version) {
    throw "extension.json 中的 version 为 '$manifestVersion'，与目标版本 '$Version' 不一致。请先把 extensions/$Plugin/extension.json 的 version 更新为 '$Version'，再创建标签。"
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

$tag = "$shortName-v$Version"

if ([string]::IsNullOrWhiteSpace($NotesPath)) {
    $NotesPath = Join-Path $repoRoot "release-notes\$tag.md"
} elseif (-not [System.IO.Path]::IsPathRooted($NotesPath)) {
    $NotesPath = Join-Path (Get-Location).Path $NotesPath
}
$notesFullPath = [System.IO.Path]::GetFullPath($NotesPath)
$relativeNotesPath = ([System.IO.Path]::GetRelativePath($repoRoot, $notesFullPath)).Replace("\", "/")

if (-not (Test-Path -LiteralPath $notesFullPath -PathType Leaf)) {
    throw "未找到发行说明文件：$notesFullPath。请先生成草稿并完成改写：pwsh -NoProfile -File scripts/draft-release-notes.ps1 -Plugin $Plugin -NextVersion $Version"
}

$notesContent = Get-Content -LiteralPath $notesFullPath -Raw -Encoding utf8
if ([string]::IsNullOrWhiteSpace($notesContent)) {
    throw "发行说明文件为空：$notesFullPath。请先写好面向用户的发行说明。"
}

# 草稿自带 HTML 注释与参考区；残留任一标记都说明尚未完成人工改写，直接中止以免把草稿发出去。
$draftMarkers = @(
    "<!--",
    "（发布前删除）",
    "草稿：由 scripts/draft-release-notes.ps1",
    "请勿直接提交或发布"
)
$foundMarkers = @($draftMarkers | Where-Object { $notesContent.Contains($_) })
if ($foundMarkers.Count -gt 0) {
    throw "发行说明文件「$relativeNotesPath」仍包含草稿标记（$($foundMarkers -join '、')）。请先完成人工改写，删除 HTML 注释、末尾「参考」区与所有草稿占位内容后再创建标签。"
}

Push-Location -LiteralPath $repoRoot
try {
    Write-Host "执行前请确认："
    Write-Host "  - 已按 AGENTS.md 在本地跑完构建、测试、格式与打包门禁（dotnet build --warnaserror / dotnet test / dotnet format --verify-no-changes / scripts/pack.ps1）。"
    Write-Host "  - 发行说明已经用户审核确认，且已删除全部草稿标记。"

    $localTagOutput = @(& git rev-parse -q --verify "refs/tags/$tag" 2>&1)
    $localExitCode = $LASTEXITCODE
    $localTag = (($localTagOutput | ForEach-Object { [string]$_ }) -join "`n").Trim()
    if ($localExitCode -eq 0 -or -not [string]::IsNullOrWhiteSpace($localTag)) {
        throw "本地已存在 Git 标签 '$tag'。请使用新的版本号，不要覆盖已有发行标签。"
    }

    Write-Host "正在检查远程 origin 上的标签 $tag..."
    $remoteTagOutput = @(& git ls-remote --tags origin $tag 2>&1)
    $remoteExitCode = $LASTEXITCODE
    if ($remoteExitCode -ne 0) {
        $detail = (($remoteTagOutput | ForEach-Object { [string]$_ }) -join "`n").Trim()
        $message = "无法查询远程 'origin' 上的标签（git ls-remote 退出码 $remoteExitCode）。请检查网络后重试。"
        if (-not [string]::IsNullOrWhiteSpace($detail)) {
            $message = "$message $detail"
        }

        throw $message
    }

    $remoteMatches = @($remoteTagOutput | ForEach-Object { ([string]$_).Trim() } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if ($remoteMatches.Count -gt 0) {
        throw "远程 'origin' 已存在 Git 标签 '$tag'：$($remoteMatches -join '; ')。请使用新的版本号，不要覆盖已有发行标签。"
    }

    $unpushedOutput = @(& git rev-list "origin/main..HEAD" 2>$null)
    $unpushedExitCode = $LASTEXITCODE
    if ($unpushedExitCode -eq 0) {
        $unpushedCommits = @($unpushedOutput | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
        if ($unpushedCommits.Count -gt 0) {
            Write-Warning "HEAD 有 $($unpushedCommits.Count) 个提交尚未推送到 origin/main。请先执行 git push origin main，确保标签指向远端可用的提交。"
        }
    }

    Write-Host "正在基于 $relativeNotesPath 创建附注标签 $tag..."
    # git tag -F 默认按 strip 清理消息，会丢掉以 # 开头的 Markdown 标题行；用 verbatim 保证标签正文与说明文件一致。
    Invoke-NativeCommand -Command git -Arguments @("tag", "-a", "--cleanup=verbatim", $tag, "-F", $notesFullPath) -ErrorMessage "无法创建附注标签 '$tag'（git tag 退出码 {0}）。"

    if ($SkipPush) {
        Write-Host "已跳过推送（-SkipPush）：标签 '$tag' 仅存在于本地。"
    } else {
        Write-Host "正在把标签 $tag 推送到 origin..."
        try {
            Invoke-NativeCommand -Command git -Arguments @("push", "origin", $tag) -ErrorMessage "无法把标签 '$tag' 推送到 origin（git push 退出码 {0}）。"
        } catch {
            Write-Warning "推送失败，正在删除本次创建的本地标签 '$tag'。"
            $deleteOutput = @(& git tag -d $tag 2>&1)
            if ($LASTEXITCODE -ne 0) {
                $detail = (($deleteOutput | ForEach-Object { [string]$_ }) -join "`n").Trim()
                Write-Warning "删除本地标签 '$tag' 失败：$detail"
            }

            throw
        }
    }

    Write-Host "发行标签已就绪：$tag"
    Write-Host "说明来源：$notesFullPath"
    Write-Host "说明文件保持不变：$relativeNotesPath（release-notes/ 已被 .gitignore 忽略，请勿 git add -f）。"
    Write-Host "下一步："
    if ($SkipPush) {
        Write-Host "  - 推送标签以触发 release.yml：git push origin $tag"
    } else {
        Write-Host "  - 标签 $tag 已推送，release.yml 将构建并发布 GitHub Release。"
    }
    Write-Host "  - 需要时同步 main：git push origin main"
} finally {
    Pop-Location
}
