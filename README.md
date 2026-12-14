# Kortom (WinUI 3)

> Waarom Kortom? Omdat het woord zelf al de belofte is: "kortom" is precies wat je zegt vlak voor je iets samenvat.
> Twee uur les, en dan: kortom, dit moet je weten.

Windows-app (C#, WinUI 3, .NET 9) voor leerlingen en studenten: neemt een les op, maakt er met Google Gemini een
transcriptie van en schrijft een **les-samenvatting** om mee te studeren, als Word-document. Het lesmateriaal van de
leerkracht (PowerPoint, pdf, Word, foto's van het bord) gaat mee naar Gemini en wordt in de samenvatting verwerkt.

Gebaseerd op [Notulist](https://github.com/tomvercauteren77-cmd/notulist-winui) 2.8.5 (commit `51c47e8`), de app
voor vergaderingen. Alles voor meerdere sprekers (stemvoorbeelden, aanwezigen, sprekernamen, computergeluid, agenda,
acties, reeksen) en Claude is eruit gehaald: Kortom gebruikt alleen Gemini.

- Gebruikershandleiding: `Kortom\Assets\Help.md` (in de app: F1 of **?**)
- Installatie: `installer\LEESMIJ.txt`

Vraag altijd eerst aan de leerkracht of je de les mag opnemen.

## Wat het doet

- **Vak** kiezen (bewerkbare lijst, `config.json` › `subjects`). Per vak worden leerkracht en vaktermen onthouden
  (`per_subject`). Het vak geeft de samenvatting een aanwijzing mee (`Core\Subjects.cs`): formules en uitgewerkte
  voorbeelden bij wiskunde en wetenschappen, een tijdlijn bij geschiedenis, een woordenlijst in de doeltaal bij talen.
  Taalvakken worden in beide talen getranscribeerd.
- **Taal van de les** per vak (`per_subject` › `language`): standaard `auto`, Nederlands of Engels, ook door elkaar;
  de samenvatting is standaard Nederlands (`output_language` = `nl`), met Engelse vaktermen behouden of dubbel
  ("objectgeoriënteerd programmeren (object oriented programming)"); `""` = in de taal van de les.
- **Vaktaal voorspellen** (`Lesson.PredictTerms`, snel model): bij de start, en opnieuw als materiaal, onderwerp of taal
  verandert, voorspelt Gemini 30 tot 80 vaktermen uit vak, onderwerp, niveau, taal en lesmateriaal (tekst van dia's,
  Word, kleine pdf's en foto's, zonder PowerPoint en zonder opladen: `Materials.TermsParts`). Die gaan als hulp mee in
  elke transcriptie-opdracht (niet afgedwongen zoals de eigen vaktermen) en in de samenvatting. Bewaard in `info.json`
  (`verwachte_termen`, `verwacht_voor`).
- **Lesmateriaal** (`Core\Materials.cs`), toe te voegen voor, tijdens of na de les; gekopieerd naar `materiaal\`:
  - PowerPoint: met PowerPoint geïnstalleerd omgezet naar pdf via COM (eigen STA-thread, met time-out; een PowerPoint
    die de gebruiker al open had, blijft open). Zonder PowerPoint (of met `KORTOM_NO_POWERPOINT=1`): tekst,
    sprekersnotities en afbeeldingen per dia uit de pptx (afbeeldingen ontdubbeld, kleiner dan 8 KB overgeslagen,
    hoogstens 60). Verborgen dia's tellen niet mee.
  - Pdf en foto's gaan als bestand mee, Word en tekst als tekst. Een foto die tijdens de opname toegevoegd wordt,
    krijgt het tijdstip mee.
  - Samen tot 14 MB (hoogstens 6 MB per bestand) in de aanvraag zelf; de rest via de Gemini Files API (resumable
    upload, wachten tot het bestand verwerkt is).
- **★ Belangrijk** (F8): `[mm:ss] ★` in de notities; de samenvatting legt daar de nadruk op.
- **Les-samenvatting** (`Core\Prompts.cs`): In één oogopslag, Leerdoelen, Lesinhoud (met *(dia N)* en *(mondeling)*),
  Kernbegrippen (tabel), Voorbeelden en oefeningen, Dit benadrukte de leerkracht, Taken/toetsen/afspraken, Vragen uit
  de klas, Zelftest met antwoorden. Uitvoer: `lessamenvatting.md` en `Lessamenvatting - <titel>.docx`.
- Overgenomen uit Notulist: live-transcriptie per stuk, eindtranscriptie in groepen van 3 minuten, wachten bij
  netwerkuitval, herstel na een crash, terugluisteren, transcriptie bewerken of opnieuw laten maken, audiobestand
  verwerken, licht/donker, handleiding.

## Modellen

Standaard `gemini-2.5-flash` voor de live-tekst en `gemini-2.5-pro` voor de eindtranscriptie en de samenvatting
(aanpasbaar bij Instellingen). Sleutel: omgevingsvariabele `GEMINI_API_KEY` van de gebruiker, dezelfde als Notulist.
Zet facturering aan op het Google-project: in het gratis abonnement gebruikt Google de invoer om zijn producten te
verbeteren.

## Bestanden

| Wat | Waar |
|---|---|
| Lessen | `Documenten\Kortom\<jjjj-mm-dd uumm vak - onderwerp>\` |
| Instellingen | `%LOCALAPPDATA%\Kortom\config.json` |
| Logboek | `%LOCALAPPDATA%\Kortom\kortom.log` |

Een les-map bevat `info.json` (vak, leerkracht, niveau, materiaal, status), `stukken\`, `opname.wav`,
`transcriptie.md`, `notities.md`, `materiaal\` en de samenvatting. Kortom en Notulist delen geen instellingen of
mappen.

## Bouwen

```powershell
dotnet build Kortom\Kortom.csproj -c Debug -p:Platform=x64
```

Installatiepakket (`dist\Kortom-<versie>-win-x64.zip`, versie uit `Kortom.csproj`):

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

## Testen

Kerntest zonder venster, in testmodus (geen echte AI-aanroepen):

```powershell
$t = "$env:TEMP\nt"; New-Item -ItemType Directory -Force $t | Out-Null
$env:KORTOM_FAKE = "1"; $env:KORTOM_CONFIG = "$t\config.json"; $env:KORTOM_DATA = "$t\data"
dotnet run --project CoreTest -c Release -- $t
```

Met `KORTOM_NO_HARDWARE=1` worden de tests met microfoon en luidspreker overgeslagen (zo draait CI). De test met
PowerPoint naar pdf draait alleen als PowerPoint geïnstalleerd is. `CoreTest\testdata\pythagoras.pptx` is een kleine
testpresentatie (5 dia's, één verborgen, met notities en een afbeelding).

Echte les met Gemini (sleutel uit `GEMINI_API_KEY`, zonder `KORTOM_FAKE`):

```powershell
dotnet run --project CoreTest -c Release -- --live <testmap> <les.wav> CoreTest\testdata\pythagoras.pptx
```

Een andere les (bv. Engelstalig, zonder materiaal): `--vak=Economie "--onderwerp=Price elasticity" --woorden=`, en
eventueel `--taal=en`. De voorspelde vaktermen worden mee afgedrukt.

Dat drukt de transcriptie en de les-samenvatting af en kopieert het Word-document naar de testmap.

Omgevingsvariabelen voor tests: `KORTOM_FAKE`, `KORTOM_CONFIG`, `KORTOM_DATA`, `KORTOM_NO_HARDWARE`,
`KORTOM_NO_POWERPOINT`.

## Versies

- **1.0.1 Geen audio of transcriptie meer kwijt** (overgenomen uit Notulist 2.8.6): afsluiten tijdens de opname schrijft
  het lopende stuk (tot 30 s) nog weg. Lukt het wegschrijven van een stuk niet (schijf vol, map onbereikbaar), dan blijft
  het in het geheugen (`Lesson.SaveUnsaved`), wordt het opnieuw geprobeerd en staat er een waarschuwing in beeld; de
  eindverwerking wacht tot alles op schijf staat. De eindtranscriptie valt niet meer terug op live-tekst bij een fout in
  de instellingen (`AiException.Setup`) of als geen enkel deel lukte. `transcriptie.md` en de stukken worden atomair
  geschreven. Nieuw voor Kortom: `Gemini.Upload` blijft wachten bij een tijdelijke fout (429/5xx) tijdens de verwerking
  door Google en gebruikt alleen een verwerkt bestand.
- **1.0.0** eerste uitgave, gebaseerd op Notulist 2.8.5.
