namespace Kortom;

/// <summary>Voertaal van de les (transcriptie) en taal van de les-samenvatting.</summary>
public static class Language
{
    public record Option(string Code, string Label, string Adjective, string Name);

    public const string Auto = "auto";

    /// <summary>Voertalen. Adjective: "een ... les"; Name: "schrijf in het ..." ("" bij automatisch).</summary>
    public static readonly Option[] Spoken =
    [
        new(Auto, "Nederlands of Engels (automatisch)", "Nederlandstalige of Engelstalige", ""),
        new("nl-BE", "Nederlands (Vlaanderen)", "Nederlandstalige (Vlaamse)", "Nederlands"),
        new("nl-NL", "Nederlands (Nederland)", "Nederlandstalige", "Nederlands"),
        new("en", "Engels", "Engelstalige", "Engels"),
        new("fr", "Frans", "Franstalige", "Frans"),
        new("de", "Duits", "Duitstalige", "Duits"),
        new("multi", "Meertalig (talen door elkaar)", "meertalige", ""),
    ];

    /// <summary>Talen voor de samenvatting; "" = zelfde als de les.</summary>
    public static readonly Option[] Written =
    [
        new("", "Zelfde als de les", "", ""),
        new("nl", "Nederlands", "", "Nederlands"),
        new("en", "Engels", "", "Engels"),
        new("fr", "Frans", "", "Frans"),
        new("de", "Duits", "", "Duits"),
    ];

    public static Option Get(string? code) => Spoken.FirstOrDefault(o => o.Code == code) ?? Spoken[0];

    /// <summary>Standaard voertaal voor een vak zonder eigen keuze (Instellingen).</summary>
    public static Option Default => Get(Config.Str("language"));

    /// <summary>Voertaal voor een vak: wat bij dat vak onthouden is, anders de standaard.</summary>
    public static Option ForSubject(string subject) =>
        Config.ForSubject(subject, "language") is { Length: > 0 } c ? Get(c) : Default;

    /// <summary>Taal waarin de samenvatting geschreven wordt ("Nederlands", "Engels" ...); "" = de taal van de les.</summary>
    public static string Output(string code) =>
        Written.FirstOrDefault(o => o.Code != "" && o.Code == Config.Str("output_language"))?.Name ?? Get(code).Name;

    /// <summary>Opdracht voor de transcriptie: welke taal er gesproken wordt en dat er niet vertaald wordt.</summary>
    public static string TranscribeIntro(string subject, string code)
    {
        var m = Get(code);
        var what = subject.Trim() != "" ? $"een les {subject.Trim()}" : "een les";
        var s = $"Transcribeer het fragment van {what} (een {m.Adjective} les) letterlijk, woord voor woord";
        if (Subjects.IsLanguage(subject) || m.Code == "multi")
            s += ", telkens in de taal waarin gesproken wordt (in een taalles wisselen de talen af); vertaal niets. ";
        else if (m.Code == Auto)
            s += ", in de taal waarin gesproken wordt: Nederlands of Engels. Ook binnen een les kan dat wisselen (bv. " +
                 "Engelse vaktermen, citaten of een Engelstalige gastspreker in een Nederlandstalige les): schrijf elk " +
                 "woord in de taal waarin het uitgesproken wordt; vertaal niets. ";
        else s += m.Code.StartsWith("nl") ? ". " : $", in het {m.Name}; vertaal niets. ";
        return s;
    }

    /// <summary>Regel voor de schrijftaal van de samenvatting.</summary>
    public static string WriteRule(string code) => Output(code) switch
    {
        "Nederlands" when code.StartsWith("nl") => "Schrijf in het Nederlands.",
        "Nederlands" => "Schrijf in het Nederlands, ook als de les (of een deel ervan) in het Engels of een andere taal " +
                        "gegeven werd. Vaktermen uit die taal mag je behouden als ze in het vak zo gebruikt worden (bv. " +
                        "\"object oriented programming\"), of geef ze dubbel: de Nederlandse term met de oorspronkelijke " +
                        "tussen haakjes, bv. \"objectgeoriënteerd programmeren (object oriented programming)\". Doe dat zeker " +
                        "de eerste keer dat een term voorkomt en in de tabel Kernbegrippen, zodat de leerling de termen " +
                        "herkent die de leerkracht gebruikte. Citaten, titels en eigennamen blijven zoals ze zijn.",
        "" => "Schrijf in de taal waarin de les gegeven werd (meestal Nederlands of Engels; kijk naar de transcriptie). " +
              "Is dat niet het Nederlands, schrijf dan ook de koppen en de vaste onderdelen die hierboven in het " +
              "Nederlands staan in die taal, en ook de markeringen zoals \"(mondeling)\", \"(dia N)\" en \"(niet besproken in de les)\".",
        var o => $"Schrijf in het {o}, ook de koppen, de vaste onderdelen en de markeringen (\"(mondeling)\", \"(dia N)\" ...) die hierboven in het Nederlands staan.",
    };
}
