namespace Notulist;

/// <summary>Voertaal van de les (transcriptie) en taal van de les-samenvatting.</summary>
public static class Language
{
    public record Option(string Code, string Label, string Adjective, string Name);

    /// <summary>Voertalen. Adjective: "een ... les"; Name: "schrijf in het ...".</summary>
    public static readonly Option[] Spoken =
    [
        new("nl-BE", "Nederlands (Vlaanderen)", "Nederlandstalige (Vlaamse)", "Nederlands"),
        new("nl-NL", "Nederlands (Nederland)", "Nederlandstalige", "Nederlands"),
        new("en", "Engels", "Engelstalige", "Engels"),
        new("fr", "Frans", "Franstalige", "Frans"),
        new("de", "Duits", "Duitstalige", "Duits"),
        new("multi", "Meertalig (talen door elkaar)", "meertalige", "Nederlands"),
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

    public static Option Lesson => Spoken.FirstOrDefault(o => o.Code == Config.Str("language")) ?? Spoken[0];

    /// <summary>Taal waarin de samenvatting geschreven wordt ("Nederlands", "Engels" ...).</summary>
    public static string Output =>
        Written.FirstOrDefault(o => o.Code != "" && o.Code == Config.Str("output_language"))?.Name ?? Lesson.Name;

    public static bool OutputIsDutch => Output == "Nederlands";

    /// <summary>Opdracht voor de transcriptie: welke taal er gesproken wordt en dat er niet vertaald wordt.</summary>
    public static string TranscribeIntro(string subject)
    {
        var m = Lesson;
        var what = subject.Trim() != "" ? $"een les {subject.Trim()}" : "een les";
        var s = $"Transcribeer het fragment van {what} (een {m.Adjective} les) letterlijk, woord voor woord";
        s += m.Code == "multi" || Subjects.IsLanguage(subject)
            ? ", telkens in de taal waarin gesproken wordt (in een taalles wisselen de talen af); vertaal niets. "
            : m.Code.StartsWith("nl") ? ". " : $", in het {m.Name}; vertaal niets. ";
        return s;
    }

    /// <summary>Regel voor de schrijftaal van de samenvatting.</summary>
    public static string WriteRule() => OutputIsDutch
        ? "Schrijf in het Nederlands."
        : $"Schrijf in het {Output}, ook de koppen en de vaste onderdelen die hierboven in het Nederlands staan.";
}
