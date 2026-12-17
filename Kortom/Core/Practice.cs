using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Kortom;

public record Card(string Front, string Back);
public record QuizQuestion(string Question, List<string> Options, int Answer, string Explanation);
public record PracticeSet(List<Card> Cards, List<QuizQuestion> Quiz, string Ai, DateTime Made);

/// <summary>Quiz en flashcards op basis van de leerstof van één les; bewaard als oefenen.json in de map van de les.</summary>
public static class Practice
{
    public const string FileName = "oefenen.json";

    public static string PathOf(string lessonDir) => Path.Combine(lessonDir, FileName);

    static string Level(Lesson l) => l.Level.Trim() != "" ? $" van dit niveau ({l.Level.Trim()})" : "";

    public static string Prompt(Lesson l) => $$"""
        Je bent een ervaren leerkracht. Maak oefenmateriaal waarmee een leerling de leerstof van deze les kan instuderen,
        op basis van de les-samenvatting, de transcriptie en de notities hieronder.

        1. FLASHCARDS: 15 tot 30 kaarten. Voorkant: een begrip, een vraag of een formule om aan te vullen. Achterkant: het
           antwoord, kort (hoogstens 2 zinnen), precies zoals in de les uitgelegd. Eén ding per kaart.
        2. QUIZ: 10 tot 15 meerkeuzevragen met telkens 4 antwoorden, waarvan precies één juist. Vraag naar begrip en
           toepassing, niet alleen naar weetjes; leg de nadruk op wat de leerkracht belangrijk noemde. De foute antwoorden
           zijn geloofwaardig (typische denkfouten), niet belachelijk. Zet het juiste antwoord niet altijd op dezelfde plaats.
           Bij elke vraag een korte uitleg waarom het juiste antwoord juist is.

        Regels:
        - Alleen leerstof uit deze les; verzin niets.
        - Formules als gewone tekst met Unicode-tekens (a² + b² = c², √, ≤, ×), nooit LaTeX.
        - Schrijf voor een leerling{{Level(l)}}. {{Language.WriteRule(l.LanguageCode)}}

        Antwoord met alleen JSON in precies deze vorm:
        {"flashcards":[{"voorkant":"…","achterkant":"…"}],
          "quiz":[{"vraag":"…","opties":["…","…","…","…"],"juist":0,"uitleg":"…"}]}
        "juist" is het nummer (vanaf 0) van het juiste antwoord in "opties".

        Vak: {{(l.Subject != "" ? l.Subject : "(niet opgegeven)")}}
        Onderwerp: {{l.Title}}
        """;

    /// <summary>Alles wat de AI krijgt: opdracht, samenvatting, notities en transcriptie.</summary>
    public static JsonArray Request(Lesson l)
    {
        var summary = l.SummaryText();
        var transcript = l.TranscriptText();
        if (summary.Trim() == "" && transcript.Trim() == "")
            throw new InvalidOperationException("Deze les heeft nog geen samenvatting of transcriptie.");
        return new JsonArray(
            Gemini.Text(Prompt(l)),
            Gemini.Text($"=== LES-SAMENVATTING ===\n{(summary.Trim() != "" ? summary : "(nog niet gemaakt)")}"),
            Gemini.Text($"=== EIGEN NOTITIES VAN DE LEERLING ===\n{Prompts.Notes(l)}\n\n=== TRANSCRIPTIE VAN DE LES ===\n{transcript}"));
    }

    public const string FakeJson = """
        {"flashcards":[{"voorkant":"Stelling van Pythagoras","achterkant":"In een rechthoekige driehoek: a² + b² = c²."},
                       {"voorkant":"Hypotenusa","achterkant":"De schuine zijde, tegenover de rechte hoek."}],
         "quiz":[{"vraag":"Hoe lang is de schuine zijde als de rechthoekszijden 3 en 4 zijn?","opties":["5","7","12","25"],"juist":0,"uitleg":"3² + 4² = 25 en √25 = 5."},
                 {"vraag":"Waar ligt de hypotenusa?","opties":["Naast de rechte hoek","Tegenover de rechte hoek","Het is de kortste zijde","Dat hangt af van de driehoek"],"juist":1,"uitleg":"De hypotenusa ligt altijd tegenover de rechte hoek."}]}
        """;

