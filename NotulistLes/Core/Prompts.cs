using System.Text.Json.Nodes;

namespace Notulist;

/// <summary>Opdrachten voor Gemini: transcriptie (zonder sprekers) en les-samenvatting.</summary>
public static class Prompts
{
    static string Vocab(string glossary) =>
        Util.Names(glossary).Count > 0
            ? "\nWoordenlijst (vaktermen, namen): schrijf deze woorden ALTIJD precies zo, ook als ze klinken als een gewoon " +
              "woord of een andere schrijfwijze: " + string.Join(", ", Util.Names(glossary)) + "."
            : "";

    /// <summary>
    /// Opdracht voor een fragment audio. <paramref name="language"/>: voertaal ("" = standaard);
    /// <paramref name="expected"/>: door Gemini voorspelde vaktermen (alleen een hulp, niet afgedwongen zoals de woordenlijst).
    /// </summary>
    public static JsonArray TranscribeParts(byte[] wav, string subject, string glossary, string context = "",
                                            string language = "", string expected = "")
    {
        var code = language != "" ? language : Language.Default.Code;
        var task = Language.TranscribeIntro(subject, code) +
                   "Geen sprekernamen of sprekerlabels. Begin een nieuwe alinea bij een nieuwe spreker (bv. een vraag uit de " +
                   "klas) of een nieuwe gedachte. Geen tijdstempels, geen commentaar; niets toevoegen, samenvatten of " +
                   "verbeteren. Schrijf vaktermen, namen, jaartallen en getallen zo correct mogelijk; formules schrijf je zoals " +
                   "ze uitgesproken worden. Bevat het fragment geen verstaanbare spraak, antwoord dan met precies: [stilte]";
        if (!code.StartsWith("nl"))
            task += "\nDe markering \"[stilte]\" schrijf je altijd precies zo.";
        task += Vocab(glossary);
        var fixedTerms = new HashSet<string>(Util.Names(glossary), StringComparer.OrdinalIgnoreCase);
        var exp = Util.Names(expected).Where(t => !fixedTerms.Contains(t)).ToList();
        if (exp.Count > 0)
            task += "\nVaktermen die in deze les waarschijnlijk vallen (voorspeld uit het vak, het onderwerp en het lesmateriaal): " +
                    "hoor je er een, schrijf hem dan in deze spelling. Schrijf ze NIET als ze niet uitgesproken worden: " +
                    string.Join(", ", exp) + "." +
                    (code == Language.Auto ? " De lijst bevat termen in het Nederlands en het Engels: schrijf een term altijd in de taal waarin hij uitgesproken wordt, vertaal hem nooit naar de andere taal." : "");
        if (context != "")
            task += "\n\nVoorafgaande tekst (alleen context, NIET herhalen):\n\"…" + context + "\"";
        return new JsonArray(Gemini.Text(task), Gemini.Text("FRAGMENT:"), Gemini.Audio(wav));
    }

    /// <summary>
    /// Opdracht om de vaktaal van een les te voorspellen, vóór of tijdens de opname. Het lesmateriaal komt als aparte
    /// delen erna. Antwoord: één term per regel.
    /// </summary>
    public static string Terms(Lesson l, bool hasMaterial)
    {
        static string V(string s) => s.Trim() != "" ? s.Trim() : "(niet opgegeven)";
        var lang = Language.Get(l.LanguageCode);
        var langRule = lang.Code switch
        {
            Language.Auto => "De les is in het Nederlands of het Engels. Geef de termen in de taal van het lesmateriaal; is er " +
                             "geen materiaal of is het gemengd, kijk dan naar de taal van het onderwerp, en geef bij twijfel de gangbare termen in beide talen.",
            "multi" => "De les is meertalig: geef de termen in de talen die in dit vak gebruikt worden.",
            _ => $"De les is in het {lang.Name}: geef de termen in het {lang.Name}" +
                 (Subjects.IsLanguage(l.Subject) ? ", en ook in de doeltaal van het vak." : "."),
        };
        return $"""
            Een leerling gaat zo een les opnemen. De spraakherkenning schrijft vaktermen en namen vaak verkeerd. Voorspel
            welke vaktermen, eigennamen (personen, plaatsen, werken), afkortingen, eenheden en vaste uitdrukkingen in deze
            les waarschijnlijk uitgesproken worden, in hun juiste spelling.

            Vak: {V(l.Subject)}
            Onderwerp: {V(l.Title)}
            Niveau: {V(l.Level)}

            {langRule}
            {(hasMaterial ? "Het lesmateriaal van de leerkracht volgt hieronder: neem de vaktermen en namen daaruit zeker op, in de spelling van het materiaal, en vul aan met de vaktaal die bij dit onderwerp hoort." : "Er is geen lesmateriaal: steun op wat bij dit vak, onderwerp en niveau gangbaar is.")}

            Geef 30 tot 80 termen, de waarschijnlijkste eerst, één per regel, zonder nummering, opsommingstekens, uitleg of
            andere tekst. Geen gewone woorden die iedereen juist schrijft.
            """;
    }

