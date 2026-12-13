$ErrorActionPreference = 'Stop'

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $framework -PathType Leaf)) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $framework -PathType Leaf)) {
    throw '.NET Framework C# 컴파일러를 찾을 수 없습니다.'
}

$outputDirectory = Join-Path $PSScriptRoot 'dist'
$null = New-Item -ItemType Directory -Path $outputDirectory -Force
$executable = Join-Path $outputDirectory 'MsiInputSwitcher.exe'
$source = Join-Path $PSScriptRoot 'MsiInputSwitcher.cs'
$icon = Join-Path $PSScriptRoot 'MonitorSwitch.ico'

& $framework /nologo /target:winexe /optimize+ /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/win32icon:$icon" "/out:$executable" $source
if ($LASTEXITCODE -ne 0) {
    throw "컴파일에 실패했습니다. 종료 코드 $LASTEXITCODE"
}

Write-Output $executable
