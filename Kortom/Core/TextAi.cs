using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace Kortom;

/// <summary>Wat er met de tekst gebeurt; bepaalt model, denkwerk en lengte.</summary>
public enum AiTask { Summary, Practice, Ask }

/// <summary>
/// De tekstverwerking (les-samenvatting, quiz en flashcards, vragen over de leerstof) met de gekozen AI: Google Gemini,
/// Anthropic Claude of OpenAI ChatGPT. De transcriptie en het voorspellen van de vaktaal blijven altijd bij Gemini: Claude
/// kan geen audio beluisteren, en de opname van de les gaat niet naar OpenAI.
/// </summary>
public static class TextAi
{
    public record Provider(string Code, string Name, string KeyVar, string ModelKey, string[] Models, string KeyUrl);

    public static readonly Provider Gemini_ = new("gemini", "Google Gemini", "GEMINI_API_KEY", "summary_model",
        ["gemini-2.5-pro", "gemini-2.5-flash", "gemini-3-pro-preview", "gemini-3-flash-preview"], "https://aistudio.google.com/apikey");
    public static readonly Provider Claude = new("claude", "Anthropic Claude", "ANTHROPIC_API_KEY", "claude_model",
        ["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5", "claude-fable-5-2"], "https://platform.claude.com/settings/keys");
    public static readonly Provider OpenAI = new("openai", "OpenAI ChatGPT", "OPENAI_API_KEY", "openai_model",
        ["gpt-5.5", "gpt-5.5-pro", "gpt-5.4", "gpt-5.4-mini"], "https://platform.openai.com/api-keys");
    public static readonly Provider[] All = [Gemini_, Claude, OpenAI];

    /// <summary>De gekozen AI (instelling "text_ai").</summary>
    public static Provider Current => Get(Config.Str("text_ai"));
    public static Provider Get(string code) => All.FirstOrDefault(p => p.Code == code) ?? Gemini_;
    public static string? Key(Provider p) => Keys.Env(p.KeyVar);
    public static string Model(Provider p) => Config.Str(p.ModelKey) is { Length: > 0 } m ? m : p.Models[0];

    /// <summary>Alleen voor tests: de laatst omgezette aanvraag (inhoud voor Claude of OpenAI).</summary>
    public static JsonNode? LastRequest;

    /// <summary>
    /// Tekst laten schrijven. <paramref name="parts"/> zijn delen in Gemini-vorm (text, inlineData); voor Claude en OpenAI
    /// worden ze omgezet. <paramref name="system"/>: vaste opdracht vooraan (bij Claude in de cache, zodat vervolgvragen
    /// goedkoper zijn).
    /// </summary>
    public static async Task<string> Generate(AiTask task, JsonArray parts, string? system = null, bool json = false,
                                              string? fake = null, Provider? provider = null, CancellationToken ct = default)
    {
        var p = provider ?? Current;
        if (Gemini.Fake)
        {
            LastRequest = p == Claude ? ClaudeRequestJson(parts) : p == OpenAI ? OpenAiContent(parts) : parts.DeepClone();
            return await Gemini.Generate("test", parts, fake: fake, ct: ct, system: system);
        }
        var t0 = DateTime.Now;
        var text = p == Claude ? await GenerateClaude(task, parts, system, json, ct)
                 : p == OpenAI ? await GenerateOpenAi(task, parts, system, json, ct)
                 : await GenerateGemini(task, parts, system, json, ct);
        Log.Write($"{p.Name} ({Model(p)}): {task} in {(DateTime.Now - t0).TotalSeconds:0} s, {text.Length} tekens");
        return text;
    }

    static Task<string> GenerateGemini(AiTask task, JsonArray parts, string? system, bool json, CancellationToken ct) => task switch
    {
        AiTask.Summary => Gemini.Generate(Model(Gemini_), parts, temperature: 0.3, thinking: 8192, timeoutSec: 600, maxTokens: 32000,
                                          ct: ct, system: system),
        AiTask.Practice => Gemini.Generate(Model(Gemini_), parts, temperature: 0.4, thinking: 4096, timeoutSec: 400, maxTokens: 24000,
                                           ct: ct, json: json, system: system, dedupe: false),
        _ => Gemini.Generate(Model(Gemini_), parts, temperature: 0.2, thinking: 2048, timeoutSec: 300, maxTokens: 8192,
                             ct: ct, json: json, system: system, dedupe: false),
    };