    /// <summary>Het antwoord op <see cref="Terms"/> opschonen: één term per regel, zonder nummering of dubbels.</summary>
    public static string ParseTerms(string text)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var t = System.Text.RegularExpressions.Regex.Replace(raw.Trim(), @"^([-*•·]|\d+[.)])\s*", "").Trim().Trim('*', '`', '"', ',', ';').Trim();
            if (t == "" || t.Length > 60 || t.EndsWith(':') || t.Split(' ').Length > 6) continue;
            if (seen.Add(t)) list.Add(t);
            if (list.Count >= 120) break;
        }
        return string.Join("\n", list);
    }

    static string Header(Lesson l)
    {
        static string V(string s) => s.Trim() != "" ? s.Trim() : "(niet opgegeven)";
        var s = $"Vak: {V(l.Subject)}\nOnderwerp: {V(l.Title)}\nLeerkracht: {V(l.Teacher)}\nNiveau: {V(l.Level)}\n" +
                $"Taal van de les: {Language.Get(l.LanguageCode).Label}\nDatum: {l.Created:dd-MM-yyyy}\n";
        if (Util.Names(l.Glossary).Count > 0)
            s += $"Woordenlijst: {string.Join(", ", Util.Names(l.Glossary))}\n";
        if (Util.Names(l.ExpectedTerms).Count > 0)
            s += $"Verwachte vaktermen (voorspeld, alleen als hulp om verkeerd verstane woorden te herstellen): " +
                 $"{string.Join(", ", Util.Names(l.ExpectedTerms))}\n";
        return s;
    }

    /// <summary>De opdracht voor de les-samenvatting (het lesmateriaal komt als aparte delen na deze opdracht).</summary>
    public static string Summary(Lesson l, string materialList)
    {
        var hint = Subjects.Hint(l.Subject);
        var level = l.Level.Trim() != "" ? $" van dit niveau ({l.Level.Trim()})" : "";
        return $"""
            Je bent een ervaren leerkracht en studiecoach. Je krijgt de transcriptie van een les, het lesmateriaal van de
            leerkracht (dia's, documenten, foto's van het bord) en de eigen notities van de leerling. Schrijf een
            LES-SAMENVATTING in markdown waarmee een leerling deze les kan studeren, ook als die er niet bij was.

            Onderdelen, in deze volgorde. Laat een onderdeel weg als er in de les niets over gezegd werd, behalve
            "In één oogopslag", "Lesinhoud" en "Zelftest".

            ### In één oogopslag
            3 tot 6 bullets: waarover ging de les, wat is de kern.
            ### Leerdoelen
            Wat je na deze les moet kennen of kunnen, alleen als de leerkracht het zei of het in het materiaal staat.
            ### Lesinhoud
            {(materialList.Trim() == "(geen)"
                ? "Volg de opbouw van de les. Per deel een kopje \"#### …\", met de uitleg in heldere zinnen en bullets. Er is geen\n" +
                  "lesmateriaal: verwijs niet naar dia's of pagina's en gebruik geen markering \"(mondeling)\"."
                : "Volg de opbouw van de les. Per deel een kopje \"#### …\", met de uitleg in heldere zinnen en bullets. Verwerk het\n" +
                  "lesmateriaal: verwijs naar de dia of pagina waar iets staat, bv. \"(dia 7)\" of \"(p. 3)\", en vul aan met wat de\n" +
                  "leerkracht mondeling uitlegde. Zet \"(mondeling)\" achter belangrijke uitleg die NIET in het materiaal staat.")}
            ### Kernbegrippen
            Tabel | Begrip | Uitleg |, met de definities zoals de leerkracht ze gaf.
            ### Voorbeelden en oefeningen
            De voorbeelden en oefeningen uit de les, met de uitwerking of oplossing zoals in de les.
            ### Dit benadrukte de leerkracht
            Alles wat de leerkracht belangrijk noemde ("dit moet je kennen", "komt op de toets", "let op", herhaalde
            uitleg), en de momenten die de leerling in de notities met ★ aanduidde.
            ### Taken, toetsen en afspraken
            Huiswerk, deadlines, toetsen, wat je moet meebrengen of voorbereiden, met de datum zoals gezegd.
            ### Vragen uit de klas
            "- **Vraag:** … — **Antwoord:** …" zoals de leerkracht antwoordde.
            ### Zelftest
            5 tot 10 genummerde vragen over de belangrijkste leerstof: begrip, toepassen, en wat de leerkracht benadrukte.
            Daarna "**Antwoorden**" met een kort antwoord per vraag (zelfde nummering).

            Regels:
            - Gebruik alleen informatie uit de transcriptie, het lesmateriaal en de notities; verzin geen leerstof. Wat in het
              materiaal staat maar in de les niet aan bod kwam, mag kort mee met "(niet besproken in de les)".
            - De transcriptie is automatisch gemaakt en kan fouten bevatten: herstel verkeerd verstane vakwoorden, namen en
              getallen met behulp van het lesmateriaal en de woordenlijst. Twijfel je, zet er "(?)" achter.
            - Wees precies met getallen, formules, eenheden, jaartallen, namen, paginanummers en data.
            - Schrijf formules als gewone tekst met Unicode-tekens (a² + b² = c², √100, x₁, ≤, ×, ÷, Δ, π), nooit in LaTeX
              of tussen $-tekens: de samenvatting wordt een Word-document.
            - Schrijf helder en eenvoudig, voor een leerling{level}. {Language.WriteRule(l.LanguageCode)}
            - Regels in de notities met [mm:ss] verwijzen naar dat tijdstip in de opname; de transcriptie heeft tijdkoppen
              (**[mm:ss]**). ★ = de leerling vond dit belangrijk.
            - Begin meteen met "### In één oogopslag": geen titel, inleiding of afsluiting.
            {(hint != "" ? "- " + hint : "")}

            {Header(l)}
            Lesmateriaal: {materialList}
            """;
    }

    public static string Notes(Lesson l) => l.Notes.Trim() is { Length: > 0 } n ? n : "(geen)";
}
