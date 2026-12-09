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

    public static JsonArray TranscribeParts(byte[] wav, string subject, string glossary, string context = "")
    {
        var task = Language.TranscribeIntro(subject) +
                   "Geen sprekernamen of sprekerlabels. Begin een nieuwe alinea bij een nieuwe spreker (bv. een vraag uit de " +
                   "klas) of een nieuwe gedachte. Geen tijdstempels, geen commentaar; niets toevoegen, samenvatten of " +
                   "verbeteren. Schrijf vaktermen, namen, jaartallen en getallen zo correct mogelijk; formules schrijf je zoals " +
                   "ze uitgesproken worden. Bevat het fragment geen verstaanbare spraak, antwoord dan met precies: [stilte]";
        if (!Language.Lesson.Code.StartsWith("nl"))
            task += "\nDe markering \"[stilte]\" schrijf je altijd precies zo.";
        task += Vocab(glossary);
        if (context != "")
            task += "\n\nVoorafgaande tekst (alleen context, NIET herhalen):\n\"…" + context + "\"";
        return new JsonArray(Gemini.Text(task), Gemini.Text("FRAGMENT:"), Gemini.Audio(wav));
    }

    static string Header(Lesson l)
    {
        static string V(string s) => s.Trim() != "" ? s.Trim() : "(niet opgegeven)";
        var s = $"Vak: {V(l.Subject)}\nOnderwerp: {V(l.Title)}\nLeerkracht: {V(l.Teacher)}\nNiveau: {V(l.Level)}\n" +
                $"Datum: {l.Created:dd-MM-yyyy}\n";
        if (Util.Names(l.Glossary).Count > 0)
            s += $"Woordenlijst: {string.Join(", ", Util.Names(l.Glossary))}\n";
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
            Volg de opbouw van de les. Per deel een kopje "#### …", met de uitleg in heldere zinnen en bullets. Verwerk het
            lesmateriaal: verwijs naar de dia of pagina waar iets staat, bv. "(dia 7)" of "(p. 3)", en vul aan met wat de
            leerkracht mondeling uitlegde. Zet "(mondeling)" achter belangrijke uitleg die NIET in het materiaal staat.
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
            - Schrijf helder en eenvoudig, voor een leerling{level}. {Language.WriteRule()}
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