    // ------------------------------------------------------------------ Claude (officiële SDK)
    static int MaxTokens(AiTask task) => task switch { AiTask.Summary => 64000, AiTask.Practice => 32000, _ => 16000 };

    /// <summary>De delen in Gemini-vorm als inhoudsblokken voor Claude.</summary>
    public static List<BetaContentBlockParam> ClaudeBlocks(JsonArray parts)
    {
        var blocks = new List<BetaContentBlockParam>();
        foreach (var part in parts)
        {
            if (part?["text"]?.GetValue<string>() is { } t)
            {
                if (t.Trim() != "") blocks.Add(new BetaTextBlockParam { Text = t });
            }
            else if (part?["inlineData"] is { } d)
            {
                var mime = d["mimeType"]!.ToString();
                var data = d["data"]!.ToString();
                if (mime == "application/pdf")
                    blocks.Add(new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = data } });
                else if (ClaudeImageType(mime) is { } mt)
                    blocks.Add(new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = data, MediaType = mt } });
                else
                    blocks.Add(new BetaTextBlockParam { Text = $"(bestand van het type {mime} kon niet meegestuurd worden)" });
            }
            else if (part?["fileData"] is not null)
                throw new InvalidOperationException("Een bestand dat bij Google opgeladen is, kan niet naar Claude.");
        }
        return blocks;
    }

    static MediaType? ClaudeImageType(string mime) => mime switch
    {
        "image/png" => MediaType.ImagePng,
        "image/jpeg" => MediaType.ImageJpeg,
        "image/gif" => MediaType.ImageGif,
        "image/webp" => MediaType.ImageWebP,
        _ => null,
    };

    /// <summary>Voor tests: de soorten blokken die naar Claude zouden gaan.</summary>
    static JsonArray ClaudeRequestJson(JsonArray parts) =>
        new(ClaudeBlocks(parts).Select(b => (JsonNode)JsonValue.Create(b.Json.GetProperty("type").GetString())!).ToArray());

    static async Task<string> GenerateClaude(AiTask task, JsonArray parts, string? system, bool json, CancellationToken ct)
    {
        var key = Key(Claude) ?? throw new AiException("Geen Claude API-sleutel (ANTHROPIC_API_KEY). Vul hem in bij Instellingen.", setup: true);
        var client = new AnthropicClient { ApiKey = key, MaxRetries = 4, Timeout = TimeSpan.FromMinutes(20) };
        var content = ClaudeBlocks(parts);
        if (json) content.Add(new BetaTextBlockParam { Text = "Antwoord met alleen geldige JSON, zonder ``` of andere tekst." });
        var param = new MessageCreateParams
        {
            Model = Model(Claude),
            MaxTokens = MaxTokens(task),
            Betas = ["server-side-fallback-2026-07-01"],
            // een weigering (bv. een les over virussen of chemie die een veiligheidsfilter raakt) opnieuw laten doen
            // door het aanbevolen model, in dezelfde aanvraag
            Fallbacks = new Default(),
            Thinking = new BetaThinkingConfigAdaptive(),
            OutputConfig = new BetaOutputConfig { Effort = task == AiTask.Summary ? Effort.High : Effort.Medium },
            Messages = [new BetaUserMessageParam { Content = content }],
        };
        if (system is { Length: > 0 })
            param = param with
            {
                // de vaste opdracht (bv. alle leerstof bij een vraag) in de cache: een vervolgvraag leest ze goedkoper
                System = new List<BetaTextBlockParam> { new() { Text = system, CacheControl = new BetaCacheControlEphemeral() } },
            };
        var sb = new StringBuilder();
        string? stop = null;
        try
        {
            // streamen: een lange samenvatting duurt langer dan een gewone aanvraag mag duren
            await foreach (var ev in client.Beta.Messages.CreateStreaming(param, ct))
            {
                if (ev.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var text))
                    sb.Append(text.Text);
                else if (ev.TryPickDelta(out var md) && md.Delta.StopReason is { } sr)
                    stop = sr.Raw();
            }
        }
        catch (AnthropicUnauthorizedException e) { throw new AiException("Claude weigert de sleutel: " + e.Message, setup: true); }
        catch (AnthropicForbiddenException e) { throw new AiException("Geen toegang tot Claude: " + e.Message, setup: true); }
        catch (AnthropicNotFoundException e) { throw new AiException($"Onbekend Claude-model ({Model(Claude)}): " + e.Message, setup: true); }
        catch (AnthropicRateLimitException e) { throw new AiException("Claude: te veel aanvragen of tegoed op: " + e.Message, true); }
        catch (AnthropicOverloadedException e) { throw new AiException("Claude is overbelast: " + e.Message, true); }
        catch (Anthropic5xxException e) { throw new AiException("Serverfout bij Claude: " + e.Message, true); }
        catch (AnthropicIOException e) { throw new AiException("Netwerkfout naar Claude: " + e.Message, true); }
        catch (AnthropicServiceException e) { throw new AiException("Claude: " + e.Message); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new AiException("Claude: time-out: " + e.Message, true); }
        if (stop == "refusal")
            throw new AiException("Claude weigert deze opdracht (veiligheidsfilter). Probeer Gemini of ChatGPT bij Instellingen.");
        if (stop == "max_tokens") Log.Write("Claude: antwoord afgekapt (max_tokens)");
        var result = sb.ToString().Trim();
        if (result == "") throw new AiException("Leeg antwoord van Claude.", true);
        return result;
    }

    /// <summary>Sleutel nakijken met een lichte aanvraag (lijst van modellen). null = goed, anders de fout.</summary>
    public static async Task<string?> CheckClaudeKey(string key)
    {
        if (Gemini.Fake) { await Task.Delay(200); return null; }
        try
        {
            await new AnthropicClient { ApiKey = key, MaxRetries = 0, Timeout = TimeSpan.FromSeconds(20) }.Models.List();
            return null;
        }
        catch (AnthropicUnauthorizedException) { return "de sleutel wordt geweigerd (ongeldig of ingetrokken)"; }
        catch (AnthropicForbiddenException) { return "de sleutel heeft geen toegang"; }
        catch (AnthropicRateLimitException) { return "te veel aanvragen of tegoed op; de sleutel zelf lijkt wel geldig"; }
        catch (AnthropicServiceException e) { return e.Message; }
        catch (Exception e) { return "geen verbinding: " + e.Message; }
    }

    // ------------------------------------------------------------------ OpenAI (Responses API, alleen tekst en bestanden)
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>De delen in Gemini-vorm als invoer voor de Responses API.</summary>
    public static JsonArray OpenAiContent(JsonArray parts)
    {
        var content = new JsonArray();
        int n = 0;
        foreach (var part in parts)
        {
            if (part?["text"]?.GetValue<string>() is { } t)
            {
                if (t.Trim() != "") content.Add(new JsonObject { ["type"] = "input_text", ["text"] = t });
            }
            else if (part?["inlineData"] is { } d)
            {
                var mime = d["mimeType"]!.ToString();
                var url = $"data:{mime};base64,{d["data"]}";
                if (mime == "application/pdf")
                    content.Add(new JsonObject { ["type"] = "input_file", ["filename"] = $"lesmateriaal-{++n}.pdf", ["file_data"] = url });
                else if (mime is "image/png" or "image/jpeg" or "image/gif" or "image/webp")
                    content.Add(new JsonObject { ["type"] = "input_image", ["image_url"] = url });
                else
                    content.Add(new JsonObject { ["type"] = "input_text", ["text"] = $"(bestand van het type {mime} kon niet meegestuurd worden)" });
            }
            else if (part?["fileData"] is not null)
                throw new InvalidOperationException("Een bestand dat bij Google opgeladen is, kan niet naar OpenAI.");
        }
        return content;
    }

    static async Task<string> GenerateOpenAi(AiTask task, JsonArray parts, string? system, bool json, CancellationToken ct)
    {
        var key = Key(OpenAI) ?? throw new AiException("Geen OpenAI API-sleutel (OPENAI_API_KEY). Vul hem in bij Instellingen.", setup: true);
        var content = OpenAiContent(parts);
        if (json) content.Add(new JsonObject { ["type"] = "input_text", ["text"] = "Antwoord met alleen geldige JSON." });
        var body = new JsonObject
        {
            ["model"] = Model(OpenAI),
            ["input"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = content }),
            ["reasoning"] = new JsonObject { ["effort"] = task == AiTask.Summary ? "high" : "medium" },
            ["max_output_tokens"] = MaxTokens(task),
            ["store"] = false,
        };
        if (system is { Length: > 0 }) body["instructions"] = system;
        if (json) body["text"] = new JsonObject { ["format"] = new JsonObject { ["type"] = "json_object" } };
        var bodyText = body.ToJsonString();
        string last = "";
        for (int attempt = 0; attempt < 4; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/responses")
            {
                Content = new StringContent(bodyText, Encoding.UTF8, "application/json"),
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMinutes(15));
            try
            {
                using var resp = await Http.SendAsync(req, cts.Token);
                var txt = await resp.Content.ReadAsStringAsync(cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    var code = (int)resp.StatusCode;
                    last = $"OpenAI: HTTP {code}: {(txt.Length > 300 ? txt[..300] : txt)}";
                    if (code is 429 or >= 500 && attempt < 3 && !txt.Contains("insufficient_quota"))
                    {
                        Log.Write(last[..Math.Min(120, last.Length)] + " - nieuwe poging");
                        await Task.Delay(TimeSpan.FromSeconds(3 * (attempt + 1) * (attempt + 1)), ct);
                        continue;
                    }
                    throw new AiException(last, code is 429 or >= 500, code is 401 or 403 or 404);
                }
                var data = JsonNode.Parse(txt)!;
                var sb = new StringBuilder();
                foreach (var item in data["output"]?.AsArray() ?? [])
                    if (item?["type"]?.ToString() == "message")
                        foreach (var c in item["content"]?.AsArray() ?? [])
                        {
                            if (c?["type"]?.ToString() == "output_text") sb.Append(c["text"]?.ToString());
                            else if (c?["type"]?.ToString() == "refusal")
                                throw new AiException("ChatGPT weigert deze opdracht: " + c["refusal"]);
                        }
                if (data["status"]?.ToString() == "incomplete")
                    Log.Write("OpenAI: antwoord onvolledig: " + data["incomplete_details"]?.ToJsonString());
                var result = sb.ToString().Trim();
                if (result == "") throw new AiException("Leeg antwoord van ChatGPT.", true);
                return result;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                last = "Netwerkfout of time-out naar OpenAI: " + e.Message;
                if (attempt == 3) throw new AiException(last, true);
                await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct);
            }
        }
        throw new AiException(last, true);
    }

    public static Task<string?> CheckOpenAiKey(string key) =>
        KeyCheck.Run(Gemini.Fake, "https://api.openai.com/v1/models", r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key));

    public static Task<string?> CheckKey(Provider p, string key) =>
        p == Claude ? CheckClaudeKey(key) : p == OpenAI ? CheckOpenAiKey(key) : Gemini.CheckKey(key);

    /// <summary>Hoeveel lesmateriaal (bytes, vóór base64) samen in één aanvraag mag bij deze AI.</summary>
    public static long InlineBudget(Provider p) => p == Gemini_ ? Materials.InlineBudget : 22_000_000;

    /// <summary>Of een bestand van dit type rechtstreeks mee kan naar deze AI.</summary>
    public static bool Accepts(Provider p, string mime, long size) =>
        p == Gemini_ || mime == "application/pdf" ||
        mime is "image/png" or "image/jpeg" or "image/gif" or "image/webp" && (p != Claude || size <= 5_000_000);
}
