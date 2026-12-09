namespace Notulist;

/// <summary>
/// Vakken. De lijst is aan te passen (Instellingen); voor bekende vakken krijgt de samenvatting een vakgerichte
/// aanwijzing (formules, tijdlijn, woordenschat ...). Een eigen vak krijgt de algemene aanpak.
/// </summary>
public static class Subjects
{
    public static readonly string[] Defaults =
    [
        "Nederlands", "Frans", "Engels", "Duits", "Wiskunde", "Fysica", "Chemie", "Biologie", "Natuurwetenschappen",
        "Aardrijkskunde", "Geschiedenis", "Godsdienst", "Economie", "Informatica", "Latijn", "Muziek", "Plastische opvoeding",
        "Lichamelijke opvoeding", "Techniek",
    ];

    static readonly (string[] Names, string Hint)[] Hints =
    [
        (["wiskunde", "statistiek", "algebra", "meetkunde", "analyse"],
         "Wiskunde: neem elke definitie, stelling, eigenschap en formule letterlijk op (schrijf formules in gewone tekst, " +
         "bv. x² + 2x + 1 = (x + 1)², √, π, ≤, ≥). Werk de voorbeelden uit de les stap voor stap uit zoals de leerkracht ze " +
         "voordeed, en geef een kort stappenplan per type oefening. Noem typische fouten waarvoor gewaarschuwd werd."),
        (["fysica", "natuurkunde", "chemie", "scheikunde", "natuurwetenschappen", "wetenschappen", "stem", "techniek",
          "elektriciteit", "mechanica"],
         "Wetenschappen: neem wetten, formules met de betekenis en eenheid van elke grootheid, reactievergelijkingen en " +
         "proeven (opstelling, waarneming, besluit) op. Werk rekenvoorbeelden stap voor stap uit, met eenheden."),
        (["biologie"],
         "Biologie: leg begrippen, structuren en processen uit in de volgorde waarin ze verlopen (bv. de stappen van een " +
         "proces); vermeld wat er op de dia's of afbeeldingen te zien is en wat de leerkracht erbij uitlegde."),
        (["geschiedenis"],
         "Geschiedenis: maak een tijdlijn met jaartallen en gebeurtenissen; noem personen met hun rol, oorzaken en " +
         "gevolgen, en de bronnen die besproken werden (wat zegt de bron, wie maakte ze, wanneer)."),
        (["aardrijkskunde", "geografie"],
         "Aardrijkskunde: noem plaatsen, gebieden en kaarten die besproken werden, verklaar verbanden (oorzaak → gevolg) " +
         "en geef cijfers en eenheden precies weer."),
        (["frans", "engels", "duits", "spaans", "italiaans", "latijn", "grieks"],
         "Taalvak: maak een woordenlijst (woord in de doeltaal – vertaling in het Nederlands), en geef grammaticaregels met " +
         "voorbeeldzinnen in de doeltaal zoals de leerkracht ze gaf. Schrijf woorden en zinnen in de doeltaal correct, " +
         "met accenten. Geef uitspraaktips als die gegeven werden."),
        (["nederlands"],
         "Nederlands: geef taal- en spellingregels met voorbeelden, de besproken teksten of literatuur (auteur, titel, " +
         "thema's) en schrijf- of spreekopdrachten met hun criteria."),
        (["economie", "boekhouden", "bedrijfsbeheer"],
         "Economie: definieer begrippen precies, geef formules en rekenvoorbeelden met eenheden (€, %), en verbanden " +
         "(als … stijgt, dan …)."),
        (["informatica", "programmeren", "ict"],
         "Informatica: neem begrippen, commando's en codevoorbeelden letterlijk op (in een codeblok met ```), met wat elke " +
         "regel doet, en de stappen van de besproken werkwijze."),
        (["godsdienst", "levensbeschouwing", "zedenleer", "filosofie"],
         "Levensbeschouwing: geef de besproken teksten (bv. bijbelteksten met vindplaats), begrippen, standpunten en " +
         "argumenten weer zoals ze in de les gebracht werden, zonder eigen oordeel."),
    ];

    /// <summary>Vakgerichte aanwijzing voor de samenvatting, of "".</summary>
    public static string Hint(string subject)
    {
        var s = subject.Trim().ToLowerInvariant();
        if (s == "") return "";
        foreach (var (names, hint) in Hints)
            if (names.Any(n => s.Contains(n))) return hint;
        return "";
    }

    /// <summary>Is dit een les in een vreemde taal (dan wordt er ook in die taal gesproken)?</summary>
    public static bool IsLanguage(string subject) =>
        new[] { "frans", "engels", "duits", "spaans", "italiaans" }.Any(n => subject.Trim().ToLowerInvariant().Contains(n));

    public static List<string> List()
    {
        var l = Config.List("subjects");
        return l.Count > 0 ? l : Defaults.ToList();
    }
}
