<#
  Kortom installeren op deze laptop. Geen Python of .NET nodig: alles zit in de map app\.
    install.cmd                  dubbelklik (installeren of bijwerken)
    install.ps1 -Uninstall       verwijderen (lessen in Documenten\Kortom blijven staan)
  Opties voor tests: -InstallDir <map>  -NoShortcuts  -NoKey
  Automatisch bijwerken (door Kortom zelf): -WaitPid <proces> wacht tot Kortom gesloten is; -Start start het daarna opnieuw
#>
param(
    [switch]$Uninstall,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Kortom'),
    [switch]$NoShortcuts,
    [switch]$NoKey,
    [int]$WaitPid = 0,
    [switch]$Start
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$shortcutDirs = @([Environment]::GetFolderPath('Desktop'), (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'))

function Write-Step($t) { Write-Host "`n> $t" -ForegroundColor Cyan }

# Hernoemen met enkele nieuwe pogingen: een virusscanner of de indexering houdt net gekopieerde bestanden soms even vast.
function Rename-Retry($path, $leaf) {
    for ($i = 1; ; $i++) {
        try { Rename-Item $path $leaf -ErrorAction Stop; return }
        catch { if ($i -ge 10) { throw }; Start-Sleep -Milliseconds 700 }
    }
}

if ($Uninstall) {
    Write-Step 'Kortom verwijderen'
    # nooit geforceerd afsluiten: een lopende opname zou verloren gaan
    while (Get-Process Kortom -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir*" }) {
        Read-Host 'Kortom is nog open. Sluit Kortom en druk dan Enter (Ctrl+C breekt af)'
    }
    if (-not $NoShortcuts) {
        foreach ($d in $shortcutDirs) {
            $l = Join-Path $d 'Kortom.lnk'
            if ((Test-Path $l) -and ((New-Object -ComObject WScript.Shell).CreateShortcut($l).TargetPath -like "$InstallDir*")) { Remove-Item $l }
        }
    }
    if (Test-Path $InstallDir) {
        Set-Location $env:TEMP
        Remove-Item -Recurse -Force $InstallDir
        Write-Host "Verwijderd: $InstallDir"
    }
    Write-Host 'Je lessen in Documenten\Kortom en je instellingen (%LOCALAPPDATA%\Kortom) zijn NIET verwijderd.'
    Write-Host 'De Gemini-sleutel (GEMINI_API_KEY) blijft staan: Notulist gebruikt dezelfde.'
    Write-Host "`nKortom is verwijderd." -ForegroundColor Green
    exit 0
}

$InstallDir = $InstallDir.TrimEnd('\')
if ($WaitPid) {
    # automatisch bijwerken: niemand kijkt mee, dus alles in een logboek naast de download
    Start-Transcript -Path (Join-Path (Split-Path -Parent (Split-Path -Parent $here)) 'install.log') -Force | Out-Null
}
$ver = ((Get-Item (Join-Path $here 'app\Kortom.exe')).VersionInfo.ProductVersion -split '\+')[0]
Write-Host "Kortom $ver installeren" -ForegroundColor Green
if ([Environment]::OSVersion.Version.Build -lt 19041) {
    Write-Host 'Kortom vraagt Windows 10 versie 2004 of nieuwer.' -ForegroundColor Red
    exit 1
}

# 1. Bestanden kopiëren (een draaiende Kortom eerst sluiten)
Write-Step "Bestanden kopiëren naar $InstallDir"
if ($WaitPid) {
    # Kortom startte deze installatie: wachten tot het gesloten is (een opname kan nog uren lopen)
    $p = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
    if ($p) { $p.WaitForExit() }
    Start-Sleep 1
}
$running = Get-Process Kortom -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir\*" }
if ($running -and $WaitPid) {
    # een tweede venster van Kortom is nog open: niet afsluiten (er kan een opname lopen); de volgende keer opnieuw
    Write-Host 'Kortom is nog open in een ander venster: bijwerken uitgesteld.'
    Stop-Transcript | Out-Null
    exit 2
}
# nooit geforceerd afsluiten: lopend werk (een opname, audio die nog niet op schijf staat) zou verloren gaan
while (Get-Process Kortom -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir\*" }) {
    Read-Host 'Kortom is nog open. Rond je werk af, sluit Kortom en druk dan Enter (Ctrl+C breekt de installatie af)'
    Start-Sleep 1
}
# Eerst volledig naast de oude versie kopiëren en nakijken; pas dan wisselen. Mislukt er iets, dan blijft (of komt) de
# vorige versie terug, zodat Kortom altijd startbaar blijft (naar Notulist 2.11.2).
$new = "$InstallDir.nieuw"
$old = "$InstallDir.vorige"
foreach ($d in $new, $old, "$InstallDir.oud") { if (Test-Path $d) { Remove-Item -Recurse -Force $d } }
New-Item -ItemType Directory -Force $new | Out-Null
Copy-Item (Join-Path $here 'app\*') $new -Recurse -Force
foreach ($f in 'install.ps1', 'uninstall.cmd', 'LEESMIJ.txt') { Copy-Item (Join-Path $here $f) $new -Force }
$want = (Get-ChildItem (Join-Path $here 'app') -Recurse -File).Count
$got = (Get-ChildItem $new -Recurse -File | Where-Object { $_.DirectoryName -ne $new -or $_.Name -notin 'install.ps1', 'uninstall.cmd', 'LEESMIJ.txt' }).Count
if (-not (Test-Path (Join-Path $new 'Kortom.exe')) -or $got -lt $want) {
    Remove-Item -Recurse -Force $new -ErrorAction SilentlyContinue
    throw "Kopiëren onvolledig ($got van $want bestanden); de vorige versie blijft staan."
}
if (Test-Path $InstallDir) {
    try { Rename-Retry $InstallDir (Split-Path -Leaf $old) }
    catch {
        Remove-Item -Recurse -Force $new -ErrorAction SilentlyContinue
        throw "De huidige versie is nog in gebruik ($($_.Exception.Message)). Sluit Kortom en probeer opnieuw; er is niets gewijzigd."
    }
}
try { Rename-Retry $new (Split-Path -Leaf $InstallDir) }
catch {
    if (Test-Path $old) { Rename-Retry $old (Split-Path -Leaf $InstallDir) }
    throw "Vervangen mislukt ($_); de vorige versie is teruggezet."
}
# De vorige versie blijft als ".vorige" staan tot de nieuwe goed opgestart is (Kortom ruimt ze dan zelf op).
# Zonder -Start (installatie met de hand) kijkt niemand of de nieuwe start: dan mag ze meteen weg.
if (-not $Start -and (Test-Path $old)) { Remove-Item -Recurse -Force $old -ErrorAction SilentlyContinue }
Write-Host ("{0} bestanden" -f (Get-ChildItem $InstallDir -Recurse -File).Count)

# 2. Snelkoppelingen
if (-not $NoShortcuts) {
    Write-Step 'Snelkoppelingen maken'
    $shell = New-Object -ComObject WScript.Shell
    foreach ($dir in $shortcutDirs) {
        $lnk = $shell.CreateShortcut((Join-Path $dir 'Kortom.lnk'))
        $lnk.TargetPath = Join-Path $InstallDir 'Kortom.exe'
        $lnk.WorkingDirectory = $InstallDir
        $lnk.IconLocation = (Join-Path $InstallDir 'Kortom.exe') + ',0'
        $lnk.Description = 'Kortom: les opnemen, transcriberen en samenvatten'
        $lnk.Save()
        Write-Host "  $dir\Kortom.lnk"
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

if ($Start) {
    Write-Host "`nKlaar! Kortom $ver start opnieuw." -ForegroundColor Green
    # De vorige versie terugzetten en starten. Mislukt het terugzetten halverwege, dan komt de nieuwe versie terug op
    # haar plaats, zodat er altijd een Kortom in de installatiemap staat. Automatisch bijwerken loopt zonder venster:
    # alles staat in install.log.
    function Restore-Previous([string]$why) {
        Write-Host "$why; de vorige versie wordt teruggezet." -ForegroundColor Yellow
        $bad = "$InstallDir.mislukt"
        try {
            if (Test-Path $bad) { Remove-Item -Recurse -Force $bad }
            if (Test-Path $InstallDir) { Rename-Retry $InstallDir (Split-Path -Leaf $bad) }
            Rename-Retry $old (Split-Path -Leaf $InstallDir)
        } catch {
            if (-not (Test-Path $InstallDir) -and (Test-Path $bad)) {
                try { Rename-Retry $bad (Split-Path -Leaf $InstallDir) } catch { }
            }
            Write-Host "Terugzetten mislukt ($($_.Exception.Message)). De vorige versie staat nog in $old." -ForegroundColor Red
            if ($WaitPid) { Stop-Transcript | Out-Null }
            exit 1
        }
        try { Start-Process (Join-Path $InstallDir 'Kortom.exe') -WorkingDirectory $InstallDir } catch { }
        Write-Host 'De update is niet gelukt; Kortom werkt verder met de vorige versie.'
        if ($WaitPid) { Stop-Transcript | Out-Null }
        exit 1
    }
    # start de nieuwe versie niet (Windows weigert ze, of ze sluit binnen 10 s af), dan de vorige terugzetten
    $np = $null
    try { $np = Start-Process (Join-Path $InstallDir 'Kortom.exe') -WorkingDirectory $InstallDir -PassThru }
    catch {
        if (Test-Path $old) { Restore-Previous "De nieuwe versie kan niet gestart worden ($($_.Exception.Message))" }
        throw
    }
    if ($np.WaitForExit(10000) -and (Test-Path $old)) {
        Restore-Previous "De nieuwe versie start niet (code $($np.ExitCode))"
    }
} else {
    Write-Host "`nKlaar! Start Kortom via de snelkoppeling op het bureaublad of in het Startmenu." -ForegroundColor Green
}
if ($WaitPid) { Stop-Transcript | Out-Null }
