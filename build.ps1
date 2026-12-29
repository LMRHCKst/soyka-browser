param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$SkipRust
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

function Invoke-Step([string]$title, [scriptblock]$body) {
    Write-Host "==> $title"
    & $body
    if ($LASTEXITCODE -ne 0) {
        throw "Step failed: $title (exit $LASTEXITCODE)"
    }
}

if (-not $SkipRust) {
    # Сначала ищем настоящий cargo в тулчейнах, а не rustup-шим: шим без
    # настроенного default toolchain падает с "no default is configured".
    $candidates = @()
    $toolchainRoots = @(
        (Join-Path $env:USERPROFILE '.rustup\toolchains'),
        (Join-Path $env:LOCALAPPDATA 'XSEmu\runners\_toolchains\rustup\toolchains')
    )
    foreach ($dir in $toolchainRoots) {
        if (Test-Path $dir) {
            $candidates += Get-ChildItem $dir -Directory -ErrorAction SilentlyContinue |
                Sort-Object @{ Expression = { if ($_.Name -like 'stable*') { 0 } else { 1 } } }, Name |
                ForEach-Object { Join-Path $_.FullName 'bin\cargo.exe' }
        }
    }
    $candidates += (Join-Path $env:USERPROFILE '.cargo\bin\cargo.exe')
    $candidates += (Join-Path $env:LOCALAPPDATA 'Programs\Rust\bin\cargo.exe')
    $candidates += (Join-Path $env:ProgramFiles 'Rust\bin\cargo.exe')
    if ($env:CARGO_HOME) { $candidates += (Join-Path $env:CARGO_HOME 'bin\cargo.exe') }

    $cargo = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $cargo) {
        $cargo = Get-Command cargo -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
    }
    if (-not $cargo) {
        $found = Get-ChildItem -Path $env:LOCALAPPDATA -Filter 'cargo.exe' -Recurse -Depth 6 -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\_toolchains\\cargo\\bin\\' } |
            Select-Object -First 1 -ExpandProperty FullName
        if ($found) { $cargo = $found }
    }
    if (-not $cargo) {
        throw 'cargo not found in PATH or common toolchain folders. Install Rust (https://rustup.rs) or run with -SkipRust if the native DLL is already built.'
    }

    $cargoNorm = $cargo -replace '/', '\'
    $cargoDir = Split-Path -Parent $cargoNorm
    if ($env:PATH -notlike "*$cargoDir*") { $env:PATH = "$cargoDir;$env:PATH" }
    if ($cargoNorm -match '^(.*\\_toolchains)\\rustup\\toolchains\\') {
        $tcRoot = $Matches[1]
        if (Test-Path (Join-Path $tcRoot 'rustup')) { $env:RUSTUP_HOME = Join-Path $tcRoot 'rustup' }
        if (Test-Path (Join-Path $tcRoot 'cargo')) { $env:CARGO_HOME = Join-Path $tcRoot 'cargo' }
    }
    elseif ($cargoNorm -match '^(.*\\.rustup)\\toolchains\\') {
        $env:RUSTUP_HOME = $Matches[1]
    }
    Write-Host "cargo: $cargo"

    Invoke-Step 'cargo build (Rust filter engine)' {
        & $cargo build --release --locked --manifest-path native\soyka-filters\Cargo.toml
    }
}

Invoke-Step "dotnet build Soyka ($Configuration)" {
    dotnet build src\Soyka.App\Soyka.App.csproj -c $Configuration --nologo
}

if (-not $SkipTests) {
    Invoke-Step "dotnet test Core ($Configuration)" {
        dotnet test src\Soyka.Core.Tests\Soyka.Core.Tests.csproj -c $Configuration --nologo
    }
}

Write-Host "Build complete ($Configuration)."
