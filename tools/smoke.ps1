param(
    [int]$Port = 8484,
    [string]$OutDir = "docs\screenshots",
    [string]$Title = "Soyka"
)

$ErrorActionPreference = 'Stop'
$base = "http://127.0.0.1:$Port"

function Api([string]$path) { (& curl.exe -s --max-time 20 ($base + $path)) -join "" }
function Cmd([string]$name) { Api "/cmd?name=$name" | Out-Null }
function State { (Api "/state") | ConvertFrom-Json }
function Js([string]$code) {
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($code))
    Api "/js?code=$([Uri]::EscapeDataString($b64))"
}
function Shot([string]$name) {
    $root = [System.IO.Path]::Combine((Get-Location).ProviderPath, $OutDir)
    New-Item -ItemType Directory -Force $root | Out-Null
    & (Join-Path (Get-Location).ProviderPath 'tools\capture.ps1') -TitleLike $script:Title -Out (Join-Path $root $name) | Out-Null
}

$script:Title = $Title

Write-Output "== start state"
$s = State
Write-Output ("tabs=" + $s.tabs.Count + " active=" + $s.active)

Write-Output "== synthetic ctrl+t inside page"
$key = "document.dispatchEvent(new KeyboardEvent('keydown',{key:'t',ctrlKey:true,bubbles:true,cancelable:true})); 'dispatched'"
Js $key | Out-Null
Start-Sleep -Milliseconds 2500
$s = State
Write-Output ("tabs=" + $s.tabs.Count)

Write-Output "== palette"
Cmd "palette"
Start-Sleep -Milliseconds 900
Shot "ui-04-palette.png"
Cmd "palette-off"
Start-Sleep -Milliseconds 300

Write-Output "== history panel"
Cmd "history"
Start-Sleep -Milliseconds 900
Shot "ui-03-history.png"
Cmd "panel-off"
Start-Sleep -Milliseconds 300

Write-Output "== find bar"
Cmd "find"
Start-Sleep -Milliseconds 600
Shot "ui-05-find.png"
Cmd "find-off"
Start-Sleep -Milliseconds 300

Write-Output "== navigate to habr"
Js "location.href='https://habr.com/ru/'; 'go'" | Out-Null
Start-Sleep -Seconds 10
$s = State
Write-Output ("url=" + $s.url + " blocked=" + $s.blocked)
Shot "ui-02-habr.png"

Write-Output "== page screenshot"
Cmd "screenshot"
Start-Sleep -Seconds 3
Shot "ui-06-shot.png"

Write-Output "== state after"
$s = State
$s | ConvertTo-Json -Depth 4
