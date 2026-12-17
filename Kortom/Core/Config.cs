using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kortom;

/// <summary>Instellingen in %LOCALAPPDATA%\Kortom\config.json.</summary>
public static class Config
{
    static readonly object Lock = new();
    static JsonObject _data = new();

    public static string Path { get; } = Environment.GetEnvironmentVariable("KORTOM_CONFIG") is { Length: > 0 } p
        ? p
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kortom", "config.json");

    static readonly Dictionary<string, JsonNode> Defaults = new()
    {
        ["live_model"] = "gemini-2.5-flash",
        ["final_model"] = "gemini-2.5-pro",
        ["summary_model"] = "gemini-2.5-pro",
        // samenvatting, quiz en vragen: "gemini", "claude" of "openai" (transcriptie blijft altijd Gemini)
        ["text_ai"] = "gemini",
        ["claude_model"] = "claude-opus-5-5",
        ["openai_model"] = "gpt-5.5",
        ["auto_update"] = true,
        ["update_checked"] = "",
        ["final_group_seconds"] = 180,
        ["final_workers"] = 4,
        ["live_workers"] = 2,
        ["data_dir"] = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Kortom"),
        ["mic"] = "",
        ["silence_warn_seconds"] = 60,
        ["network_wait_seconds"] = 900,
        ["language"] = "auto",
        ["output_language"] = "nl",
        ["subjects"] = new JsonArray(Subjects.Defaults.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
        ["subject"] = "",
        ["level"] = "",
        // per vak: woordenlijst en leerkracht, onthouden voor de volgende les van dat vak
        ["per_subject"] = new JsonObject(),
    };

    /// <summary>De standaardwaarde van een instelling (voor "standaard herstellen" in het instellingenvenster).</summary>
    public static JsonNode? Default(string key) => Defaults.GetValueOrDefault(key)?.DeepClone();

    static Config()
    {
        try
        {
            if (File.Exists(Path))
                _data = JsonNode.Parse(File.ReadAllText(Path)) as JsonObject ?? new();
        }
        catch (Exception e) { Log.Write("config.json onleesbaar: " + e.Message); }
    }

    static JsonNode? Get(string key)
    {
        lock (Lock)
            return _data.TryGetPropertyValue(key, out var v) && v is not null ? v : Defaults.GetValueOrDefault(key);
    }

    public static string Str(string key) => Get(key) is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    public static int Int(string key) => Get(key) is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
    public static bool Bool(string key) => Get(key) is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    public static List<string> List(string key) =>
        Get(key) is JsonArray a ? a.Select(x => x?.GetValue<string>() ?? "").Where(x => x != "").ToList() : new();

    /// <summary>Kopie van een samengestelde waarde (object of lijst), of null.</summary>
    public static JsonNode? Node(string key)
    {
        lock (Lock) return Get(key)?.DeepClone();
    }

    public static string DataDir =>
        Environment.GetEnvironmentVariable("KORTOM_DATA") is { Length: > 0 } d ? d : Str("data_dir");

    public static void Set(string key, JsonNode? value)
    {
        lock (Lock)
        {
            _data[key] = value;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                File.WriteAllText(Path, _data.ToJsonString(new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
            }
            catch (Exception e) { Log.Write("config.json bewaren mislukt: " + e.Message); }
        }
    }

    public static void Set(string key, IEnumerable<string> list) =>
        Set(key, new JsonArray(list.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()));

    public static JsonObject Models() => new()
    {
        ["live_model"] = Str("live_model"), ["final_model"] = Str("final_model"), ["summary_model"] = Str("summary_model"),
        ["text_ai"] = Str("text_ai"), ["claude_model"] = Str("claude_model"), ["openai_model"] = Str("openai_model"),
    };

    /// <summary>Onthouden waarde per vak (woordenlijst, leerkracht), of "".</summary>
    public static string ForSubject(string subject, string key)
    {
        lock (Lock)
            return Get("per_subject") is JsonObject o && o[subject.Trim()] is JsonObject s && s[key] is JsonValue v &&
                   v.TryGetValue<string>(out var r) ? r : "";
    }

    public static void SetForSubject(string subject, string key, string value)
    {
        subject = subject.Trim();
        if (subject == "" || ForSubject(subject, key) == value) return;
        var all = Node("per_subject") as JsonObject ?? new JsonObject();
        var s = all[subject] as JsonObject ?? new JsonObject();
        s[key] = value;
        all[subject] = s.DeepClone();
        Set("per_subject", all);
    }
}

public static class Keys
{
    /// <summary>Sleutel uit de omgeving, of uit HKCU\Environment (setx-waarde zonder nieuwe aanmelding).</summary>
    public static string? Env(string name)
    {
        var v = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(v) && !ProcessOnly)
            v = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
        return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }

    /// <summary>Dezelfde variabele als Notulist: wie beide gebruikt, vult de sleutel maar één keer in.</summary>
    public static string? Gemini => Env("GEMINI_API_KEY");

    /// <summary>
    /// Met een eigen config.json (KORTOM_CONFIG, tests) blijft een sleutel in dit proces: de echte sleutels van de
    /// gebruiker in Windows worden dan nooit overschreven.
    /// </summary>
    public static bool ProcessOnly => Environment.GetEnvironmentVariable("KORTOM_CONFIG") is { Length: > 0 };

    /// <summary>Sleutel bewaren (null of leeg = verwijderen) als Windows-omgevingsvariabele van deze gebruiker.</summary>
    public static void Set(string name, string? value)
    {
        value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        Environment.SetEnvironmentVariable(name, value);                     // dit proces: meteen in gebruik
        if (!ProcessOnly)
            Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User);   // HKCU\Environment
        Log.Write($"{name} {(value is null ? "verwijderd" : "bewaard")}{(ProcessOnly ? " (alleen dit proces)" : "")}");
    }

