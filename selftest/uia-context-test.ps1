$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class UiaContextWin32 {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr SetFocus(IntPtr hWnd);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
}
'@

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'dist\Qalam.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    Write-Output 'ERROR=dist\Qalam.exe not found'
    exit 1
}

$asm = [Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $exe).Path)

$text = "Unrelated opening line.`r`n`r`nThe student wrote the lesson at school this morning. A second sentence follows it."
$phrase = 'lesson'
$start = $text.IndexOf($phrase)

$window = New-Object System.Windows.Window
$window.Title = 'Qalam UIA context test'
$window.Width = 640
$window.Height = 200
$window.Topmost = $true
$window.WindowStartupLocation = 'CenterScreen'

$box = New-Object System.Windows.Controls.TextBox
$box.Text = $text
$box.FontSize = 16
$box.TextWrapping = 'Wrap'
$box.AcceptsReturn = $true
$window.Content = $box

$script:selectedText = $null
$script:selectedContext = $null
$script:probeError = $null
$script:probeDone = $false
$script:step = 0
$script:handle = [IntPtr]::Zero
$script:readMethod = $null

$timer = New-Object System.Windows.Threading.DispatcherTimer
$timer.Interval = [TimeSpan]::FromMilliseconds(250)
$timer.Add_Tick({
    $script:step++
    try {
        $foregroundPid = 0
        $foregroundThread = [UiaContextWin32]::GetWindowThreadProcessId(
            [UiaContextWin32]::GetForegroundWindow(), [ref]$foregroundPid)
        $currentThread = [UiaContextWin32]::GetCurrentThreadId()
        [void][UiaContextWin32]::AttachThreadInput($currentThread, $foregroundThread, $true)
        [void][UiaContextWin32]::BringWindowToTop($script:handle)
        [void][UiaContextWin32]::SetForegroundWindow($script:handle)
        [void][UiaContextWin32]::SetFocus($script:handle)
        [void][UiaContextWin32]::AttachThreadInput($currentThread, $foregroundThread, $false)
        $window.Activate()
        $box.Focus()
        $box.Select($start, $phrase.Length)

        if (-not $script:probeDone) {
            $selected = $script:readMethod.Invoke($null, $null)
            if ($null -ne $selected) {
                $selectedType = $selected.GetType()
                $script:selectedText = $selectedType.GetField('Text').GetValue($selected)
                $script:selectedContext = $selectedType.GetField('Context').GetValue($selected)
                $script:probeDone = $true
            }
        }
    } catch {
        $script:probeError = $_.Exception.ToString()
        $script:probeDone = $true
    }

    if (-not $script:probeDone -and $script:step -ge 20) {
        $focus = ''
        try {
            $focused = [System.Windows.Automation.AutomationElement]::FocusedElement
            $focus = [string]$focused.Current.ProcessId + ':' +
                [string]$focused.Current.ClassName + ':' + [string]$focused.Current.Name
        } catch { }
        $script:probeError = 'Read returned no selection; focus=' + $focus
        $script:probeDone = $true
    }

    if ($script:probeDone) {
        $timer.Stop()
        $window.Close()
    }
})

$window.Add_ContentRendered({
    $helper = New-Object System.Windows.Interop.WindowInteropHelper($window)
    $script:handle = $helper.Handle
    $type = $asm.GetType('Qalam.SelectionReader')
    if ($null -eq $type) {
        $script:probeError = 'Qalam.SelectionReader type not found'
        $script:probeDone = $true
        $window.Close()
        return
    }
    $script:readMethod = $type.GetMethod('Read', [Reflection.BindingFlags]'NonPublic,Static')
    if ($null -eq $script:readMethod) {
        $script:probeError = 'SelectionReader.Read not found'
        $script:probeDone = $true
        $window.Close()
        return
    }
    $timer.Start()
})

[void]$window.ShowDialog()

if ($script:probeError) {
    Write-Output ('ERROR=' + $script:probeError)
    exit 1
}

Write-Output ('TEXT=' + $script:selectedText)
Write-Output ('CONTEXT=' + $script:selectedContext)

$ok = $script:selectedText -eq $phrase -and
      $script:selectedContext -match 'at school' -and
      $script:selectedContext -notmatch 'Unrelated' -and
      $script:selectedContext -notmatch [regex]::Escape($phrase)

if (-not $ok) {
    Write-Output 'RESULT=FAIL'
    exit 1
}
Write-Output 'RESULT=PASS'
