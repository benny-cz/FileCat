param([string]$Plan = 'C:\Users\fcqa\FileCat-video\video2-plan.json')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class FCVideoWin {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
}
'@
$planData = Get-Content -LiteralPath $Plan -Raw | ConvertFrom-Json
$process = Get-Process -Id $planData.pid
$window = if ($planData.windowHandle) { [IntPtr][long]$planData.windowHandle } else { $process.MainWindowHandle }
if ($window -eq [IntPtr]::Zero) { throw 'FileCat main window was not found' }
if ($planData.maximize) { [FCVideoWin]::ShowWindow($window, 3) | Out-Null }
if ($planData.activate -ne $false) { [FCVideoWin]::SetForegroundWindow($window) | Out-Null }
Start-Sleep -Milliseconds 400
foreach ($action in $planData.actions) {
    if ($action.type -eq 'wait') { Start-Sleep -Milliseconds $action.ms }
    elseif ($action.type -eq 'click') {
        $rect = New-Object FCVideoWin+RECT
        [FCVideoWin]::GetWindowRect($window, [ref]$rect) | Out-Null
        [FCVideoWin]::SetCursorPos(($rect.Left + $action.x), ($rect.Top + $action.y)) | Out-Null
        Start-Sleep -Milliseconds 100
        [FCVideoWin]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
        [FCVideoWin]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 250
    }
    elseif ($action.type -eq 'doubleclick') {
        $rect = New-Object FCVideoWin+RECT
        [FCVideoWin]::GetWindowRect($window, [ref]$rect) | Out-Null
        [FCVideoWin]::SetCursorPos(($rect.Left + $action.x), ($rect.Top + $action.y)) | Out-Null
        foreach ($i in 1..2) {
            [FCVideoWin]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
            [FCVideoWin]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
            Start-Sleep -Milliseconds 80
        }
        Start-Sleep -Milliseconds 300
    }
    elseif ($action.type -eq 'key') { [Windows.Forms.SendKeys]::SendWait($action.value); Start-Sleep -Milliseconds 300 }
    elseif ($action.type -eq 'text') {
        [Windows.Forms.Clipboard]::SetText([string]$action.value)
        [Windows.Forms.SendKeys]::SendWait('^v')
        Start-Sleep -Milliseconds 350
    }
    elseif ($action.type -eq 'shot') {
        $rect = New-Object FCVideoWin+RECT
        [FCVideoWin]::GetWindowRect($window, [ref]$rect) | Out-Null
        $bitmap = New-Object Drawing.Bitmap(($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top))
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size)
        $bitmap.Save($action.path, [Drawing.Imaging.ImageFormat]::Png)
        $graphics.Dispose()
        $bitmap.Dispose()
    }
    else { throw "Unknown action: $($action.type)" }
}
