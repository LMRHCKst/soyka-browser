param(
    [string]$OutDir = "docs\screenshots",
    [string]$TitleLike = "Soyka"
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing

Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class UiWin
{
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int cmd);
}
'@

function Get-AppWindow {
    Get-Process |
        Where-Object { $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle -like "*$TitleLike*" } |
        Select-Object -First 1
}

function Focus-App {
    $proc = Get-AppWindow
    if (-not $proc) { throw "app window not found" }
    [UiWin]::ShowWindow($proc.MainWindowHandle, 9) | Out-Null
    [UiWin]::BringWindowToTop($proc.MainWindowHandle) | Out-Null
    [UiWin]::SetForegroundWindow($proc.MainWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 350
    return $proc
}

function Send-Keys {
    param([string]$Keys, [int]$WaitMs = 500)
    [System.Windows.Forms.SendKeys]::SendWait($Keys)
    Start-Sleep -Milliseconds $WaitMs
}

function Send-Text {
    param([string]$Text, [int]$WaitMs = 400)
    Set-Clipboard -Value $Text
    [System.Windows.Forms.SendKeys]::SendWait("^v")
    Start-Sleep -Milliseconds $WaitMs
}

function Save-Shot {
    param([string]$Name)
    $root = [System.IO.Path]::Combine((Get-Location).ProviderPath, $OutDir)
    New-Item -ItemType Directory -Force $root | Out-Null
    $path = Join-Path $root $Name
    & (Join-Path (Get-Location).ProviderPath 'tools\capture.ps1') -TitleLike $TitleLike -Out $path | Out-Null
    return $path
}

Write-Output "step1 focus"
Focus-App | Out-Null

Write-Output "step2 ctrl+t"
Send-Keys "^t" 2000
Save-Shot "ui-01-newtab.png" | Out-Null

Write-Output "step3 ctrl+l + habr"
Send-Keys "^l" 400
Send-Text "habr.com" 300
Send-Keys "{ENTER}" 9000
Save-Shot "ui-02-habr.png" | Out-Null

Write-Output "step4 history panel"
Send-Keys "^h" 1200
Save-Shot "ui-03-history.png" | Out-Null
Send-Keys "{ESC}" 300

Write-Output "step5 palette"
Send-Keys "^k" 700
$paletteText = [char]0x0441 + [char]0x043A + [char]0x0440 + [char]0x0438 + [char]0x043D
Send-Text $paletteText 600
Save-Shot "ui-04-palette.png" | Out-Null
Send-Keys "{ESC}" 400

Write-Output "step6 find"
Send-Keys "^f" 500
$findText = [char]0x0425 + [char]0x0430 + [char]0x0431 + [char]0x0440
Send-Text $findText 1000
Save-Shot "ui-05-find.png" | Out-Null
Send-Keys "{ESC}" 400

Write-Output "step7 screenshot"
Send-Keys "^+s" 3500
Save-Shot "ui-06-shot.png" | Out-Null

Write-Output "done"
Get-ChildItem ([System.IO.Path]::Combine((Get-Location).ProviderPath, $OutDir)) -Filter 'ui-*.png' |
    Select-Object Name, Length | Format-Table -AutoSize | Out-String
