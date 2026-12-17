using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Kortom;

public class AiException(string message, bool transient = false, bool setup = false, bool quota = false) : Exception(message)
{
    /// <summary>
    /// Tegoed of quotum op (HTTP 402, of 429 "exceeded your current quota"): ook tijdelijk (na opwaarderen of na een
    /// minuut gaat het weer), maar snel opnieuw proberen heeft geen zin en de gebruiker moet het weten.
    /// </summary>
    public bool Quota { get; } = quota;

    public static bool IsQuota(Exception e) =>
        e is AiException { Quota: true } || e.InnerException is { } i && IsQuota(i);

    /// <summary>
    /// Foutantwoord als één regel: "HTTP 429 RESOURCE_EXHAUSTED: You exceeded ..." in plaats van het volledige JSON-blok
    /// (dat maakte het logboek bij een fout tienduizenden regels lang).
    /// </summary>
    public static string Describe(int code, string body, int max = 220)
    {
        string? msg = null, status = null;
        try
        {
            var err = JsonNode.Parse(body)?["error"];
            msg = err?["message"]?.GetValue<string>();
            status = err?["status"]?.GetValue<string>();
        }
        catch { }
        msg = (msg ?? body).ReplaceLineEndings(" ").Trim();
        if (msg.Length > max) msg = msg[..max] + "…";
        return $"HTTP {code}{(status is { Length: > 0 } ? " " + status : "")}: {msg}";
    }

    /// <summary>Is dit foutantwoord een leeg tegoed of een opgebruikt quotum?</summary>
    public static bool QuotaBody(int code, string body) =>
        code == 402 || code == 429 && (body.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
                                       body.Contains("credits", StringComparison.OrdinalIgnoreCase) ||
                                       body.Contains("billing", StringComparison.OrdinalIgnoreCase));

    /// <summary>Model bestaat niet (meer), of niet meer voor nieuwe gebruikers (HTTP 404).</summary>
    public static bool ModelGone(Exception e) =>
        e.Message.StartsWith("HTTP 404") || e.Message.Contains("no longer available", StringComparison.OrdinalIgnoreCase) ||
        e.InnerException is { } i && ModelGone(i);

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

/// <summary>
/// Gedeelde pauze per AI-dienst (circuit breaker, overgenomen uit Notulist 2.10-2.11). Is het tegoed of quotum op, dan
/// stuurt niemand nog aanvragen naar die dienst tot de pauze voorbij is: niet elk stuk, de eindtranscriptie en de
/// controle afzonderlijk. Daarna mag precies één verkennende aanvraag door; lukt die, dan is de pauze opgeheven, anders
/// wordt ze langer (tot 10 minuten). Een wachttijd die de dienst zelf opgeeft (Retry-After, retryDelay) gaat voor.
/// </summary>
public static class Breaker
{
    /// <summary>Eerste pauze; tests zetten dit korter.</summary>
    public static TimeSpan BaseDelay = TimeSpan.FromSeconds(30);
    public static TimeSpan MaxDelay = TimeSpan.FromMinutes(10);

    record State(DateTime Until, int Fails, bool Probing);
    static readonly Dictionary<string, State> S = new();
    // per dienst een teller die bij elke quotumfout ophoogt: een aanvraag die vertrok vóór die fout, bewijst bij succes niet
    // dat het quotum terug is en mag de pauze dus niet opheffen
    static readonly Dictionary<string, long> Epoch = new();
    static readonly object L = new();

    /// <summary>Tot wanneer deze dienst gepauzeerd is, of null.</summary>
    public static DateTime? PausedUntil(string service)
    {
        lock (L) return S.TryGetValue(service, out var s) ? s.Until : null;
    }

    /// <summary>
    /// Mag er een aanvraag naar deze dienst? Zo niet: een AiException (tijdelijk, quotum) zonder iets te versturen.
    /// Geeft een kaartje terug voor <see cref="Success"/>.
    /// </summary>
    public static long Enter(string service)
    {
        lock (L)
        {
            var ticket = Epoch.GetValueOrDefault(service);
            if (!S.TryGetValue(service, out var s)) return ticket;
            var now = DateTime.Now;
            // Eén verkenner tegelijk; de rest wacht. Mislukt hij zonder uitsluitsel (netwerkfout, geannuleerd), dan mag na
            // die termijn vanzelf een nieuwe proef, zodat niets blijft hangen.
            if (now >= s.Until)
            {
                S[service] = s with { Probing = true, Until = now + BaseDelay };
                Log.Write($"{service}: pauze voorbij, één proefaanvraag");
                return ticket;
            }
            throw new AiException($"{service}: tegoed of quotum op; Kortom pauzeert de aanvragen tot {s.Until:HH:mm:ss}",
                                  transient: true, quota: true);
        }
    }

