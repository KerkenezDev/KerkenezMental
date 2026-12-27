param(
    [string]$BuildDir = "native\build",
    [switch]$Clean
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$nativeSrc = Join-Path $repoRoot "native"
$fullBuildDir = Join-Path $repoRoot $BuildDir

if ($Clean -and (Test-Path $fullBuildDir)) {
    Remove-Item $fullBuildDir -Recurse -Force
}

$hasCl = [bool](Get-Command cl.exe -ErrorAction SilentlyContinue)
$hasNinja = [bool](Get-Command ninja.exe -ErrorAction SilentlyContinue)

if ($hasCl) {
    $genArgs = @("-S", $nativeSrc, "-B", $fullBuildDir, "-DCMAKE_BUILD_TYPE=Release")
    if ($hasNinja) { $genArgs += @("-G", "Ninja") }
} elseif ($hasNinja) {
    $genArgs = @("-S", $nativeSrc, "-B", $fullBuildDir, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release")
} else {
    $genArgs = @("-S", $nativeSrc, "-B", $fullBuildDir, "-G", "MinGW Makefiles", "-DCMAKE_BUILD_TYPE=Release")
}

Write-Host "Configuring unified native KerkenezMental.exe..." -ForegroundColor Cyan
& cmake @genArgs
if ($LASTEXITCODE -ne 0) { throw "CMake configure failed ($LASTEXITCODE)" }

Write-Host "Building KerkenezMental.exe..." -ForegroundColor Cyan
& cmake --build $fullBuildDir --config Release
if ($LASTEXITCODE -ne 0) { throw "CMake build failed ($LASTEXITCODE)" }

$exePath = Join-Path $fullBuildDir "bin\KerkenezMental.exe"
if (-not (Test-Path $exePath)) { throw "Missing expected binary: $exePath" }
$sizeKb = [Math]::Round((Get-Item $exePath).Length / 1KB, 1)
Write-Host "`nBuilt unified binary:" -ForegroundColor Green
Write-Host "  KerkenezMental.exe -> $sizeKb KB"

if (Get-Command objdump.exe -ErrorAction SilentlyContinue) {
    $imports = & objdump -p $exePath | Select-String "DLL Name:" | ForEach-Object { ($_ -replace ".*DLL Name:\s*", "").Trim() }
    Write-Host "    DLL imports: $($imports -join ', ')"
    $bad = $imports | Where-Object {
        $_ -match "^(libgcc|libstdc\+\+|libwinpthread|libmcfgthread|msvcrt|vcruntime|msvcp)" -or
        $_ -match "^(d2d1|dwrite|dwmapi|bcrypt|comctl32)\.dll$"
    }
    if ($bad) {
        throw "KerkenezMental.exe has forbidden non-OS or eager-loaded DLL imports: $($bad -join ', ')"
    }
}
