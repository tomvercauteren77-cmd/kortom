using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Kortom;

/// <summary>Een les uit de gegevensmap, met wat Kortom ervan maakte.</summary>
public record LessonDoc(string Dir, string Title, string Subject, DateTime Date, string Summary, string Transcript, string Notes)
{
    public string Name => Subject != "" && !Title.StartsWith(Subject, StringComparison.OrdinalIgnoreCase) ? $"{Subject}: {Title}" : Title;
    public string Source => $"{Name} ({Date:d-M-yyyy})";
}

/// <summary>
/// "Vraag het Kortom": vragen over alle leerstof die tot nu toe met Kortom verwerkt werd. Alle samenvattingen gaan mee;
/// de transcripties van de lessen die het best bij de vraag passen, zolang ze binnen het budget passen.
/// </summary>
public static class Library
{
    /// <summary>Zoveel tekens leerstof gaan hoogstens mee met een vraag (ongeveer 100 000 tokens).</summary>
    public static int Budget = 400_000;

    public static List<LessonDoc> Load(string? subject = null)
    {
        var res = new List<LessonDoc>();
        if (!Directory.Exists(Config.DataDir)) return res;
        foreach (var d in Directory.GetDirectories(Config.DataDir))
        {
            var info = Path.Combine(d, "info.json");
            if (!File.Exists(info)) continue;
            try
            {
                var j = JsonNode.Parse(File.ReadAllText(info));
                var vak = j?["vak"]?.ToString() ?? "";
                if (subject is { Length: > 0 } && !vak.Equals(subject, StringComparison.OrdinalIgnoreCase)) continue;
                string Read(string f) => File.Exists(Path.Combine(d, f)) ? File.ReadAllText(Path.Combine(d, f)) : "";
                var summary = Read("lessamenvatting.md");
                var transcript = string.Join("\n", Read("transcriptie.md").Split('\n').Where(l => !Regex.IsMatch(l, @"^\s*(#|\*[^*]|>)")));
                if (summary.Trim() == "" && transcript.Trim() == "") continue;     // nog niets verwerkt
                var date = DateTime.TryParse(j?["aangemaakt"]?.ToString(), out var c) ? c : Directory.GetCreationTime(d);
                res.Add(new LessonDoc(d, j?["titel"]?.ToString() is { Length: > 0 } t ? t : Path.GetFileName(d), vak, date,
                                      summary.Trim(), transcript.Trim(), Read("notities.md").Trim()));
            }
            catch (Exception e) { Log.Write($"vragen: {Path.GetFileName(d)} overgeslagen: {e.Message}"); }
        }
        return res.OrderBy(x => x.Date).ToList();
    }

    /// <summary>Vakken waarvan er verwerkte lessen zijn.</summary>
    public static List<string> Subjects(IEnumerable<LessonDoc> docs) =>
        docs.Select(d => d.Subject).Where(s => s != "").Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();

    static string Fold(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return sb.ToString();
    }

    static readonly HashSet<string> Stop = new((
        "de het een en van in op te dat die is zijn was voor met als aan er om ook door bij naar maar hoe wat wie waar wanneer " +
        "waarom welke welk niet nog wel dan of uit over deze dit kan moet wordt worden heeft hebben mijn je jij ik we wij " +
        "the and of to in is are was what how why which who when where for with on that this").Split(" "));

    static List<string> Words(string q) =>
        Regex.Matches(Fold(q), @"[\p{L}\p{N}]{3,}").Select(m => m.Value).Where(w => !Stop.Contains(w)).Distinct().ToList();

    /// <summary>Hoe goed een les bij de vraag past: zeldzame woorden uit de vraag tellen zwaarder.</summary>
    public static Dictionary<LessonDoc, double> Score(List<LessonDoc> docs, string question)
    {
        var words = Words(question);
        var folded = docs.ToDictionary(d => d, d => Fold($"{d.Subject} {d.Title} {d.Title} {d.Summary} {d.Transcript} {d.Notes}"));
        var scores = docs.ToDictionary(d => d, _ => 0.0);
        foreach (var w in words)
        {
            var hits = docs.Where(d => folded[d].Contains(w)).ToList();
            if (hits.Count == 0) continue;
            var idf = Math.Log(1 + docs.Count / (double)hits.Count);
            foreach (var d in hits)
            {
                var n = Regex.Matches(folded[d], Regex.Escape(w)).Count;
                scores[d] += idf * (1 + Math.Log(n));
            }
        }
        return scores;
    }

