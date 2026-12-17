using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Kortom;

public class AiException(string message, bool transient = false, bool setup = false) : Exception(message)
{
    /// <summary>Netwerkfout, time-out of tijdelijke serverfout (429/5xx): later opnieuw proberen heeft zin.</summary>
    public bool Transient { get; } = transient;

    /// <summary>
    /// Fout in de instellingen (geen of ongeldige sleutel, geen toegang, onbekend model): elk volgend verzoek mislukt
    /// net zo, dus terugvallen op iets anders heeft geen zin. De gebruiker moet eerst de instellingen aanpassen.
    /// </summary>
    public bool Setup { get; } = setup;

    public static bool IsTransient(Exception e) =>
        e is AiException { Transient: true } or HttpRequestException or TaskCanceledException ||
        e.InnerException is { } i && IsTransient(i);

    public static bool IsSetup(Exception e) =>
        e is AiException { Setup: true } || e.InnerException is { } i && IsSetup(i);

    /// <summary>Ongeldige sleutel (400 API_KEY_INVALID), geen toegang (401/403) of onbekend model (404).</summary>
    public static bool IsSetupStatus(HttpStatusCode code, string body) =>
        code is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound ||
        code == HttpStatusCode.BadRequest &&
        (body.Contains("API_KEY_INVALID") || body.Contains("API key not valid", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Google Gemini via REST (generateContent).</summary>
public static class Gemini
{
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    public static bool Fake => Environment.GetEnvironmentVariable("KORTOM_FAKE") == "1";
    /// <summary>Alleen voor tests (testmodus): doen alsof Gemini onbereikbaar is.</summary>
    public static volatile bool FakeOffline;
    /// <summary>Alleen voor tests (testmodus): doen alsof de sleutel ongeldig is.</summary>
    public static volatile bool FakeBadKey;

    public static JsonObject Text(string t) => new() { ["text"] = t };

    public static JsonObject Audio(byte[] wav) => Inline("audio/wav", wav);

    /// <summary>Bestand mee in de aanvraag (afbeelding, pdf); samen hoogstens ± 20 MB per aanvraag.</summary>
    public static JsonObject Inline(string mime, byte[] data) =>
        new() { ["inlineData"] = new JsonObject { ["mimeType"] = mime, ["data"] = Convert.ToBase64String(data) } };

    /// <summary>Verwijzing naar een bestand dat met <see cref="Upload"/> opgeladen werd.</summary>
    public static JsonObject FileRef(string mime, string uri) =>
        new() { ["fileData"] = new JsonObject { ["mimeType"] = mime, ["fileUri"] = uri } };

    /// <summary>
    /// Groot bestand (bv. een pdf van 30 MB) opladen via de Files API; Google bewaart het 48 uur. Geeft de fileUri terug
    /// zodra het bestand verwerkt is.
    /// </summary>
    public static async Task<string> Upload(byte[] data, string mime, string displayName, CancellationToken ct = default)
    {
        if (Fake)
        {
            await Task.Delay(100, ct);
            return "https://example.invalid/files/testmodus-" + data.Length;
        }
        var key = Keys.Gemini ?? throw new AiException("Geen Gemini API-sleutel. Vul hem in bij Instellingen.", setup: true);
        try
        {
            // 1. resumable upload starten
            using var start = new HttpRequestMessage(HttpMethod.Post, "https://generativelanguage.googleapis.com/upload/v1beta/files")
            {
                Content = new StringContent(new JsonObject { ["file"] = new JsonObject { ["display_name"] = displayName } }.ToJsonString(),
                                            Encoding.UTF8, "application/json"),
            };
            start.Headers.Add("x-goog-api-key", key);
            start.Headers.Add("X-Goog-Upload-Protocol", "resumable");
            start.Headers.Add("X-Goog-Upload-Command", "start");
            start.Headers.Add("X-Goog-Upload-Header-Content-Length", data.Length.ToString());
            start.Headers.Add("X-Goog-Upload-Header-Content-Type", mime);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMinutes(10));
            using var r1 = await Http.SendAsync(start, cts.Token);
            if (!r1.IsSuccessStatusCode)
            {
                var b1 = await r1.Content.ReadAsStringAsync(cts.Token);
                throw new AiException($"Opladen starten: HTTP {(int)r1.StatusCode}: {Trunc(b1, 300)}",
                                      (int)r1.StatusCode is 429 or >= 500, AiException.IsSetupStatus(r1.StatusCode, b1));
            }
            var uploadUrl = r1.Headers.TryGetValues("X-Goog-Upload-URL", out var v) ? v.First()
                            : throw new AiException("Opladen: geen upload-adres ontvangen");
            // 2. alles in één keer doorsturen en afsluiten
            using var put = new HttpRequestMessage(HttpMethod.Post, uploadUrl) { Content = new ByteArrayContent(data) };
            put.Headers.Add("X-Goog-Upload-Offset", "0");
            put.Headers.Add("X-Goog-Upload-Command", "upload, finalize");
            using var r2 = await Http.SendAsync(put, cts.Token);
            var txt = await r2.Content.ReadAsStringAsync(cts.Token);
            if (!r2.IsSuccessStatusCode)
                throw new AiException($"Opladen: HTTP {(int)r2.StatusCode}: {Trunc(txt, 300)}", (int)r2.StatusCode is 429 or >= 500);
            var file = JsonNode.Parse(txt)?["file"];
            var name = file?["name"]?.ToString() ?? throw new AiException("Opladen: onverwacht antwoord");
            var uri = file?["uri"]?.ToString() ?? throw new AiException("Opladen: geen fileUri");
            // 3. wachten tot Google het bestand verwerkt heeft
            for (var state = file?["state"]?.ToString(); state == "PROCESSING";)
            {
                await Task.Delay(2000, cts.Token);
                using var get = new HttpRequestMessage(HttpMethod.Get, $"https://generativelanguage.googleapis.com/v1beta/{name}");
                get.Headers.Add("x-goog-api-key", key);
                using var r3 = await Http.SendAsync(get, cts.Token);
                var b3 = await r3.Content.ReadAsStringAsync(cts.Token);
                if (!r3.IsSuccessStatusCode)
                {
                    // tijdelijke fout bij het opvragen: blijven wachten (binnen de time-out van 10 min) in plaats van
                    // verder te gaan met een bestand dat nog niet klaar is
                    if ((int)r3.StatusCode is 429 or >= 500)
                    {
                        Log.Write($"opladen: status opvragen gaf HTTP {(int)r3.StatusCode}, nieuwe poging");
                        continue;
                    }
                    throw new AiException($"Opladen: status opvragen gaf HTTP {(int)r3.StatusCode}: {Trunc(b3, 300)}",
                                          setup: AiException.IsSetupStatus(r3.StatusCode, b3));
                }
                state = JsonNode.Parse(b3)?["state"]?.ToString();
                if (state == "FAILED") throw new AiException($"Google kon {displayName} niet verwerken.");
                if (state is not ("ACTIVE" or "PROCESSING"))
                    throw new AiException($"Google heeft {displayName} niet verwerkt (status {state ?? "onbekend"}).");
            }
            Log.Write($"opgeladen: {displayName} ({data.Length / 1024} kB) als {name}");
            return uri;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new AiException("Opladen: netwerkfout of time-out: " + e.Message, true);
        }
    }

    public static async Task<string> Generate(string model, JsonArray parts, double temperature = 0, int? thinking = null,
                                              int timeoutSec = 240, int maxTokens = 8192, int attempts = 4,
                                              CancellationToken ct = default, bool json = false, string? fake = null,
                                              string? system = null, bool dedupe = true)
    {
        if (Fake)
        {
            await Task.Delay(300, ct);
            if (FakeOffline) throw new AiException("Netwerkfout of time-out: (testmodus, offline)", true);
            if (FakeBadKey) throw new AiException("HTTP 400: API key not valid (testmodus)", setup: true);
            if (fake != null) return fake;
            return parts.Any(p => p is JsonObject o && o["inlineData"]?["mimeType"]?.ToString() == "audio/wav")
                ? "(testmodus) De leerkracht legt iets uit."
                : "### In één oogopslag\n- (testmodus)";
        }
        var key = Keys.Gemini ?? throw new AiException("Geen Gemini API-sleutel. Vul hem in bij Instellingen.", setup: true);
        bool transient = false;
        var gen = new JsonObject { ["temperature"] = temperature, ["maxOutputTokens"] = maxTokens };
        if (thinking is int tb) gen["thinkingConfig"] = new JsonObject { ["thinkingBudget"] = tb };
        if (json) gen["responseMimeType"] = "application/json";
        var request = new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = parts.DeepClone() }),
            ["generationConfig"] = gen,
        };
        if (system is { Length: > 0 }) request["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(Text(system)) };
        var body = request.ToJsonString();
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";
        string last = "";
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            bool retry = attempt < attempts - 1;
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("x-goog-api-key", key);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
            try
            {
                using var resp = await Http.SendAsync(req, cts.Token);
                var txt = await resp.Content.ReadAsStringAsync(cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    last = $"HTTP {(int)resp.StatusCode}: {Trunc(txt, 300)}";
                    transient = resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError
                            or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
                    if (retry && resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError
                            or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
                    {
                        Log.Write($"{model}: {Trunc(last, 100)} - nieuwe poging");
                        await Task.Delay(TimeSpan.FromSeconds(3 * (attempt + 1) * (attempt + 1)), ct);
                        continue;
                    }
                    throw new AiException(last, transient, AiException.IsSetupStatus(resp.StatusCode, txt));
                }
                var data = JsonNode.Parse(txt)!;
                var cand = data["candidates"]?[0]
                           ?? throw new AiException($"Geen antwoord van {model}: {Trunc(data["promptFeedback"]?.ToJsonString() ?? txt, 300)}");
                var sb = new StringBuilder();
                foreach (var p in cand["content"]?["parts"]?.AsArray() ?? new JsonArray())
                    if (p?["thought"]?.GetValue<bool>() != true)
                        sb.Append(p?["text"]?.GetValue<string>() ?? "");
                if (cand["finishReason"]?.GetValue<string>() == "MAX_TOKENS")
                    Log.Write($"{model}: antwoord afgekapt, herhalingen verwijderd");
                // herhalingen weghalen is voor uitgeschreven spraak; JSON (quiz) en antwoorden (inspringing) zou het beschadigen
                return json || !dedupe ? sb.ToString().Trim() : Util.Dedupe(sb.ToString().Trim());
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                last = "Netwerkfout of time-out: " + e.Message;
                transient = true;
                if (!retry) throw new AiException(last, true);
                Log.Write($"{model}: {Trunc(last, 100)} - nieuwe poging");
                await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct);
            }
        }
        throw new AiException(last, transient);
    }

    static string Trunc(string s, int n) => s.Length <= n ? s : s[..n];

    /// <summary>Sleutel nakijken met een lichte aanvraag (lijst van modellen). null = goed, anders de fout.</summary>
    public static Task<string?> CheckKey(string key) =>
        KeyCheck.Run(Fake, "https://generativelanguage.googleapis.com/v1beta/models?pageSize=1",
                     r => r.Headers.Add("x-goog-api-key", key));
}

static class KeyCheck
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task<string?> Run(bool fake, string url, Action<HttpRequestMessage> auth)
    {
        if (fake)
        {
            await Task.Delay(200);
            return null;
        }
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            auth(req);
            using var resp = await Http.SendAsync(req);
            if (resp.IsSuccessStatusCode) return null;
            return (int)resp.StatusCode switch
            {
                400 or 401 or 403 => "de sleutel wordt geweigerd (ongeldig of ingetrokken)",
                429 => "te veel aanvragen of tegoed op; de sleutel zelf lijkt wel geldig",
                _ => $"HTTP {(int)resp.StatusCode}",
            };
        }
        catch (Exception e) { return "geen verbinding: " + e.Message; }
    }
}
