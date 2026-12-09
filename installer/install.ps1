<#
  Notulist Les installeren op deze laptop. Geen Python of .NET nodig: alles zit in de map app\.
    install.cmd                  dubbelklik (installeren of bijwerken)
    install.ps1 -Uninstall       verwijderen (lessen in Documenten\Notulist Les blijven staan)
  Opties voor tests: -InstallDir <map>  -NoShortcuts  -NoKey
#>
param(
    [switch]$Uninstall,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Notulist Les'),
    [switch]$NoShortcuts,
    [switch]$NoKey
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$shortcutDirs = @([Environment]::GetFolderPath('Desktop'), (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'))

function Write-Step($t) { Write-Host "`n> $t" -ForegroundColor Cyan }

if ($Uninstall) {
    Write-Step 'Notulist Les verwijderen'
    Get-Process NotulistLes -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir*" } | Stop-Process -Force
    if (-not $NoShortcuts) {
        foreach ($d in $shortcutDirs) {
            $l = Join-Path $d 'Notulist Les.lnk'
            if ((Test-Path $l) -and ((New-Object -ComObject WScript.Shell).CreateShortcut($l).TargetPath -like "$InstallDir*")) { Remove-Item $l }
        }
    }
    if (Test-Path $InstallDir) {
        Set-Location $env:TEMP
        Remove-Item -Recurse -Force $InstallDir
        Write-Host "Verwijderd: $InstallDir"
    }
    Write-Host 'Je lessen in Documenten\Notulist Les en je instellingen (%LOCALAPPDATA%\Notulist Les) zijn NIET verwijderd.'
    Write-Host 'De Gemini-sleutel (GEMINI_API_KEY) blijft staan: Notulist gebruikt dezelfde.'
    Write-Host "`nNotulist Les is verwijderd." -ForegroundColor Green
    exit 0
}

$ver = (Get-Item (Join-Path $here 'app\NotulistLes.exe')).VersionInfo.ProductVersion
Write-Host "Notulist Les $ver installeren" -ForegroundColor Green
if ([Environment]::OSVersion.Version.Build -lt 19041) {
    Write-Host 'Notulist Les vraagt Windows 10 versie 2004 of nieuwer.' -ForegroundColor Red
    exit 1
}

# 1. Bestanden kopiëren (een draaiende Notulist Les eerst sluiten)
Write-Step "Bestanden kopiëren naar $InstallDir"
$running = Get-Process NotulistLes -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir*" }
if ($running) {
    Read-Host 'Notulist Les is nog open. Sluit het venster en druk dan Enter'
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep 1
}
if (Test-Path $InstallDir) { Remove-Item -Recurse -Force $InstallDir }
New-Item -ItemType Directory -Force $InstallDir | Out-Null
Copy-Item (Join-Path $here 'app\*') $InstallDir -Recurse -Force
foreach ($f in 'install.ps1', 'uninstall.cmd', 'LEESMIJ.txt') { Copy-Item (Join-Path $here $f) $InstallDir -Force }
Write-Host ("{0} bestanden" -f (Get-ChildItem $InstallDir -Recurse -File).Count)

# 2. Snelkoppelingen
if (-not $NoShortcuts) {
    Write-Step 'Snelkoppelingen maken'
    $shell = New-Object -ComObject WScript.Shell
    foreach ($dir in $shortcutDirs) {
        $lnk = $shell.CreateShortcut((Join-Path $dir 'Notulist Les.lnk'))
        $lnk.TargetPath = Join-Path $InstallDir 'NotulistLes.exe'
        $lnk.WorkingDirectory = $InstallDir
        $lnk.IconLocation = (Join-Path $InstallDir 'NotulistLes.exe') + ',0'
        $lnk.Description = 'Notulist Les: les opnemen, transcriberen en samenvatten'
        $lnk.Save()
        Write-Host "  $dir\Notulist Les.lnk"
    }
}

# 3. Gemini API-sleutel
if (-not $NoKey) {
    Write-Step 'Gemini API-sleutel (nodig voor de transcriptie en de samenvatting)'
    if ([Environment]::GetEnvironmentVariable('GEMINI_API_KEY', 'User')) {
        Write-Host 'Er is al een sleutel ingesteld (GEMINI_API_KEY).'
    } else {
        Write-Host 'Maak een sleutel op https://aistudio.google.com/apikey'
        Write-Host 'Zet facturering aan op dat project: in het gratis abonnement gebruikt Google je audio en lesmateriaal om zijn producten te verbeteren.'
        $sec = Read-Host 'Plak hier je Gemini-sleutel (of druk Enter om over te slaan)' -AsSecureString
        $key = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))
        if ($key.Trim()) {
            [Environment]::SetEnvironmentVariable('GEMINI_API_KEY', $key.Trim(), 'User')
            Write-Host 'Sleutel opgeslagen voor deze Windows-gebruiker.'
        } else {
            Write-Host 'Overgeslagen. Je kunt hem later invullen bij Instellingen (tandwiel rechtsboven).' -ForegroundColor Yellow
        }
    }
}

Write-Host "`nKlaar! Start Notulist Les via de snelkoppeling op het bureaublad of in het Startmenu." -ForegroundColor Green