    /// <summary>
    /// De leerstof voor een vraag: eerst alle samenvattingen (de best passende eerst als ze niet allemaal passen), daarna
    /// de transcripties van de best passende lessen. <c>Full</c>: lessen met transcriptie erbij.
    /// </summary>
    public static (string Context, List<LessonDoc> Used, List<LessonDoc> Full) BuildContext(List<LessonDoc> docs, string question,
                                                                                         int? budget = null)
    {
        var max = budget ?? Budget;
        var scores = Score(docs, question);
        var ranked = docs.OrderByDescending(d => scores[d]).ThenByDescending(d => d.Date).ToList();
        var used = new List<LessonDoc>();
        var full = new List<LessonDoc>();
        int size = 0;
        foreach (var d in ranked)
        {
            var len = d.Summary.Length + d.Notes.Length + 200;
            if (size + len > max) continue;
            used.Add(d);
            size += len;
        }
        foreach (var d in ranked.Where(d => scores[d] > 0 && used.Contains(d)))
        {
            if (size + d.Transcript.Length > max) continue;
            full.Add(d);
            size += d.Transcript.Length;
        }
        var sb = new StringBuilder();
        foreach (var d in used.OrderBy(d => d.Date))
        {
            sb.Append($"\n\n===== LES: {d.Source} =====\n");
            sb.Append(d.Summary != "" ? d.Summary : "(geen samenvatting)");
            if (d.Notes != "") sb.Append("\n\n--- Notities van de leerling ---\n").Append(d.Notes);
            if (full.Contains(d)) sb.Append("\n\n--- Transcriptie van de les ---\n").Append(d.Transcript);
        }
        return (sb.ToString().Trim(), used, full);
    }

    public static string System(string context, int lessons, int skipped) => $"""
        Je bent een studiecoach. Een leerling stelt vragen over de leerstof van zijn lessen. Hieronder staat die leerstof:
        per les de les-samenvatting, de notities van de leerling en soms de transcriptie.

        Regels:
        - Antwoord op basis van deze leerstof. Staat het antwoord er niet in, zeg dat dan eerlijk; je mag daarna kort
          algemene kennis geven, maar zeg duidelijk dat dat niet uit de lessen komt.
        - Vermeld bij elk antwoord uit welke les het komt, tussen haakjes, zoals in de kop van de les: bv. "(Wiskunde: Pythagoras, 3-12-2026)".
        - Leg uit zoals een goede leerkracht: helder, met een voorbeeld uit de les als dat helpt. Formules als gewone tekst
          met Unicode (a² + b² = c²), nooit LaTeX.
        - Antwoord in de taal van de vraag. Vaktermen uit een Engelstalige les mag je in het Engels laten of dubbel geven.
        - Markdown is toegelaten (bullets, vet, tabellen).
        {(skipped > 0 ? $"- Van {skipped} les(sen) paste de leerstof niet meer mee; als iets ontbreekt, kan het daar staan." : "")}

        LEERSTOF ({lessons} les(sen)):
        {context}
        """;

    /// <summary>
    /// Een vraag stellen. <paramref name="history"/>: eerdere vragen en antwoorden in dit gesprek. De leerstof wordt per
    /// gesprek één keer gekozen (bij de eerste vraag), zodat Claude ze uit de cache kan lezen.
    /// </summary>
    public static async Task<string> Ask(string system, IReadOnlyList<(string Q, string A)> history, string question,
                                         CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        if (history.Count > 0)
        {
            sb.Append("Eerder in dit gesprek:\n");
            foreach (var (q, a) in history) sb.Append($"\nVRAAG: {q}\nANTWOORD: {a}\n");
            sb.Append("\nNIEUWE VRAAG: ");
        }
        sb.Append(question);
        return await TextAi.Generate(AiTask.Ask, new JsonArray(Gemini.Text(sb.ToString())), system: system,
                                     fake: "(testmodus) Volgens de les over Pythagoras is c² = a² + b² (Wiskunde: Pythagoras).", ct: ct);
    }
}
