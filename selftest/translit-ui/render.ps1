param([string]$Exe)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf = Join-Path $framework 'WPF'
$csc = Join-Path $framework 'csc.exe'
$harness = Join-Path $here 'render.exe'

& $csc /nologo /target:exe /platform:anycpu /codepage:65001 "/out:$harness" `
    "/r:$framework\System.dll" "/r:$framework\System.Core.dll" `
    "/r:$wpf\PresentationFramework.dll" "/r:$wpf\PresentationCore.dll" `
    "/r:$wpf\WindowsBase.dll" "/r:$framework\System.Xaml.dll" `
    (Join-Path $here 'Render.cs')
if ($LASTEXITCODE -ne 0) { throw "csc failed: $LASTEXITCODE" }

if (-not $Exe) { $Exe = Join-Path $env:LOCALAPPDATA 'Qalam\Qalam.exe' }
& $harness $Exe $here
exit $LASTEXITCODE