    /// <summary>Kort teken dat een sleutel er is, zonder hem te tonen.</summary>
    public static string Describe(string? key) => key is null ? "niet ingesteld" : "ingesteld";
}

public static class Log
{
    public static event Action<string>? Line;
    static readonly object L = new();

    const long MaxSize = 5_000_000;           // daarboven wordt het logboek kortom.vorige.log
    const int MaxSteps = 40;
    static readonly Queue<string> Steps = new();

    public static string FilePath => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Config.Path)!, "kortom.log");

    public static void Write(string msg)
    {
        var line = DateTime.Now.ToString("HH:mm:ss ") + msg;
        System.Diagnostics.Debug.WriteLine(line);
        lock (L)
        {
            try
            {
                var path = FilePath;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaxSize)
                    File.Move(path, System.IO.Path.ChangeExtension(path, ".vorige.log"), true);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch { /* logboek is niet belangrijk genoeg om op te falen */ }
        }
        Line?.Invoke(line);
    }

    /// <summary>Begin van een sessie: datum, versie en Windows-versie (de regels zelf hebben alleen een uur).</summary>
    public static void Start(string version)
    {
        Write($"===== Kortom {version} gestart op {DateTime.Now:yyyy-MM-dd}, Windows {Environment.OSVersion.Version}, " +
              $".NET {Environment.Version}, proces {Environment.ProcessId}");
    }

    /// <summary>Een handeling van de gebruiker onthouden (niet naar het bestand); bij een fout komen de laatste mee in het logboek.</summary>
    public static void Step(string what)
    {
        lock (L)
        {
            Steps.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff ") + what);
            while (Steps.Count > MaxSteps) Steps.Dequeue();
        }
    }

    /// <summary>Een onverwachte fout volledig in het logboek: soort, foutcode, melding, stapelspoor, onderliggende fouten en de laatste handelingen.</summary>
    public static void Crash(string where, Exception? ex, string? message = null)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"!!!!! ONVERWACHTE FOUT ({where})");
        if (!string.IsNullOrWhiteSpace(message)) sb.AppendLine("melding: " + message.Trim());
        for (var (e, depth) = (ex, 0); e is not null && depth < 6; e = e.InnerException, depth++)
        {
            sb.AppendLine($"{(depth == 0 ? "fout" : "onderliggend")}: {e.GetType().FullName} (0x{e.HResult:X8})");
            sb.AppendLine("  " + e.Message.Trim().Replace("\n", "\n  "));
            if (!string.IsNullOrWhiteSpace(e.StackTrace)) sb.AppendLine(e.StackTrace.TrimEnd());
        }
        string[] steps;
        lock (L) steps = Steps.ToArray();
        sb.AppendLine("laatste handelingen:" + (steps.Length == 0 ? " (geen)" : ""));
        foreach (var s in steps) sb.AppendLine("  " + s);
        Write(sb.ToString().TrimEnd());
    }
}