    /// <summary>Aanvraag gelukt: de pauze opheffen, tenzij er sinds haar vertrek (kaartje uit <see cref="Enter"/>) een quotumfout kwam.</summary>
    public static void Success(string service, long ticket)
    {
        lock (L)
            if (ticket == Epoch.GetValueOrDefault(service) && S.Remove(service)) Log.Write($"{service}: aanvragen lukken weer, pauze opgeheven");
    }

    /// <param name="retryAfter">wachttijd die de dienst zelf opgaf, of null</param>
    public static void Quota(string service, TimeSpan? retryAfter = null)
    {
        lock (L)
        {
            int fails = S.TryGetValue(service, out var s) ? s.Fails + 1 : 1;
            var wait = TimeSpan.FromTicks(Math.Min(MaxDelay.Ticks, BaseDelay.Ticks * (1L << Math.Min(fails - 1, 10))));
            if (retryAfter is { } ra && ra > wait) wait = ra > MaxDelay ? MaxDelay : ra;
            S[service] = new State(DateTime.Now + wait, fails, false);
            Epoch[service] = Epoch.GetValueOrDefault(service) + 1;
            Log.Write($"{service}: tegoed of quotum op - pauze van {wait.TotalSeconds:0} s voor alle aanvragen");
        }
    }

    /// <summary>Wachttijd uit een foutantwoord: Retry-After-kop of Gemini's "retryDelay": "30s".</summary>
    public static TimeSpan? RetryAfter(HttpResponseMessage? resp, string body)
    {
        if (resp?.Headers.RetryAfter is { } ra)
        {
            if (ra.Delta is { } d) return d;
            if (ra.Date is { } dt) return dt - DateTimeOffset.Now;
        }
        var m = System.Text.RegularExpressions.Regex.Match(body, @"""retryDelay""\s*:\s*""(\d+(?:\.\d+)?)s""");
        return m.Success ? TimeSpan.FromSeconds(double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)) : null;
    }

    /// <summary>Alleen voor tests.</summary>
    public static void Reset()
    {
        lock (L)
        {
            S.Clear();
            Epoch.Clear();
        }
    }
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

    /// <summary>Alleen voor tests (testmodus): doen alsof het tegoed op is (HTTP 402).</summary>
    public static volatile bool FakeQuota;
    /// <summary>Alleen voor tests (testmodus): eigen antwoord per aanvraag (tekst, finishReason), of null voor het gewone.</summary>
    public static Func<string, JsonArray, (string Text, string Finish)?>? FakeResponse;
    /// <summary>Aantal aanvragen dat echt vertrok (ook in testmodus); niet geteld: wat de gedeelde pauze tegenhield.</summary>
    public static int Requests;

    public const string Service = "Gemini";

    /// <summary>
    /// Tekst van Gemini. Een afgekapt antwoord (MAX_TOKENS) komt terug zoals het is; wie moet weten of het volledig is,
    /// gebruikt <see cref="GenerateFull"/>. Geen tekst door een filter of een andere reden: AiException.
    /// </summary>
    public static async Task<string> Generate(string model, JsonArray parts, double temperature = 0, int? thinking = null,
                                              int timeoutSec = 240, int maxTokens = 8192, int attempts = 4,
                                              CancellationToken ct = default, bool json = false, string? fake = null,
                                              string? system = null, bool dedupe = true) =>
        (await GenerateFull(model, parts, temperature, thinking, timeoutSec, maxTokens, attempts, ct, json, fake, system, dedupe)).Text;

