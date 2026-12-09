# Kortom: handleiding

Kortom neemt een les op, maakt er een transcriptie van en schrijft daarna een **les-samenvatting** om mee te studeren, als Word-document. Het lesmateriaal van de leerkracht (PowerPoint, pdf, Word, foto's van het bord) wordt erin verwerkt. Alles gebeurt met Google Gemini.

Druk op F1 (of klik **?** rechtsboven) om deze handleiding te openen. Het **ⓘ**-knopje ernaast toont *Over Kortom*.

Vraag altijd eerst aan de leerkracht of je de les mag opnemen.

## Snel aan de slag

1. De eerste keer: klik rechtsboven op het tandwiel (**Instellingen**) en vul je Gemini API-sleutel in (zie *Instellingen*).
2. Kies bovenaan het **vak**, typ het **onderwerp van de les** en kies de **microfoon**.
3. Voeg het **lesmateriaal** toe: klik **Toevoegen…** of sleep de bestanden in het vak *Lesmateriaal*.
4. Klik **Les opnemen**. Leg de laptop zo dicht mogelijk bij de leerkracht.
5. Druk tijdens de les op **F8** (of **★ Belangrijk**) als de leerkracht iets benadrukt, en neem notities.
6. Klik **Les afsluiten**. Na een paar minuten staat de les-samenvatting klaar.
7. **Open in Word** opent het document; **Kopieer tekst** zet het op het klembord.

## Vak

Kies het vak in de lijst bovenaan, of typ een eigen vak. De lijst pas je aan bij *Instellingen*.

Per vak onthoudt Kortom wat je invult bij **Over de les**:

- **Leerkracht**: komt bovenaan de samenvatting.
- **Vaktermen en namen**: woorden die vaak voorkomen (één per regel), bv. *Pythagoras*, *hypotenusa*, *passé composé*. Gemini schrijft ze dan altijd zo.
- **Taal van de les**: *Nederlands of Engels (automatisch)* is de standaard. Gemini hoort zelf welke taal er gesproken wordt, ook als die wisselt (Engelse vaktermen of een Engelstalige gastspreker in een Nederlandstalige les). Kies *Engels* of *Nederlands* als een vak altijd in die taal gegeven wordt. De samenvatting is altijd in het Nederlands, ook bij een Engelstalige les. Vaktermen blijven dan in het Engels als ze zo gebruikt worden (*object oriented programming*), of je krijgt ze dubbel: *objectgeoriënteerd programmeren (object oriented programming)*, zeker de eerste keer en in de tabel met kernbegrippen. Zo herken je de woorden die de leerkracht gebruikte. Wil je de samenvatting in de taal van de les, kies dan bij *Instellingen* › *Taal van de les-samenvatting*: *Zelfde als de les*.

## Vaktaal voorspellen

Bij de start van de les voorspelt Gemini welke vaktermen en namen er waarschijnlijk zullen vallen. Het steunt daarvoor op het vak, het onderwerp, het niveau, de taal en het lesmateriaal (de tekst van de dia's, notities, Word, en kleine pdf's en foto's). Komt er tijdens de les materiaal bij, of pas je het onderwerp aan, dan voorspelt het opnieuw. Je ziet de lijst onder *Vaktermen en namen* (*Gemini verwacht ook ...*).

Die lijst helpt de transcriptie om moeilijke woorden juist te schrijven. Het verschil met je eigen *Vaktermen en namen*: je eigen woorden worden altijd zo gespeld; de voorspelde woorden zijn alleen een hulp en worden niet in de tekst gezet als ze niet uitgesproken worden. Hoe vollediger het onderwerp en het lesmateriaal, hoe beter de voorspelling: voeg de PowerPoint dus best toe vóór je begint.

Het **niveau** (bv. *3e middelbaar*, *1e bachelor*) geldt voor alle vakken. Gemini past de uitleg in de samenvatting erop aan.

Het vak stuurt ook de samenvatting: bij wiskunde en wetenschappen komen formules en uitgewerkte voorbeelden stap voor stap, bij geschiedenis een tijdlijn, bij talen een woordenlijst in de doeltaal met vertaling. Bij een taalvak (Frans, Engels, Duits, ...) wordt de les getranscribeerd zoals ze gesproken wordt, in beide talen.

## Lesmateriaal

Je kunt materiaal toevoegen voor, tijdens of na de les:

- **PowerPoint** (.pptx): met PowerPoint op de laptop worden de dia's omgezet naar pdf, zodat Gemini ook grafieken, schema's en formules ziet. Zonder PowerPoint gaan de tekst, de sprekersnotities en de afbeeldingen per dia mee. Verborgen dia's worden overgeslagen.
- **Pdf**: cursus, handboek, opgaven.
- **Word** (.docx) en **tekst** (.txt, .md).
- **Foto's** (.jpg, .png, ...): bv. van het bord of een blad uit de cursus. Een foto die je tijdens de opname toevoegt, krijgt het tijdstip mee, zodat Gemini weet bij welk deel van de les ze hoort.

De bestanden worden gekopieerd naar de map *materiaal* van de les; het origineel blijft staan. Met het kruisje haal je een bestand weer weg.

In de samenvatting verwijst Kortom naar de dia's (*dia 5*) en staat er *(mondeling)* bij wat de leerkracht vertelde maar niet op de dia's stond. Dat is vaak net het belangrijkste.

Grote bestanden (samen meer dan 14 MB) worden eerst opgeladen naar Google; dat duurt iets langer.

## Tijdens de les

- **★ Belangrijk** of **F8**: zet `[mm:ss] ★` met het tijdstip in je notities. Typ er eventueel een woord achter. De samenvatting legt daar de nadruk op (onder *Dit benadrukte de leerkracht*).
- **Mijn notities**: wat je hier typt, gaat mee naar de samenvatting. Vragen die je nog hebt, worden beantwoord als de les er iets over zegt.
- **Pauze** (Ctrl+Shift+P): de opname stopt even; **Hervatten** gaat verder.
- Het tabblad **Live** toont de tekst terwijl je opneemt. Klik op een tijdstip om dat stuk te beluisteren.
- Hoort Kortom een tijd niets, dan krijg je een waarschuwing (staat de microfoon aan?).
- Valt het internet weg, dan wacht Kortom en gaat het verder zodra er weer verbinding is. De opname loopt gewoon door.

## De les-samenvatting

Na **Les afsluiten** maakt Gemini eerst een nauwkeurige transcriptie van de hele les en schrijft daarna de samenvatting:

- **In één oogopslag**: de kern in een paar punten.
- **Leerdoelen**: wat je na de les moet kunnen.
- **Lesinhoud**: alles wat behandeld werd, per onderdeel, met verwijzingen naar de dia's.
- **Kernbegrippen**: tabel met begrip en uitleg.
- **Voorbeelden en oefeningen**: uitgewerkt, stap voor stap.
- **Dit benadrukte de leerkracht**: *dit komt op de toets*, *let op*, en je ★-momenten.
- **Taken, toetsen en afspraken**: huiswerk, deadlines, toetsen.
- **Vragen uit de klas**: met het antwoord van de leerkracht.
- **Zelftest**: vragen om jezelf te overhoren, met de antwoorden onderaan.

Wil je een nieuwe samenvatting (bv. na extra materiaal of een verbeterde transcriptie), klik dan **Maak les-samenvatting opnieuw**.

## Transcriptie verbeteren

In het tabblad **Transcriptie** kun je fouten verbeteren en bewaren. **Opnieuw transcriberen** laat Gemini de hele les nog eens uitschrijven. De vorige versie blijft bewaard als *transcriptie.vorige.md*.

## Les openen

Met **Les openen** (bij *Over de les*) kies je een eerdere les. Je ziet de transcriptie en de samenvatting weer, en je kunt materiaal toevoegen en een nieuwe samenvatting maken. Met **Audiobestand verwerken…** maak je een samenvatting van een opname die je elders maakte (wav, of mp3/m4a als ffmpeg geïnstalleerd is).

Sluit je de app tijdens een opname (of valt de laptop uit), dan vraagt Kortom bij de volgende start of je verder wilt gaan met die les.

**Nieuwe les** begint een lege les; de vorige blijft bewaard.

## Instellingen

Tandwiel rechtsboven of **Ctrl+,**:

- **Gemini API-sleutel**: maak er een op https://aistudio.google.com/apikey. Zet facturering aan op dat Google-project: in het gratis abonnement gebruikt Google je audio en lesmateriaal om zijn producten te verbeteren. Met **Testen** controleer je de sleutel. Kortom en Notulist gebruiken dezelfde sleutel.
- **Vakken**: één per regel; **Standaardlijst** zet de oorspronkelijke lijst terug.
- **Microfoon** en **stiltewaarschuwing** (na hoeveel seconden zonder geluid).
- **Standaard taal van de les** (voor een vak zonder eigen keuze) en **taal van de les-samenvatting** (standaard Nederlands; of *Zelfde als de les*).
- **Modellen**: voor de live-tekst, de eindtranscriptie en de samenvatting.
- **Map** waar de lessen komen (standaard *Documenten\Kortom*).
- **Wachten op netwerk**: hoe lang Kortom blijft proberen als het internet wegvalt.

## Waar staat wat

Elke les krijgt een eigen map in *Documenten\Kortom*, bv. *2026-12-09 0830 Wiskunde - Pythagoras*:

- *Lessamenvatting - ....docx* en *lessamenvatting.md*
- *transcriptie.md*, *notities.md*
- *materiaal\*: je lesmateriaal (en de pdf van de PowerPoint)
- *opname.wav* en *stukken\*: de opname
- *info.json*: vak, leerkracht, niveau, materiaal

**Open map** onderaan opent de map van de les.

## Tips

- Leg de laptop vooraan, dicht bij de leerkracht, niet naast een ventilator of open raam.
- Een externe microfoon (bv. een kleine tafelmicrofoon) helpt veel in een groot lokaal.
- Vragen van medeleerlingen achteraan worden soms niet verstaan. Noteer ze kort in je notities.
- Voeg de PowerPoint toe vóór je de les afsluit: dan is de samenvatting meteen volledig.

## Over Kortom

Waarom de naam Kortom? Omdat het woord zelf al de belofte is: *kortom* is precies wat je zegt vlak voor je iets samenvat. Twee uur les, en dan: kortom, dit moet je weten.

Kortom is gebaseerd op Notulist, de app voor vergaderingen, en gebruikt dezelfde Gemini-sleutel.