    public static async Task<PracticeSet> Make(Lesson l, CancellationToken ct = default)
    {
        var ai = TextAi.Current;
        var text = await TextAi.Generate(AiTask.Practice, Request(l), json: true, fake: FakeJson, provider: ai, ct: ct);
        var set = Parse(text) with { Ai = ai.Name, Made = DateTime.Now };
        Save(l.Dir, set);
        Log.Write($"oefenen: {set.Cards.Count} flashcards en {set.Quiz.Count} quizvragen met {ai.Name}");
        return set;
    }

    /// <summary>Het antwoord van de AI lezen (ook als het tussen ``` staat); onbruikbare kaarten en vragen vallen weg.</summary>
    public static PracticeSet Parse(string text)
    {
        var t = text.Trim();
        var a = t.IndexOf('{');
        var b = t.LastIndexOf('}');
        if (a < 0 || b <= a) throw new AiException("Geen quiz ontvangen (geen JSON).");
        JsonNode? root;
        try { root = JsonNode.Parse(t[a..(b + 1)]); }
        catch (JsonException e) { throw new AiException("Quiz onleesbaar: " + e.Message); }
        static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
        var cards = new List<Card>();
        foreach (var c in root?["flashcards"] as JsonArray ?? [])
            if (S(c?["voorkant"]) is { Length: > 0 } f && S(c?["achterkant"]) is { Length: > 0 } k) cards.Add(new Card(f, k));
        var quiz = new List<QuizQuestion>();
        foreach (var q in root?["quiz"] as JsonArray ?? [])
        {
            var opts = (q?["opties"] as JsonArray ?? []).Select(S).Where(o => o != "").ToList();
            int ans = q?["juist"] is JsonValue jv && jv.TryGetValue<int>(out var i) ? i : -1;
            if (S(q?["vraag"]) is { Length: > 0 } vraag && opts.Count >= 2 && ans >= 0 && ans < opts.Count)
                quiz.Add(new QuizQuestion(vraag, opts, ans, S(q?["uitleg"])));
        }
        if (cards.Count == 0 && quiz.Count == 0) throw new AiException("Geen flashcards of quizvragen ontvangen.");
        return new PracticeSet(cards, quiz, "", DateTime.Now);
    }

    public static void Save(string lessonDir, PracticeSet s)
    {
        var o = new JsonObject
        {
            ["gemaakt"] = s.Made.ToString("s"),
            ["ai"] = s.Ai,
            ["flashcards"] = new JsonArray(s.Cards.Select(c => (JsonNode)new JsonObject { ["voorkant"] = c.Front, ["achterkant"] = c.Back }).ToArray()),
            ["quiz"] = new JsonArray(s.Quiz.Select(q => (JsonNode)new JsonObject
            {
                ["vraag"] = q.Question,
                ["opties"] = new JsonArray(q.Options.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
                ["juist"] = q.Answer,
                ["uitleg"] = q.Explanation,
            }).ToArray()),
        };
        Util.WriteAtomic(PathOf(lessonDir), o.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));
    }

    public static PracticeSet? Load(string lessonDir)
    {
        var p = PathOf(lessonDir);
        if (!File.Exists(p)) return null;
        try
        {
            var text = File.ReadAllText(p);
            var root = JsonNode.Parse(text);
            var made = DateTime.TryParse(root?["gemaakt"]?.ToString(), out var d) ? d : File.GetLastWriteTime(p);
            return Parse(text) with { Ai = root?["ai"]?.ToString() ?? "", Made = made };
        }
        catch (Exception e)
        {
            Log.Write("oefenen.json onleesbaar: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// Flashcards als tekstbestand voor Anki of Quizlet: voorkant, tab, achterkant, één kaart per regel (Anki: Bestand >
    /// Importeren; Quizlet: Importeren, "Tab" tussen term en definitie, "Nieuwe regel" tussen kaarten).
    /// </summary>
    public static string ToTsv(PracticeSet s)
    {
        static string C(string x) => Regex.Replace(x, @"[\t\r\n]+", " ").Trim();
        var sb = new StringBuilder();
        foreach (var c in s.Cards) sb.Append(C(c.Front)).Append('\t').Append(C(c.Back)).Append('\n');
        return sb.ToString();
    }
}