    /// <summary>Als <see cref="Generate"/>, met de finishReason (STOP, MAX_TOKENS).</summary>
    public static async Task<(string Text, string Finish)> GenerateFull(string model, JsonArray parts, double temperature = 0,
                                              int? thinking = null, int timeoutSec = 240, int maxTokens = 8192, int attempts = 4,
                                              CancellationToken ct = default, bool json = false, string? fake = null,
                                              string? system = null, bool dedupe = true)
    {
        // herhalingen weghalen is voor uitgeschreven spraak; JSON (quiz) en antwoorden (inspringing) zou het beschadigen
        bool clean = !json && dedupe;
        var ticket = Breaker.Enter(Service);
        if (Fake)
        {
            Interlocked.Increment(ref Requests);
            await Task.Delay(300, ct);
            if (FakeOffline) throw new AiException("Netwerkfout of time-out: (testmodus, offline)", true);
            if (FakeQuota)
            {
                Breaker.Quota(Service);
                throw new AiException("HTTP 402 RESOURCE_EXHAUSTED: (testmodus) prepayment credits are depleted", true, quota: true);
            }
            if (FakeBadKey) throw new AiException("HTTP 400: API key not valid (testmodus)", setup: true);
            Breaker.Success(Service, ticket);
            if (FakeResponse?.Invoke(model, parts) is { } r) return Finish(model, r.Text, r.Finish, clean);
            if (fake != null) return (fake, "STOP");
            return (parts.Any(p => p is JsonObject o && o["inlineData"]?["mimeType"]?.ToString() == "audio/wav")
                ? "(testmodus) De leerkracht legt iets uit."
                : "### In één oogopslag\n- (testmodus)", "STOP");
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
                Interlocked.Increment(ref Requests);
                using var resp = await Http.SendAsync(req, cts.Token);
                var txt = await resp.Content.ReadAsStringAsync(cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    var code = (int)resp.StatusCode;
                    last = AiException.Describe(code, txt);
                    // tegoed of quotum op: alle aanvragen naar Gemini pauzeren (gedeelde pauze), en meteen melden
                    if (AiException.QuotaBody(code, txt))
                    {
                        Breaker.Quota(Service, Breaker.RetryAfter(resp, txt));
                        throw new AiException(last, transient: true, quota: true);
                    }
                    transient = resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError
                            or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
                    if (retry && transient)
                    {
                        var wait = Breaker.RetryAfter(resp, txt) is { } ra && ra < TimeSpan.FromMinutes(2) && ra > TimeSpan.Zero
                            ? ra : TimeSpan.FromSeconds(3 * (attempt + 1) * (attempt + 1));
                        Log.Write($"{model}: {Trunc(last, 120)} - nieuwe poging over {wait.TotalSeconds:0} s");
                        await Task.Delay(wait, ct);
                        continue;
                    }
                    throw new AiException(last, transient, AiException.IsSetupStatus(resp.StatusCode, txt));
                }
                Breaker.Success(Service, ticket);
                var data = JsonNode.Parse(txt)!;
                var cand = data["candidates"]?[0]
                           ?? throw new AiException($"Geen antwoord van {model}: {Trunc(data["promptFeedback"]?.ToJsonString() ?? txt, 300)}");
                var sb = new StringBuilder();
                foreach (var p in cand["content"]?["parts"]?.AsArray() ?? new JsonArray())
                    if (p?["thought"]?.GetValue<bool>() != true)
                        sb.Append(p?["text"]?.GetValue<string>() ?? "");
                // ontbreekt de afsluitreden: niet als volledig beschouwen
                return Finish(model, sb.ToString(), cand["finishReason"]?.GetValue<string>() ?? "", clean);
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

    /// <summary>
    /// Antwoord nakijken: STOP is in orde (ook zonder tekst: een stil stuk), MAX_TOKENS geeft de afgekapte tekst terug,
    /// elke andere reden (SAFETY, RECITATION, PROHIBITED_CONTENT, OTHER, ...) is een fout: daar ontbreekt tekst.
    /// </summary>
    static (string Text, string Finish) Finish(string model, string text, string finish, bool clean)
    {
        text = text.Trim();
        string Clean(string t) => clean ? Util.Dedupe(t) : t;
        // leeg zonder afsluitreden: geen bewijs van stilte, maar een onvolledig antwoord
        if (text == "" && finish is "" or "FINISH_REASON_UNSPECIFIED")
            throw new AiException($"{model} gaf een leeg antwoord zonder afsluitreden", true);
        if (finish == "MAX_TOKENS")
        {
            Log.Write($"{model}: antwoord afgekapt (MAX_TOKENS)");
            return (Clean(text), finish);
        }
        if (finish is not ("STOP" or "FINISH_REASON_UNSPECIFIED" or ""))
            throw new AiException($"{model} gaf geen volledig antwoord (finishReason {finish})" +
                                  (text == "" ? "" : $"; {text.Length} tekens ontvangen"));
        return (Clean(text), "STOP");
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
