# 生成安装向导的许可与免责声明（NSIS 许可页读取）。
#
# 注意：不要用 \uNNNN? 转义——NSIS 许可页的 RichEdit 会把它们当普通文本显示出来。
# 中文 RTF 的标准做法是：声明 \ansicpg936，正文直接写中文，整个文件按 GBK 保存。
param(
    [string]$Output = "$PSScriptRoot\license.rtf"
)

$ErrorActionPreference = 'Stop'

$lines = @(
    '豆包翻译（非官方客户端）许可与免责声明',
    '',
    '1. 本软件是非官方的豆包翻译客户端，与豆包官方无隶属关系。',
    '2. 仅限个人在本机使用；请遵守豆包服务的使用条款。',
    '3. 软件使用豆包网页端未公开接口，接口变更或账号限制可能导致功能不可用，恕不另行通知。',
    '4. 选中的文字会发送到豆包服务进行翻译；本软件不保存原文与译文历史。',
    '5. 本软件按「现状」提供，不对翻译结果的准确性作任何担保。',
    '',
    '点击「下一步」安装表示你已阅读并同意上述内容。'
)

function ConvertTo-RtfText([string] $text) {
    $builder = New-Object System.Text.StringBuilder
    foreach ($character in $text.ToCharArray()) {
        if ($character -eq '\') {
            [void]$builder.Append('\\')
        }
        elseif ($character -eq '{') {
            [void]$builder.Append('\{')
        }
        elseif ($character -eq '}') {
            [void]$builder.Append('\}')
        }
        else {
            [void]$builder.Append($character)
        }
    }
    return $builder.ToString()
}

$body = New-Object System.Text.StringBuilder
foreach ($line in $lines) {
    [void]$body.Append((ConvertTo-RtfText $line))
    [void]$body.Append("`r`n")
}

$rtf = '{\rtf1\ansi\ansicpg936\deff0' +
    '{\fonttbl{\f0\fnil\fcharset134 Microsoft YaHei UI;}}' +
    "`r`n\viewkind4\uc1\pard\f0\fs20 " +
    $body.ToString() +
    '}'

$encoding = [System.Text.Encoding]::GetEncoding(936)
[System.IO.File]::WriteAllBytes($Output, $encoding.GetBytes($rtf))

$size = (Get-Item $Output).Length
if ($size -lt 200) {
    throw "许可文件生成异常（$size 字节）"
}
Write-Output "已生成 $Output（$size 字节，GBK 编码）"
