param(
    [switch]$WipeVaultAndModels,
    [switch]$Force
)

$ErrorActionPreference = "Stop"

Write-Host "Stopping KerkenezMental processes..." -ForegroundColor Cyan
$hostCandidate = Join-Path (Split-Path -Parent $PSScriptRoot) "KerkenezMental.exe"
if (Test-Path $hostCandidate) {
    try { & $hostCandidate --daemon-stop | Out-Null } catch {}
    Start-Sleep -Milliseconds 300
}
foreach ($name in @("KerkenezMental.Daemon", "KerkenezMental.Overlay", "KerkenezMental.App", "KerkenezMental")) {
    Get-Process -Name $name -ErrorAction SilentlyContinue | ForEach-Object {
        try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch {}
    }
}

$startupLnk = Join-Path ([Environment]::GetFolderPath("Startup")) "KerkenezMental.lnk"
if (Test-Path $startupLnk) {
    Remove-Item $startupLnk -Force
    Write-Host "Removed Startup shortcut: $startupLnk"
}

$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (Get-ItemProperty -Path $runKey -Name "KerkenezMentalDaemon" -ErrorAction SilentlyContinue) {
    Remove-ItemProperty -Path $runKey -Name "KerkenezMentalDaemon" -ErrorAction SilentlyContinue
    Write-Host "Removed Windows startup registry entry: KerkenezMentalDaemon"
}

foreach ($regKey in @(
    "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\KerkenezMental",
    "HKCU:\Software\Kerkenez\Mental"
)) {
    if (Test-Path $regKey) {
        Remove-Item -Path $regKey -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "Removed registry key: $regKey"
    }
}

$startMenuDir = Join-Path ([Environment]::GetFolderPath("Programs")) "Kerkenez"
$startMenuLnk = Join-Path $startMenuDir "Kerkenez Mental.lnk"
$desktopLnk = Join-Path ([Environment]::GetFolderPath("DesktopDirectory")) "Kerkenez Mental.lnk"
foreach ($lnk in @($startMenuLnk, $desktopLnk)) {
    if (Test-Path $lnk) {
        Remove-Item $lnk -Force -ErrorAction SilentlyContinue
        Write-Host "Removed shortcut: $lnk"
    }
}
if ((Test-Path $startMenuDir) -and -not (Get-ChildItem $startMenuDir -Force -ErrorAction SilentlyContinue)) {
    Remove-Item $startMenuDir -Force -ErrorAction SilentlyContinue
    Write-Host "Removed empty Start Menu folder: $startMenuDir"
}

if ($WipeVaultAndModels) {
    $vaultDir = Join-Path ([Environment]::GetFolderPath("ApplicationData")) "Kerkenez\mental"
    $engineDir = Join-Path ([Environment]::GetFolderPath("LocalApplicationData")) "Programs\Kerkenez\EvaluationEngine"

    if (-not $Force) {
        Write-Warning "This will PERMANENTLY DELETE:"
        Write-Warning "  Vault & config: $vaultDir"
        Write-Warning "  Local model:    $engineDir"
        $answer = Read-Host "Type WIPE to confirm permanent deletion"
        if ($answer -cne "WIPE") {
            Write-Host "Aborted — vault data and models preserved." -ForegroundColor Yellow
            exit 0
        }
    }

    foreach ($target in @($vaultDir, $engineDir)) {
        if (Test-Path $target) {
            Remove-Item $target -Recurse -Force
            Write-Host "Deleted: $target" -ForegroundColor Green
        }
    }
} else {
    Write-Host "Uninstall complete. Local vault data and EvaluationEngine models were preserved." -ForegroundColor Green
    Write-Host "Pass -WipeVaultAndModels to permanently remove them."
}
