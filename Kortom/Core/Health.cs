using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Kortom;

/// <summary>
/// Controle bij het opstarten (op de achtergrond, naar Notulist 2.9): wordt de Gemini-sleutel aanvaard, bestaan de gekozen
/// modellen nog bij Google (en bij Anthropic of OpenAI als die de tekst schrijven), en lukt een echte proeftranscriptie van
/// een kort gesproken zinnetje (Assets\proefzin.wav)? Zo blijkt een verdwenen model (bv. een preview dat Google intrekt)
/// meteen, en niet pas na de les.
/// </summary>
public static class Health
{
    /// <param name="ConfigKey">instelling die naar haar standaardwaarde terug kan om het probleem op te lossen</param>
    /// <param name="Model">het model dat niet werkt: ook andere instellingen met dit model gaan dan terug naar de standaard</param>
    public record Problem(string Text, string? ConfigKey = null, string? Model = null);

    /// <param name="Offline">Gemini was niet bereikbaar (netwerk of drukte): niets kunnen controleren</param>
    public record Report(List<Problem> Problems, List<string> Passed, bool Offline);

    public static readonly (string Key, string Label)[] GeminiRoles =
    [
        ("live_model", "live-transcriptie en vaktaal"),
        ("final_model", "eindtranscriptie"),
        ("summary_model", "les-samenvatting, quiz en vragen"),
    ];

    /// <summary>Woorden die in de proeftranscriptie terug moeten komen (minstens 3 van de 4). proefzin.wav is de opname
    /// uit Notulist (Windows-stem Bart, 7 s); ze noemt dus "Notulist".</summary>
    static readonly string[] Expected = ["proef", "transcriptie", "notulist", "zonnig"];

    const string Prompt = "Schrijf letterlijk uit wat er in deze opname in het Nederlands gezegd wordt. Alleen de tekst, " +
                          "zonder sprekernamen, tijden of uitleg.";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static bool TranscriptOk(string text)
    {
        var t = text.ToLowerInvariant();
        return Expected.Count(t.Contains) >= 3;
    }

    /// <summary>Gekozen Gemini-modellen die niet (meer) in de lijst van Google staan.</summary>
    public static List<Problem> MissingModels(ISet<string> available, Func<string, string> setting) =>
        Missing(available, setting, GeminiRoles, "Gemini", "Google");

    static List<Problem> Missing(ISet<string> available, Func<string, string> setting,
                                 (string Key, string Label)[] roles, string kind, string vendor)
    {
        var list = new List<Problem>();
        foreach (var (k, label) in roles)
        {
            var m = setting(k);
            if (m == "" || available.Contains(m)) continue;
            var def = Config.Default(k) is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            bool canReset = def != null && def != m && available.Contains(def);
            list.Add(new($"Het {kind}-model '{m}' ({label}) bestaat niet meer bij {vendor}." +
                         (canReset ? $" Het standaardmodel is {def}." : " Kies een ander model bij Instellingen."),
                         canReset ? k : null, m));
        }
        return list;
    }

