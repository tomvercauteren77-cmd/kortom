using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Kortom;

/// <summary>Een stuk lesmateriaal: kopie in &lt;les&gt;\materiaal\. <paramref name="AtSec"/>: tijdens de les toegevoegd (foto van het bord).</summary>
public record Material(string File, string Kind, double? AtSec = null);

/// <summary>Een dia uit een PowerPoint: tekst, sprekersnotities en afbeeldingen.</summary>
public record Slide(int No, string Text, string Notes, List<(string Mime, byte[] Data)> Images);

/// <summary>Lesmateriaal toevoegen en klaarzetten voor Gemini.</summary>
public static class Materials
{
    public static readonly string[] Extensions =
        [".pptx", ".ppt", ".pdf", ".docx", ".png", ".jpg", ".jpeg", ".webp", ".heic", ".txt", ".md"];

    /// <summary>Samen hoogstens zoveel meesturen in de aanvraag; de rest gaat via de Files API.</summary>
    public static long InlineBudget = 14_000_000;
    public static long InlineMax = 6_000_000;
    const int MaxSlideImages = 60;

    public static string KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".pptx" or ".ppt" => "powerpoint",
        ".pdf" => "pdf",
        ".docx" => "word",
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".heic" => "afbeelding",
        _ => "tekst",
    };

    public static string Mime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".heic" => "image/heic",
        _ => "text/plain",
    };

    public static string Label(Material m) => m.Kind switch
    {
        "powerpoint" => "PowerPoint",
        "pdf" => "PDF",
        "word" => "Word",
        "afbeelding" => m.AtSec is double t ? $"foto, [{Util.FmtT(t)}] in de les" : "afbeelding",
        _ => "tekst",
    };

    // ------------------------------------------------------------------ PowerPoint lezen
    static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    static readonly XNamespace PR = "http://schemas.openxmlformats.org/package/2006/relationships";

    static string Combine(string baseDir, string target)
    {
        if (target.StartsWith('/')) return target.TrimStart('/');
        var parts = (baseDir == "" ? [] : baseDir.Split('/')).ToList();
        foreach (var seg in target.Split('/'))
        {
            if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (seg != ".") parts.Add(seg);
        }
        return string.Join('/', parts);
    }

    static Dictionary<string, (string Type, string Target)> Rels(ZipArchive zip, string part)
    {
        var dir = part.Contains('/') ? part[..part.LastIndexOf('/')] : "";
        var relsPath = (dir == "" ? "" : dir + "/") + "_rels/" + Path.GetFileName(part) + ".rels";
        var res = new Dictionary<string, (string, string)>();
        var e = zip.GetEntry(relsPath);
        if (e is null) return res;
        using var s = e.Open();
        foreach (var r in XDocument.Load(s).Root!.Elements(PR + "Relationship"))
        {
            if ((string?)r.Attribute("TargetMode") == "External") continue;
            res[(string)r.Attribute("Id")!] = ((string)r.Attribute("Type")!, Combine(dir, (string)r.Attribute("Target")!));
        }
        return res;
    }

    static XDocument? Load(ZipArchive zip, string part)
    {
        var e = zip.GetEntry(part);
        if (e is null) return null;
        using var s = e.Open();
        return XDocument.Load(s);
    }

    /// <summary>
    /// Tekst per alinea uit een dia (<paramref name="bullets"/>: opsommingen met "- ") of notitiepagina (gewone tekst);
    /// <paramref name="skipTypes"/>: plaatshouders overslaan.
    /// </summary>
    static string ShapeText(XDocument doc, bool bullets, params string[] skipTypes)
    {
        var lines = new List<string>();
        foreach (var sp in doc.Descendants(P + "sp").Concat(doc.Descendants(P + "graphicFrame")))
        {
            var ph = sp.Descendants(P + "ph").FirstOrDefault();
            if (ph != null && skipTypes.Contains((string?)ph.Attribute("type") ?? "")) continue;
            foreach (var para in sp.Descendants(A + "p"))
            {
                var t = string.Concat(para.Descendants(A + "t").Select(x => x.Value)).Trim();
                if (t == "") continue;
                var lvl = (int?)para.Element(A + "pPr")?.Attribute("lvl") ?? 0;
                var bullet = !bullets || ph != null && (string?)ph.Attribute("type") is "title" or "ctrTitle" or "subTitle"
                    ? "" : new string(' ', lvl * 2) + "- ";
                lines.Add(bullet + t);
            }
        }
        return string.Join("\n", lines);
    }

    /// <summary>De dia's van een .pptx in volgorde, met tekst, sprekersnotities en afbeeldingen.</summary>
    public static List<Slide> ReadSlides(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var pres = Load(zip, "ppt/presentation.xml") ?? throw new InvalidDataException("Geen PowerPoint-bestand (ppt/presentation.xml ontbreekt).");
        var presRels = Rels(zip, "ppt/presentation.xml");
        var slides = new List<Slide>();
        int no = 0;
        foreach (var id in pres.Descendants(P + "sldId"))
        {
            var rid = (string?)id.Attribute(R + "id");
            if (rid is null || !presRels.TryGetValue(rid, out var rel)) continue;
            no++;
            var doc = Load(zip, rel.Target);
            if (doc is null) continue;
            if ((string?)doc.Root?.Attribute("show") == "0") continue;          // verborgen dia
            var rels = Rels(zip, rel.Target);
            var text = ShapeText(doc, bullets: true);
            var notes = "";
            var images = new List<(string, byte[])>();
            foreach (var (type, target) in rels.Values)
            {
                if (type.EndsWith("/notesSlide") && Load(zip, target) is { } nd)
                    notes = ShapeText(nd, false, "sldImg", "sldNum", "hdr", "ftr", "dt");
                else if (type.EndsWith("/image") && zip.GetEntry(target) is { } img)
                {
                    var mime = Mime(target);
                    if (!mime.StartsWith("image/")) continue;                  // emf/wmf/svg: kan Gemini niet lezen
                    using var s = img.Open();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    images.Add((mime, ms.ToArray()));
                }
            }
            slides.Add(new Slide(no, text, notes, images));
        }
        return slides;
    }

    // ------------------------------------------------------------------ PowerPoint → pdf
    /// <summary>
    /// Met PowerPoint (als dat geïnstalleerd is) omzetten naar pdf: dan ziet Gemini ook grafieken, schema's en formules
    /// zoals op de dia's. Geeft null terug als het gelukt is, anders de reden. Een PowerPoint die de gebruiker zelf open
    /// heeft, blijft open.
    /// </summary>
    public static string? ToPdf(string pptx, string pdf, TimeSpan? timeout = null)
    {
        if (Environment.GetEnvironmentVariable("KORTOM_NO_POWERPOINT") == "1") return "uitgeschakeld (test)";
        string? err = null;
        var wasRunning = Process.GetProcessesByName("POWERPNT").Length > 0;
        var t = new Thread(() =>
        {
            object? app = null, doc = null;
            try
            {
                var type = Type.GetTypeFromProgID("PowerPoint.Application");
                if (type is null) { err = "PowerPoint is niet geïnstalleerd"; return; }
                app = Activator.CreateInstance(type);
                dynamic a = app!;
                // ReadOnly, Untitled = nee, WithWindow = nee
                dynamic d = a.Presentations.Open(Path.GetFullPath(pptx), -1, 0, 0);
                doc = d;
                d.SaveAs(Path.GetFullPath(pdf), 32);                            // ppSaveAsPDF
                d.Close();
                if (!wasRunning && (int)a.Presentations.Count == 0) a.Quit();
            }
            catch (Exception e) { err = e.Message; }
            finally
            {
                if (doc != null) Marshal.FinalReleaseComObject(doc);
                if (app != null) Marshal.FinalReleaseComObject(app);
            }
        }) { IsBackground = true, Name = "powerpoint" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(timeout ?? TimeSpan.FromMinutes(3))) return "PowerPoint reageert niet (time-out)";
        if (err == null && (!File.Exists(pdf) || new FileInfo(pdf).Length == 0)) err = "geen pdf gemaakt";
        return err;
    }

    // ------------------------------------------------------------------ klaarzetten voor Gemini
    /// <summary>
    /// Het lesmateriaal als delen voor de aanvraag, met een korte lijst voor de opdracht. Grote bestanden gaan via de
    /// Files API van Google. <paramref name="progress"/> krijgt een korte melding per stap. <paramref name="ai"/>: voor welke
    /// AI (standaard Gemini). Claude en ChatGPT krijgen alles in de aanvraag zelf; wat daar niet meer in past, gaat niet
    /// mee (een PowerPoint dan als tekst per dia).
    /// </summary>
    public static async Task<(JsonArray Parts, string List)> Prepare(string lessonDir, IReadOnlyList<Material> items,
                                                                     Action<string>? progress = null, TextAi.Provider? ai = null)
    {
        ai ??= TextAi.Gemini_;
        var gemini = ai == TextAi.Gemini_;
        var parts = new JsonArray();
        var list = new List<string>();
        long inline = 0;
        int slideImages = 0;
        var seen = new HashSet<string>();
        var dir = Path.Combine(lessonDir, "materiaal");
        var tooBig = $" (te groot om mee te sturen naar {ai.Name}: niet gebruikt)";

        // past dit bestand nog in de aanvraag? (bij Gemini altijd: grote bestanden gaan via de Files API)
        bool Fits(string mime, long size) =>
            gemini || TextAi.Accepts(ai, mime, size) && inline + size <= TextAi.InlineBudget(ai);

        async Task AddBinary(string mime, byte[] data, string name)
        {
            if (!gemini || data.Length <= InlineMax && inline + data.Length <= InlineBudget)
            {
                inline += data.Length;
                parts.Add(Gemini.Inline(mime, data));
            }
            else
            {
                progress?.Invoke($"{name} opladen ({data.Length / 1_000_000.0:0.0} MB)…");
                parts.Add(Gemini.FileRef(mime, await Gemini.Upload(data, mime, name)));
            }
        }

        int n = 0;
        foreach (var m in items)
        {
            var path = Path.Combine(dir, m.File);
            if (!File.Exists(path))
            {
                Log.Write($"lesmateriaal ontbreekt: {path}");
                continue;
            }
            n++;
            var head = $"=== LESMATERIAAL {n}: {m.File} ({Label(m)}) ===";
            switch (m.Kind)
            {
                case "pdf":
                {
                    var size = new FileInfo(path).Length;
                    if (!Fits("application/pdf", size))
                    {
                        list.Add($"{n}. {m.File}{tooBig}");
                        break;
                    }
                    list.Add($"{n}. {m.File} (pdf; \"p. N\" = pagina N)");
                    parts.Add(Gemini.Text(head));
                    await AddBinary("application/pdf", await File.ReadAllBytesAsync(path), m.File);
                    break;
                }

                case "powerpoint":
                {
                    var pdf = path + ".pdf";
                    string? why = File.Exists(pdf) ? null : "nog niet omgezet";
                    if (why != null)
                    {
                        progress?.Invoke($"{m.File} omzetten met PowerPoint…");
                        why = await Task.Run(() => ToPdf(path, pdf));
                        Log.Write(why is null ? $"{m.File}: omgezet naar pdf" : $"{m.File}: omzetten naar pdf lukt niet ({why}), dia's zelf uitlezen");
                    }
                    List<Slide> slides = [];
                    if (Path.GetExtension(path).Equals(".pptx", StringComparison.OrdinalIgnoreCase))
                    {
                        try { slides = ReadSlides(path); }
                        catch (Exception e) { Log.Write($"{m.File} uitlezen: {e.Message}"); }
                    }
                    var notes = string.Join("\n\n", slides.Where(s => s.Notes != "").Select(s => $"Dia {s.No}:\n{s.Notes}"));
                    if (why is null && Fits("application/pdf", new FileInfo(pdf).Length))
                    {
                        // verborgen dia's staan niet in de pdf: dan zeggen welke pagina welke dia is
                        var contiguous = slides.Count == 0 || slides.Select((s, i) => s.No == i + 1).All(x => x);
                        var map = contiguous ? "pagina N is dia N"
                                : "de pagina's zijn achtereenvolgens dia " + string.Join(", ", slides.Select(s => s.No)) + " (verborgen dia's weggelaten)";
                        list.Add($"{n}. {m.File} (dia's als pdf; {map})");
                        parts.Add(Gemini.Text(head + $"\nDe dia's als pdf; {map}."));
                        await AddBinary("application/pdf", await File.ReadAllBytesAsync(pdf), Path.GetFileName(pdf));
                        if (notes != "") parts.Add(Gemini.Text("Sprekersnotities van de leerkracht bij deze dia's:\n" + notes));
                    }
                    else if (slides.Count > 0)
                    {
                        list.Add($"{n}. {m.File} ({slides.Count} dia's: tekst, notities en afbeeldingen per dia)");
                        parts.Add(Gemini.Text(head + $"\n{slides.Count} dia's; per dia de tekst, de sprekersnotities en de afbeeldingen."));
                        foreach (var s in slides)
                        {
                            var sb = new StringBuilder($"--- Dia {s.No} ---\n");
                            sb.Append(s.Text != "" ? s.Text : "(geen tekst)");
                            if (s.Notes != "") sb.Append("\nNotities van de leerkracht: " + s.Notes);
                            parts.Add(Gemini.Text(sb.ToString()));
                            foreach (var (mime, data) in s.Images)
                            {
                                // logo's en pictogrammen (klein, of op elke dia hetzelfde) niet telkens opnieuw
                                if (data.Length < 8_000 || slideImages >= MaxSlideImages || !Fits(mime, data.Length)) continue;
                                if (!seen.Add(Convert.ToHexString(SHA1.HashData(data)))) continue;
                                slideImages++;
                                await AddBinary(mime, data, $"{m.File} dia {s.No}");
                            }
                        }
                    }
                    else list.Add($"{n}. {m.File} (kon niet gelezen worden: {why ?? "te groot"})");
                    break;
                }

                case "word":
                {
                    var text = DocxIO.ReadDocument(path);
                    if (text.Length > 300_000) text = text[..300_000] + "\n(…ingekort)";
                    list.Add($"{n}. {m.File} (Word-document)");
                    parts.Add(Gemini.Text(head + "\n" + text));
                    break;
                }

                case "afbeelding":
                {
                    var mime = Mime(path);
                    if (!Fits(mime, new FileInfo(path).Length))
                    {
                        list.Add($"{n}. {m.File}{(TextAi.Accepts(ai, mime, 0) ? tooBig : $" ({ai.Name} kan dit soort afbeelding niet lezen: niet gebruikt)")}");
                        break;
                    }
                    list.Add($"{n}. {m.File} ({Label(m)})");
                    parts.Add(Gemini.Text(head));
                    await AddBinary(mime, await File.ReadAllBytesAsync(path), m.File);
                    break;
                }

                default:
                {
                    var text = await File.ReadAllTextAsync(path);
                    if (text.Length > 300_000) text = text[..300_000] + "\n(…ingekort)";
                    list.Add($"{n}. {m.File} (tekst)");
                    parts.Add(Gemini.Text(head + "\n" + text));
                    break;
                }
            }
        }
        return (parts, list.Count == 0 ? "(geen)" : "\n" + string.Join("\n", list));
    }

    /// <summary>
    /// Lesmateriaal als hulp om de vaktaal te voorspellen: licht en snel, zonder PowerPoint en zonder opladen.
    /// Tekst van dia's (met notities), Word en tekstbestanden; pdf's en foto's alleen als ze klein genoeg zijn.
    /// </summary>
    public static JsonArray TermsParts(string lessonDir, IReadOnlyList<Material> items, int maxChars = 40_000, long maxInline = 8_000_000)
    {
        var parts = new JsonArray();
        var text = new StringBuilder();
        long inline = 0;
        foreach (var m in items)
        {
            var path = Path.Combine(lessonDir, "materiaal", m.File);
            if (!File.Exists(path)) continue;
            try
            {
                switch (m.Kind)
                {
                    case "powerpoint":
                        text.Append($"\n=== {m.File} ===\n");
                        foreach (var s in ReadSlides(path))
                            text.Append(s.Text).Append('\n').Append(s.Notes != "" ? s.Notes + "\n" : "");
                        break;
                    case "word":
                        text.Append($"\n=== {m.File} ===\n").Append(DocxIO.ReadDocument(path)).Append('\n');
                        break;
                    case "tekst":
                        text.Append($"\n=== {m.File} ===\n").Append(File.ReadAllText(path)).Append('\n');
                        break;
                    case "pdf" or "afbeelding":
                        var len = new FileInfo(path).Length;
                        if (inline + len > maxInline) break;
                        inline += len;
                        parts.Add(Gemini.Text($"=== {m.File} ==="));
                        parts.Add(Gemini.Inline(Mime(path), File.ReadAllBytes(path)));
                        break;
                }
            }
            catch (Exception e) { Log.Write($"vaktermen: {m.File} niet gelezen: {e.Message}"); }
            if (text.Length > maxChars) break;
        }
        if (text.Length > 0)
            parts.Insert(0, Gemini.Text("LESMATERIAAL (tekst):" + (text.Length > maxChars ? text.ToString(0, maxChars) + "\n…" : text.ToString())));
        return parts;
    }
}
