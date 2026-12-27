param(
    [string]$TitleLike = "Сойка",
    [string]$Out = "docs\screenshots\shot.png",
    [int]$WaitMs = 0,
    [switch]$PrintWindowOnly
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class WinCap
{
    public delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT rect, int size);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    public static IntPtr Find(string titleLike, int processId)
    {
        IntPtr found = IntPtr.Zero;

        EnumProc handler = delegate (IntPtr hwnd, IntPtr lParam)
        {
            if (!IsWindowVisible(hwnd)) return true;
            int length = GetWindowTextLength(hwnd);
            if (length == 0) return true;

            StringBuilder sb = new StringBuilder(length + 1);
            GetWindowText(hwnd, sb, sb.Capacity);
            string title = sb.ToString();

            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (processId != 0 && pid != (uint)processId) return true;
            if (title.IndexOf(titleLike, StringComparison.OrdinalIgnoreCase) < 0) return true;

            found = hwnd;
            return false;
        };

        EnumWindows(handler, IntPtr.Zero);
        return found;
    }
}
'@

if ($WaitMs -gt 0) { Start-Sleep -Milliseconds $WaitMs }

$appProcess = Get-Process -Name Soyka -ErrorAction SilentlyContinue | Select-Object -First 1
$processId = if ($appProcess) { $appProcess.Id } else { 0 }

$hwnd = [IntPtr]::Zero
for ($i = 0; $i -lt 12 -and $hwnd -eq [IntPtr]::Zero; $i++) {
    $hwnd = [WinCap]::Find($TitleLike, $processId)
    if ($hwnd -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 400 }
}

if ($hwnd -eq [IntPtr]::Zero) { throw "окно '$TitleLike' не найдено" }

[WinCap]::ShowWindow($hwnd, 9) | Out-Null
[WinCap]::BringWindowToTop($hwnd) | Out-Null
[WinCap]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Milliseconds 700

$rect = New-Object WinCap+RECT
if ([WinCap]::DwmGetWindowAttribute($hwnd, 9, [ref]$rect, 16) -ne 0) {
    [WinCap]::GetWindowRect($hwnd, [ref]$rect) | Out-Null
}

$w = $rect.Right - $rect.Left
$h = $rect.Bottom - $rect.Top
if ($w -le 0 -or $h -le 0) { throw "нулевой размер окна" }

$Out = if ([System.IO.Path]::IsPathRooted($Out)) { $Out }
       else { [System.IO.Path]::Combine((Get-Location).ProviderPath, $Out) }
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null

$bmp = New-Object System.Drawing.Bitmap $w, $h

if ($PrintWindowOnly) {
    $gfx = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $gfx.GetHdc()
    [WinCap]::PrintWindow($hwnd, $hdc, 2) | Out-Null
    $gfx.ReleaseHdc($hdc)
    $gfx.Dispose()
}
else {
    $gfx = [System.Drawing.Graphics]::FromImage($bmp)
    $gfx.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size $w, $h))
    $gfx.Dispose()
}

$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

"$Out  ${w}x${h}  at=$($rect.Left),$($rect.Top)"