    /// <summary>Alle Gemini-modellen die generateContent kennen, zonder "models/".</summary>
    public static async Task<HashSet<string>> GeminiModels(string key, CancellationToken ct = default)
    {
        var set = new HashSet<string>();
        string? page = null;
        do
        {
            var url = "https://generativelanguage.googleapis.com/v1beta/models?pageSize=1000" +
                      (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("x-goog-api-key", key);
            var data = await Send(req, ct);
            foreach (var m in data["models"]?.AsArray() ?? new JsonArray())
                if (m?["supportedGenerationMethods"]?.AsArray().Any(x => x?.GetValue<string>() == "generateContent") == true)
                    set.Add((m["name"]?.GetValue<string>() ?? "").Replace("models/", ""));
            page = data["nextPageToken"]?.GetValue<string>() is { Length: > 0 } p ? p : null;
        } while (page != null);
        return set;
    }

    /// <summary>Alle Claude-modellen die de sleutel mag gebruiken.</summary>
    public static async Task<HashSet<string>> ClaudeModels(string key, CancellationToken ct = default)
    {
        var set = new HashSet<string>();
        string? after = null;
        do
        {
            var url = "https://api.anthropic.com/v1/models?limit=1000" + (after is null ? "" : "&after_id=" + Uri.EscapeDataString(after));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("x-api-key", key);
            req.Headers.Add("anthropic-version", "2023-06-01");
            var data = await Send(req, ct);
            foreach (var m in data["data"]?.AsArray() ?? new JsonArray())
                if (m?["id"]?.GetValue<string>() is { Length: > 0 } id) set.Add(id);
            after = data["has_more"]?.GetValue<bool>() == true ? data["last_id"]?.GetValue<string>() : null;
        } while (after != null);
        return set;
    }

    /// <summary>Alle OpenAI-modellen die de sleutel mag gebruiken.</summary>
    public static async Task<HashSet<string>> OpenAiModels(string key, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.openai.com/v1/models");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var data = await Send(req, ct);
        return (data["data"]?.AsArray() ?? new JsonArray())
            .Select(m => m?["id"]?.GetValue<string>() ?? "").Where(id => id != "").ToHashSet();
    }

    static async Task<JsonNode> Send(HttpRequestMessage req, CancellationToken ct)
    {
        using var resp = await Http.SendAsync(req, ct);
        var txt = await resp.Content.ReadAsStringAsync(ct);
        if (resp.IsSuccessStatusCode) return JsonNode.Parse(txt)!;
        var code = (int)resp.StatusCode;
        throw new AiException(AiException.Describe(code, txt),
                              transient: code is 429 or >= 500, setup: code is 400 or 401 or 403);
    }

    public static async Task<Report> Run(CancellationToken ct = default)
    {
        var problems = new List<Problem>();
        var passed = new List<string>();
        if (Gemini.Fake || Keys.Gemini is not string key) return new(problems, passed, false);

        HashSet<string> models;
        try
        {
            models = await GeminiModels(key, ct);
            passed.Add("Gemini-sleutel");
        }
        catch (Exception e) when (AiException.IsTransient(e))
        {
            Log.Write("controle: Gemini niet bereikbaar: " + e.Message);
            return new(problems, passed, true);
        }
        catch (Exception e)
        {
            problems.Add(new("De Gemini-sleutel wordt geweigerd (" + e.Message + "). Vul een geldige sleutel in bij Instellingen."));
            return new(problems, passed, false);
        }
        // summary_model telt alleen als Gemini de tekst schrijft
        var roles = GeminiRoles.Where(r => r.Key != "summary_model" || TextAi.Current == TextAi.Gemini_).ToArray();
        var missing = Missing(models, Config.Str, roles, "Gemini", "Google");
        problems.AddRange(missing);
        if (missing.Count == 0) passed.Add("Gemini-modellen");

        // echte proef per model: live (geen denkbudget) en eind (zoals in de app) met audio; tekstmodel met een vraag.
        // Een model in de lijst kan toch geweigerd worden (bv. "no longer available to new users"): dat blijkt pas hier.
        var wavPath = Path.Combine(AppContext.BaseDirectory, "Assets", "proefzin.wav");
        var wav = File.Exists(wavPath) ? await File.ReadAllBytesAsync(wavPath, ct) : null;
        if (wav is null) Log.Write("controle: proefzin.wav ontbreekt, proeftranscriptie overgeslagen");
        var tests = new List<(string Key, string Model, int? Thinking, bool Audio)>();
        foreach (var (k, think, audio) in new[] { ("live_model", (int?)0, true), ("final_model", 1024, true), ("summary_model", null, false) })
        {
            if (!roles.Any(r => r.Key == k) || (audio && wav is null)) continue;
            var m = Config.Str(k);
            if (models.Contains(m) && tests.All(t => t.Model != m)) tests.Add((k, m, think, audio));
        }
        foreach (var (k, m, thinking, audio) in tests)
        {
            var sw = Stopwatch.StartNew();
            var what = audio ? "proeftranscriptie" : "proefvraag";
            try
            {
                var parts = audio ? new JsonArray(Gemini.Audio(wav!), Gemini.Text(Prompt))
                                  : new JsonArray(Gemini.Text("Antwoord met één woord: wat is de hoofdstad van België?"));
                var t = await Gemini.Generate(m, parts, thinking: thinking, timeoutSec: 90, maxTokens: 4096, attempts: 2, ct: ct);
                Log.Write($"controle: {what} {m} ({sw.Elapsed.TotalSeconds:0.0} s): {Short(t)}");
                if (audio ? TranscriptOk(t) : t.Contains("Brussel", StringComparison.OrdinalIgnoreCase)) passed.Add($"{what} {m}");
                else problems.Add(new($"De {what} met {m} gaf een onverwacht resultaat: \"{Short(t)}\""));
            }
            catch (Exception e)
            {
                Log.Write($"controle: {what} {m} mislukt: {e.Message}");
                if (AiException.IsQuota(e))
                    problems.Add(new($"Gemini weigert: het tegoed of quotum van je Google-project is op ({Short(e.Message)}). " +
                                     "Vul aan op aistudio.google.com (Billing); zonder tegoed werkt de transcriptie niet."));
                else if (AiException.ModelGone(e))
                {
                    var def = Config.Default(k) is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                    bool canReset = def != null && def != m && models.Contains(def);
                    problems.Add(new($"Het Gemini-model '{m}' is niet (meer) beschikbaar voor jouw sleutel ({Short(e.Message)})." +
                                     (canReset ? $" Het standaardmodel is {def}." : " Kies een ander model bij Instellingen."),
                                     canReset ? k : null, m));
                }
                else
                    problems.Add(new($"De {what} met {m} mislukte: {Short(e.Message)}" +
                                     (AiException.IsTransient(e) ? " (netwerk of drukte bij Google; later opnieuw proberen)" : "")));
            }
        }

        // Claude of ChatGPT: alleen als die de tekst schrijft (zonder sleutel meldt Instellingen dat al)
        var p = TextAi.Current;
        if (p != TextAi.Gemini_ && TextAi.Key(p) is string tk)
        {
            var vendor = p == TextAi.Claude ? "Anthropic" : "OpenAI";
            var kind = p == TextAi.Claude ? "Claude" : "ChatGPT";
            try
            {
                var avail = p == TextAi.Claude ? await ClaudeModels(tk, ct) : await OpenAiModels(tk, ct);
                var miss = Missing(avail, Config.Str, [(p.ModelKey, "les-samenvatting, quiz en vragen")], kind, vendor);
                problems.AddRange(miss);
                if (miss.Count == 0) passed.Add(kind);
            }
            catch (Exception e) when (AiException.IsTransient(e)) { Log.Write($"controle: {kind} niet bereikbaar: " + e.Message); }
            catch (Exception e)
            {
                problems.Add(new($"De {vendor}-sleutel wordt geweigerd ({Short(e.Message)}). Kijk hem na bij Instellingen."));
            }
        }
        Log.Write("controle bij opstart: " + (problems.Count == 0 ? "in orde" : (problems.Count == 1 ? "1 probleem" : problems.Count + " problemen")) +
                  (passed.Count > 0 ? " - goed: " + string.Join(", ", passed) : ""));
        foreach (var pr in problems) Log.Write("controle: " + pr.Text);
        return new(problems, passed, false);
    }

    static string Short(string s)
    {
        s = s.ReplaceLineEndings(" ").Trim();
        return s.Length > 160 ? s[..160] + "…" : s;
    }
}
