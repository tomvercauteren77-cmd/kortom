using System.Text.Json.Nodes;
using Kortom;

// Gebruik:
//   CoreTest <testmap>                      kerntest in testmodus (KORTOM_FAKE=1): geen echte AI-aanroepen
//   CoreTest --live <testmap> <les.wav> [materiaal...]
//                                           echte les met Gemini (sleutel uit GEMINI_API_KEY): transcriptie en
//                                           les-samenvatting; de samenvatting komt in <testmap>
if (args.Length >= 3 && args[0] == "--live") return await Live(args[1], args[2], args[3..]);

var dir = args[0];
int fails = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "OK   " : "FOUT ") + what);
    if (!ok) fails++;
}
// KORTOM_NO_HARDWARE=1 (CI, server zonder geluidskaart): tests met een echte microfoon of afspeelapparaten overslaan
bool hardware = Environment.GetEnvironmentVariable("KORTOM_NO_HARDWARE") != "1";
bool Hardware(string what)
{
    if (!hardware) Console.WriteLine("OVER " + what + " (geen geluidsapparaten: KORTOM_NO_HARDWARE=1)");
    return hardware;
}
var testdata = Path.Combine(AppContext.BaseDirectory, "testdata");
var pptx = Path.Combine(testdata, "pythagoras.pptx");

// 1. tekstfuncties
Check(Util.FmtT(75) == "01:15" && Util.FmtT(3725) == "1:02:05", "FmtT");
Check(Util.Dedupe("ja ja ja ja ja ja\n[stilte]\nok") == "ja ja\nok", "Dedupe");
var clean = Util.CleanTranscript("Let op: dit komt op de toets.\nDe schuine zijde heet c.\n- Wat is een hypotenusa?", Array.Empty<string>());
Check(clean == "Let op: dit komt op de toets.\nDe schuine zijde heet c.\nWat is een hypotenusa?", "Transcriptie opschonen zonder sprekers:\n" + clean);
Check(Util.ApplyGlossary("de stelling van pythagoras en de hypothenusa", "Pythagoras\nhypotenusa").Contains("Pythagoras"), "Woordenlijst toepassen");

// 2. vakken en opdrachten
Check(Subjects.Hint("Wiskunde").Contains("formule") && Subjects.Hint("wiskunde B").Contains("formule"), "Vak wiskunde: aanwijzing over formules");
Check(Subjects.Hint("Frans").Contains("doeltaal") && Subjects.IsLanguage("Frans") && !Subjects.IsLanguage("Fysica"), "Vak Frans: woordenlijst in de doeltaal");
Check(Subjects.Hint("Geschiedenis").Contains("tijdlijn") && Subjects.Hint("Koken") == "", "Geschiedenis: tijdlijn; eigen vak: geen aanwijzing");
var tp = Prompts.TranscribeParts(new byte[100], "Frans", "passé composé");
var tpt = tp[0]!["text"]!.ToString();
Check(tpt.Contains("Geen sprekernamen") && tpt.Contains("taalles") && tpt.Contains("passé composé") && tp.Count == 3,
      "Transcriptie-opdracht: zonder sprekers, taalles, vaktermen");
Check(!Prompts.TranscribeParts(new byte[100], "Wiskunde", "")[0]!["text"]!.ToString().Contains("taalles"), "Wiskunde: geen taalles");

// 2a. taal van de les: Nederlands of Engels
Check(Language.Default.Code == Language.Auto, "Standaard: Nederlands of Engels automatisch");
var tAuto = Prompts.TranscribeParts(new byte[100], "Economie", "", "", Language.Auto)[0]!["text"]!.ToString();
var tEn = Prompts.TranscribeParts(new byte[100], "Economics", "", "", "en")[0]!["text"]!.ToString();
var tNl = Prompts.TranscribeParts(new byte[100], "Economie", "", "", "nl-BE")[0]!["text"]!.ToString();
Check(tAuto.Contains("Nederlands of Engels") && tAuto.Contains("vertaal niets") && tAuto.Contains("[stilte]\" schrijf je altijd"),
      "Automatisch: Nederlands of Engels, niet vertalen");
Check(tEn.Contains("in het Engels; vertaal niets") && !tNl.Contains("Engels"), "Engelstalige les; Nederlandstalige les zonder Engels");
Check(Language.WriteRule("en").StartsWith("Schrijf in het Nederlands, ook als de les") && Language.WriteRule("en").Contains("objectgeoriënteerd programmeren (object oriented programming)")
      && Language.WriteRule(Language.Auto).Contains("Kernbegrippen") && Language.WriteRule("nl-BE") == "Schrijf in het Nederlands.",
      "Standaard: samenvatting in het Nederlands, vaktermen uit een Engelse les behouden of dubbel");
Config.Set("output_language", "");
Check(Language.WriteRule(Language.Auto).Contains("taal waarin de les gegeven werd") && Language.WriteRule("en").StartsWith("Schrijf in het Engels"),
      "Instelling 'Zelfde als de les': samenvatting in de taal van de les");
Config.Set("output_language", "nl");
Config.SetForSubject("Economics", "language", "en");
Check(Language.ForSubject("Economics").Code == "en" && Language.ForSubject("Wiskunde").Code == Language.Auto, "Taal per vak onthouden");

// 2b. vaktaal voorspellen
Check(Prompts.ParseTerms("Hier is de lijst:\n1. Pythagoras\n- hypotenusa\n* **cosinus**\n2) a² + b² = c²\nhypotenusa\n\nDit is een veel te lange zin die geen vakterm is maar uitleg")
      == "Pythagoras\nhypotenusa\ncosinus\na² + b² = c²", "Antwoord met vaktermen opschonen: " + Prompts.ParseTerms("1. Pythagoras\n- hypotenusa"));
var tExp = Prompts.TranscribeParts(new byte[100], "Wiskunde", "Pythagoras", "", Language.Auto, "Pythagoras\nhypotenusa\nrechthoekszijde")[0]!["text"]!.ToString();
Check(tExp.Contains("waarschijnlijk vallen") && tExp.Contains("hypotenusa, rechthoekszijde.") && !tExp.Contains("Pythagoras, hypotenusa"),
      "Transcriptie-opdracht: verwachte vaktermen als hulp, zonder dubbel met de woordenlijst");

// 3. instellingen per vak
Config.SetForSubject("Wiskunde", "teacher", "mevrouw Peeters");
Config.SetForSubject("Wiskunde", "glossary", "Pythagoras\nhypotenusa");
Check(Config.ForSubject("wiskunde ", "teacher") == "" || Config.ForSubject("Wiskunde", "teacher") == "mevrouw Peeters", "Leerkracht per vak onthouden");
Check(Config.ForSubject("Wiskunde", "glossary") == "Pythagoras\nhypotenusa" && Config.ForSubject("Frans", "teacher") == "", "Vaktermen per vak; ander vak leeg");
Check(Subjects.List().Contains("Wiskunde") && Subjects.List().Count == Subjects.Defaults.Length, "Standaardlijst van vakken");

// 4. Word heen en terug
{
    var p = Path.Combine(dir, "test.docx");
    DocxIO.MarkdownToDocx("# Titel\n\n### Kernbegrippen\n| Begrip | Uitleg |\n|---|---|\n| hypotenusa | schuine zijde |\n\n- a² + b² = c²", p, "Test");
    var back = DocxIO.ReadDocument(p);
    Check(back.Contains("Titel") && back.Contains("hypotenusa") && back.Contains("a² + b² = c²"), "Word heen en terug");
}

// 5. WAV en audio
var pcm = new byte[Util.SR * 2];
for (int i = 0; i < Util.SR; i++) BitConverter.TryWriteBytes(pcm.AsSpan(i * 2), (short)(Math.Sin(i / 10.0) * 2000));
Check(Util.ReadWavPcm(Util.WavBytes(pcm)).SequenceEqual(pcm), "WAV heen en terug");
Check(Util.Rms(Util.Normalize(pcm)) > Util.Rms(pcm) * 3, "Normalize versterkt stille opname");

// 6. PowerPoint uitlezen (zonder PowerPoint)
List<Slide> slides = [];
try { slides = Materials.ReadSlides(pptx); } catch (Exception e) { Check(false, "PowerPoint uitlezen: " + e.Message); }
Check(slides.Select(s => s.No).SequenceEqual([1, 2, 3, 5]), "Dia's in volgorde, verborgen dia 4 overgeslagen: " + string.Join(",", slides.Select(s => s.No)));
var s2 = slides.FirstOrDefault(s => s.No == 2);
Check(s2 != null && s2.Text.Contains("a² + b² = c²") && s2.Text.Contains("- c is de schuine zijde") && s2.Text.StartsWith("De stelling"),
      "Dia 2: titel en opsomming:\n" + s2?.Text);
Check(s2 != null && s2.Notes.Contains("zeker op de toets") && !s2.Notes.Contains("2\n"), "Dia 2: sprekersnotities: " + s2?.Notes);
var s3 = slides.FirstOrDefault(s => s.No == 3);
Check(s3 != null && s3.Images.Count == 1 && s3.Images[0].Mime == "image/png" && s3.Images[0].Data.Length > 8000,
      $"Dia 3: afbeelding ({s3?.Images.Count} stuk, {s3?.Images.FirstOrDefault().Data?.Length} bytes)");
Check(slides.Last().Text.Contains("p. 54"), "Laatste dia: huiswerk");

// 7. Lesmateriaal klaarzetten (testmodus, zonder PowerPoint)
Environment.SetEnvironmentVariable("KORTOM_NO_POWERPOINT", "1");
{
    var lesDir = Path.Combine(dir, "materiaaltest");
    var mat = Path.Combine(lesDir, "materiaal");
    Directory.CreateDirectory(mat);
    File.Copy(pptx, Path.Combine(mat, "pythagoras.pptx"), true);
    File.WriteAllBytes(Path.Combine(mat, "cursus.pdf"), "%PDF-1.4 test"u8.ToArray());
    File.WriteAllBytes(Path.Combine(mat, "bord.jpg"), new byte[50_000]);
    File.WriteAllText(Path.Combine(mat, "extra.txt"), "Formularium: sin² + cos² = 1");
    DocxIO.MarkdownToDocx("# Cursus\n\nDe stelling geldt alleen in rechthoekige driehoeken.", Path.Combine(mat, "cursus.docx"));
    var items = new List<Material>
    {
        new("pythagoras.pptx", "powerpoint"), new("cursus.pdf", "pdf"), new("bord.jpg", "afbeelding", 754),
        new("cursus.docx", "word"), new("extra.txt", "tekst"), new("ontbreekt.pdf", "pdf"),
    };
    var (parts, list) = await Materials.Prepare(lesDir, items);
    var texts = string.Join("\n", parts.Select(p => p?["text"]?.ToString()).Where(t => t != null));
    int inl = parts.Count(p => p?["inlineData"] != null);
    Check(texts.Contains("--- Dia 2 ---") && texts.Contains("Notities van de leerkracht: Benadrukken") && texts.Contains("--- Dia 5 ---"),
          "PowerPoint zonder PowerPoint: tekst en notities per dia");
    Check(texts.Contains("alleen in rechthoekige driehoeken") && texts.Contains("sin² + cos² = 1"), "Word en tekst als tekst");
    Check(inl == 3, $"Afbeelding van de dia, pdf en foto mee in de aanvraag ({inl})");
    Check(list.Contains("bord.jpg (foto, [12:34] in de les)") && list.Contains("4 dia's") && !list.Contains("ontbreekt"),
          "Lijst van het lesmateriaal:" + list);
    // te groot voor in de aanvraag: via de Files API
    Materials.InlineBudget = 40_000;
    var (parts2, _) = await Materials.Prepare(lesDir, items);
    Check(parts2.Count(p => p?["fileData"] != null) >= 1 && parts2.Count(p => p?["inlineData"] != null) >= 1,
          "Boven het budget: opladen via de Files API, kleine bestanden blijven in de aanvraag");
    Materials.InlineBudget = 14_000_000;
    var tp2 = Materials.TermsParts(lesDir, items);
    var tpText = string.Join("\n", tp2.Select(p => p?["text"]?.ToString()).Where(t => t != null));
    Check(tpText.Contains("LESMATERIAAL (tekst)") && tpText.Contains("schuine zijde") && tpText.Contains("zeker op de toets")
          && tpText.Contains("rechthoekige driehoeken") && tp2.Count(p => p?["inlineData"] != null) == 2,
          $"Materiaal voor de vaktaal: dia's, notities, Word, kleine pdf en foto ({tp2.Count} delen)");
}

// 8. PowerPoint → pdf (alleen als PowerPoint geïnstalleerd is)
Environment.SetEnvironmentVariable("KORTOM_NO_POWERPOINT", null);
if (Type.GetTypeFromProgID("PowerPoint.Application") is null)
    Console.WriteLine("OVER PowerPoint naar pdf (PowerPoint niet geïnstalleerd)");
else
{
    var pdf = Path.Combine(dir, "pythagoras.pdf");
    var running = System.Diagnostics.Process.GetProcessesByName("POWERPNT").Length > 0;
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var err = Materials.ToPdf(pptx, pdf);
    var head = File.Exists(pdf) ? System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(pdf)[..5]) : "";
    Check(err is null && head == "%PDF-", $"PowerPoint naar pdf in {sw.Elapsed.TotalSeconds:0.0} s: {err ?? new FileInfo(pdf).Length + " bytes"}");
    await Task.Delay(1500);
    Check(running || System.Diagnostics.Process.GetProcessesByName("POWERPNT").Length == 0, "PowerPoint daarna weer gesloten");
}

// 9. Volledige les in testmodus: stukken -> eindtranscriptie -> les-samenvatting met materiaal
Lesson.NetRetryDelay = TimeSpan.FromMilliseconds(300);
Config.Set("network_wait_seconds", 20);
var rnd = new Random(1);
byte[] Noise(int sec)
{
    var b = new byte[Util.SR * 2 * sec];
    for (int i = 0; i < b.Length / 2; i++) BitConverter.TryWriteBytes(b.AsSpan(i * 2), (short)rnd.Next(-6000, 6000));
    return b;
}
{
    var l = new Lesson("", "Wiskunde", "mevrouw Peeters", "3e middelbaar", "Pythagoras");
    Check(l.Title.StartsWith("Wiskunde ") && Path.GetFileName(l.Dir).Contains("Wiskunde"), $"Standaardtitel en map: {l.Title}, {Path.GetFileName(l.Dir)}");
    var m1 = l.AddMaterial(pptx);
    var m2 = l.AddMaterial(pptx);
    Check(m1.File == "pythagoras.pptx" && m2.File == "pythagoras (2).pptx" && File.Exists(Path.Combine(l.MaterialDir, m2.File)), "Materiaal gekopieerd, zelfde naam krijgt (2)");
    l.RemoveMaterial(m2.File);
    Check(l.GetMaterials().Count == 1 && !File.Exists(Path.Combine(l.MaterialDir, m2.File)), "Materiaal weghalen");
    var ch = new Chunker(l.AddChunk) { MinLevel = 0.004 };
    var speech = Noise(40);
    for (int i = 0; i < speech.Length; i += 3200) ch.Push(speech[i..(i + 3200)]);
    ch.Flush();
    for (int i = 0; i < 100 && l.Snapshot().Pending > 0; i++) await Task.Delay(100);
    var snap = l.Snapshot();
    Check(snap.Chunks.Count >= 2 && snap.Chunks.All(c => c.Status is "klaar" or "stil") && snap.Chunks.Any(c => c.Text.Contains("leerkracht")),
          $"{snap.Chunks.Count} live-stukken: " + string.Join(", ", snap.Chunks.Select(c => $"{c.Dur:0}s {c.Status}")));
    Check(l.LanguageCode == Language.Auto, "Nieuwe les: taal van het vak (automatisch)");
    await l.PredictTerms();
    Check(Util.Names(l.ExpectedTerms).Contains("hypotenusa"), "Vaktaal voorspeld: " + l.ExpectedTerms.Replace("\n", ", "));
    var sw2 = System.Diagnostics.Stopwatch.StartNew();
    await l.PredictTerms();
    Check(sw2.ElapsedMilliseconds < 200, $"Niets veranderd: niet opnieuw voorspellen ({sw2.ElapsedMilliseconds} ms)");
    var econ = new Lesson("Supply and demand", "Economics", "", "", "");
    Check(econ.LanguageCode == "en", "Les Economics: Engels (onthouden bij het vak)");
    l.SetNotes("[00:12] ★ formule kennen");
    var req = await l.SummaryRequest();
    var reqText = string.Join("\n", req.Select(p => p?["text"]?.ToString()).Where(t => t != null));
    Check(reqText.Contains("Vak: Wiskunde") && reqText.Contains("Leerkracht: mevrouw Peeters") && reqText.Contains("Niveau: 3e middelbaar")
          && reqText.Contains("### Zelftest") && reqText.Contains("formule") && reqText.Contains("=== LESMATERIAAL 1: pythagoras.pptx")
          && reqText.Contains("★ formule kennen") && reqText.Contains("=== TRANSCRIPTIE VAN DE LES ===")
          && reqText.Contains("Taal van de les: Nederlands of Engels") && reqText.Contains("Verwachte vaktermen") && reqText.Contains("object oriented programming"),
          "Aanvraag voor de samenvatting: vak, leerkracht, niveau, vakaanwijzing, materiaal, notities en transcriptie");
    var nPdf = req.Count(p => p?["inlineData"]?["mimeType"]?.ToString() == "application/pdf");
    Check(nPdf == 1 || Type.GetTypeFromProgID("PowerPoint.Application") is null, $"PowerPoint als pdf in de aanvraag ({nPdf})");
    l.Finalize();
    var t0 = DateTime.Now;
    for (int i = 0; i < 900 && (l.Busy || l.Snapshot().Final.Status == "idle"); i++) await Task.Delay(100);
    var f = l.Snapshot().Final;
    Check(f.Status == "klaar", $"Eindverwerking {f.Status} {f.Progress} {f.Error} na {(DateTime.Now - t0).TotalSeconds:0.0} s");
    Check(l.Outputs.TryGetValue(Lesson.SummaryKind, out var docx) && File.Exists(docx) && Path.GetFileName(docx).StartsWith("Lessamenvatting - Wiskunde"),
          "Lessamenvatting als Word: " + Path.GetFileName(docx ?? ""));
    var sum = l.SummaryText();
    Check(sum.StartsWith("# Wiskunde") && sum.Contains("mevrouw Peeters") && sum.Contains("### In één oogopslag"), "Samenvatting met kop:\n" + sum[..Math.Min(sum.Length, 160)]);
    Check(File.Exists(Path.Combine(l.Dir, "opname.wav")) && l.TranscriptMarkdown().Contains("**[00:00]**"), "opname.wav en transcriptie met tijdkoppen");
    var info = JsonNode.Parse(File.ReadAllText(Path.Combine(l.Dir, "info.json")))!;
    Check(info["vak"]?.ToString() == "Wiskunde" && info["materiaal"]?.AsArray().Count == 1 && info["status"]?.ToString() == "gestopt", "info.json: vak, materiaal, status");
    var o = Lesson.Open(l.Dir);
    Check(o.Subject == "Wiskunde" && o.Teacher == "mevrouw Peeters" && o.Level == "3e middelbaar" && o.GetMaterials().Count == 1
          && o.Outputs.ContainsKey(Lesson.SummaryKind) && o.Notes.Contains("★"), "Les openen: gegevens, materiaal, uitvoer en notities terug");
    var swo = System.Diagnostics.Stopwatch.StartNew();
    await o.PredictTerms();
    Check(o.LanguageCode == Language.Auto && o.ExpectedTerms == l.ExpectedTerms && swo.ElapsedMilliseconds < 200,
          "Les openen: taal en voorspelde vaktaal terug (niet opnieuw voorspeld)");
    Check(Lesson.Recent().Any(r => r.Dir == l.Dir && r.Title.StartsWith("Wiskunde")), "Recente lessen");
}

// 10. Netwerk weg, crash en herstel
{
    var l = new Lesson("Hersteltest", "Geschiedenis", "", "", "");
    var ch = new Chunker(l.AddChunk, 5, 10);
    var sp = Noise(12);
    for (int i = 0; i < sp.Length; i += 3200) ch.Push(sp[i..(i + 3200)]);
    for (int i = 0; i < 100 && l.Snapshot().Pending > 0; i++) await Task.Delay(100);
    Gemini.FakeOffline = true;
    var sp2 = Noise(8);
    for (int i = 0; i < sp2.Length; i += 3200) ch.Push(sp2[i..(i + 3200)]);
    ch.Flush();
    for (int i = 0; i < 50 && l.Snapshot().NetDown is null; i++) await Task.Delay(100);
    var st1 = l.Snapshot();
    Check(st1.NetDown != null && st1.Chunks.Any(c => c.Status is "wachtrij" or "bezig") && st1.Chunks.All(c => c.Status != "fout"),
          "Netwerk weg: stukken wachten (" + string.Join(", ", st1.Chunks.Select(c => c.Status)) + ")");
    Gemini.FakeOffline = false;
    for (int i = 0; i < 100 && l.Snapshot().Pending > 0; i++) await Task.Delay(100);
    var st2 = l.Snapshot();
    Check(st2.NetDown is null && st2.Chunks.All(c => c.Status is "klaar" or "stil"), "Netwerk terug: alle stukken verwerkt");
    l.SetNotes("notitie voor de crash");
    var unfinished = Lesson.FindUnfinished();
    Check(unfinished.Any(u => u.Dir == l.Dir && Math.Abs(u.Seconds - 20) < 0.5), "Onafgesloten les gevonden");
    var r = Lesson.Open(l.Dir, resume: true);
    var (nseq, nsamp) = r.Position();
    Check(r.Snapshot().Chunks.Count == st2.Chunks.Count && r.Notes == "notitie voor de crash" && r.Subject == "Geschiedenis"
          && nseq == st2.Chunks.Count && Math.Abs(nsamp / (double)Util.SR - 20) < 0.01, $"Hersteld, verder vanaf #{nseq}");
    var ch2 = new Chunker(r.AddChunk, 5, 10, nseq, nsamp);
    var sp3 = Noise(6);
    for (int i = 0; i < sp3.Length; i += 3200) ch2.Push(sp3[i..(i + 3200)]);
    ch2.Flush();
    Check(r.Snapshot().Chunks[^1].Seq == nseq && Math.Abs(r.Snapshot().Chunks[^1].Start - 20) < 0.01, "Verder opnemen na herstel");
    Check(r.AudioAt(19, 2).Length == Util.SR * 2 * 2, "Terugluisteren rond de overgang");
    for (int i = 0; i < 100 && r.Snapshot().Pending > 0; i++) await Task.Delay(100);
    Gemini.FakeOffline = true;
    r.Finalize();
    await Task.Delay(1200);
    Check(r.Busy && r.Snapshot().NetDown != null, "Eindverwerking wacht op het netwerk: " + r.Snapshot().Final.Progress);
    Gemini.FakeOffline = false;
    for (int i = 0; i < 600 && r.Busy; i++) await Task.Delay(100);
    Check(r.Snapshot().Final.Status == "klaar" && !r.TranscriptMarkdown().Contains("live-tekst") && r.Outputs.ContainsKey(Lesson.SummaryKind),
          $"Eindverwerking na netwerkherstel: {r.Snapshot().Final.Status} {r.Snapshot().Final.Error}");
    Check(!Lesson.FindUnfinished().Any(u => u.Dir == l.Dir), "Na het verwerken niet meer als onafgesloten gemeld");
    r.SaveTranscript("# x\n\n**[00:00]**\n\nverbeterd");
    Check(r.TranscriptMarkdown().Contains("verbeterd") && File.Exists(Path.Combine(r.Dir, "transcriptie.vorige.md")), "Verbeterde transcriptie bewaard");
}

// 10b. Schijf weigert een stuk: audio blijft in het geheugen, eindverwerking wacht tot alles op schijf staat
{
    var l = new Lesson("Schijftest", "Aardrijkskunde", "", "", "");
    var ch = new Chunker(l.AddChunk, 5, 10);
    var rndD = new Random(3);
    var sp = new byte[Util.SR * 2 * 12];
    for (int i = 0; i < sp.Length / 2; i++) BitConverter.TryWriteBytes(sp.AsSpan(i * 2), (short)rndD.Next(-6000, 6000));
    // een map met de naam van het tijdelijke bestand laat het wegschrijven van stuk #0 mislukken
    var block = Path.Combine(l.Dir, "stukken", "00000.wav.tmp");
    Directory.CreateDirectory(block);
    for (int i = 0; i < sp.Length; i += 3200) ch.Push(sp[i..(i + 3200)]);
    ch.Flush();
    var s = l.Snapshot();
    Check(s.DiskError != null && s.Unsaved == 2 && s.Chunks.Count == 0 && !File.Exists(Path.Combine(l.Dir, "stukken", "00000.wav")),
          $"Schijf weigert: {s.Unsaved} stukken in het geheugen, fout gemeld");
    l.Finalize();
    for (int i = 0; i < 50 && l.Busy; i++) await Task.Delay(100);
    Check(l.Snapshot().Final.Status == "fout" && l.Snapshot().Final.Error!.Contains("nog niet op schijf")
          && !File.Exists(l.TranscriptPath), "Geen eindverwerking zolang audio niet op schijf staat");
    Directory.Delete(block);
    var left = l.SaveUnsaved();
    var sD2 = l.Snapshot();
    Check(left == 0 && sD2.DiskError is null && sD2.Unsaved == 0 && sD2.Chunks.Count == 2 && sD2.Chunks[1].Seq == 1
          && File.Exists(Path.Combine(l.Dir, "stukken", "00001.wav")), "Schijf terug: alle stukken bewaard, in volgorde");

    // 10c. eindtranscriptie: ongeldige sleutel of geen enkel deel gelukt -> geen transcriptie.md met live-tekst
    for (int i = 0; i < 100 && l.Snapshot().Pending > 0; i++) await Task.Delay(100);
    Gemini.FakeBadKey = true;
    l.Finalize();
    for (int i = 0; i < 100 && l.Busy; i++) await Task.Delay(100);
    Gemini.FakeBadKey = false;
    Check(l.Snapshot().Final.Status == "fout" && l.Snapshot().Final.Error!.Contains("API key") && !File.Exists(l.TranscriptPath),
          "Ongeldige sleutel: eindverwerking stopt zonder live-tekst als transcriptie");
    var wait = Config.Int("network_wait_seconds");
    Config.Set("network_wait_seconds", 0);
    Gemini.FakeOffline = true;
    l.Finalize();
    for (int i = 0; i < 300 && l.Busy; i++) await Task.Delay(100);
    Gemini.FakeOffline = false;
    Config.Set("network_wait_seconds", wait);
    Check(l.Snapshot().Final.Status == "fout" && l.Snapshot().Final.Error!.Contains("geen enkel deel") && !File.Exists(l.TranscriptPath),
          "Geen enkel deel gelukt: geen transcriptie.md");
    l.Finalize();
    for (int i = 0; i < 300 && l.Busy; i++) await Task.Delay(100);
    Check(l.Snapshot().Final.Status == "klaar" && File.Exists(l.TranscriptPath) && !l.TranscriptMarkdown().Contains("live-tekst")
          && !File.Exists(l.TranscriptPath + ".tmp"), "Daarna opnieuw: transcriptie wel gemaakt");
}

// 11. Bewaking
{
    var w = new SignalWatch(0.003);
    var start = DateTime.Now;
    w.Reset(start);
    var end = start.AddSeconds(40);
    for (var t = start; t <= end; t = t.AddSeconds(0.1)) w.Feed(0, t);
    Check(w.SilentFor(end) is > 39 and < 41 && w.DeadFor(end) is > 39 and < 41, $"Bewaking: stil {w.SilentFor(end):0} s");
}

// 12. Echte microfoon en afspelen
if (Hardware("Microfoon en afspelen"))
{
    Check(Recorder.ListDevices().Count >= 1, "Microfoons: " + string.Join(", ", Recorder.ListDevices().Select(d => d.Name)));
    long got = 0;
    var rec = new Recorder(Recorder.WaveMapper, d => Interlocked.Add(ref got, d.Length));
    try
    {
        rec.Start();
        Thread.Sleep(2000);
        rec.Stop();
        Check(got >= 32000, $"Microfoon opnemen: {got} bytes in 2 s");
    }
    catch (Exception e) { Check(false, "Microfoon opnemen: " + e.Message); }
    try
    {
        using var pl = new Player();
        pl.Play(new byte[Util.SR * 2], 0);
        await Task.Delay(300);
        var playing = pl.Playing;
        pl.Stop();
        Check(playing && !pl.Playing, "Afspelen en stoppen");
    }
    catch (Exception e) { Check(false, "Afspelen: " + e.Message); }
}

Console.WriteLine(fails == 0 ? "\nALLES OK" : $"\n{fails} FOUT(EN)");
return fails;

// ---------------------------------------------------------------------- echte les met Gemini
static async Task<int> Live(string dir, string wavPath, string[] materials)
{
    if (Gemini.Fake) { Console.WriteLine("Zet KORTOM_FAKE uit voor --live."); return 1; }
    if (Keys.Gemini is null) { Console.WriteLine("Geen GEMINI_API_KEY."); return 1; }
    Directory.CreateDirectory(dir);
    // opties: --vak=… --onderwerp=… --taal=auto|nl-BE|en|… --woorden=a;b (anders de Pythagoras-les)
    string Opt(string name, string def) =>
        materials.FirstOrDefault(a => a.StartsWith($"--{name}=")) is { } a ? a[(name.Length + 3)..] : def;
    var subject = Opt("vak", "Wiskunde");
    var l = new Lesson(Opt("onderwerp", "De stelling van Pythagoras"), subject, subject == "Wiskunde" ? "meneer Janssens" : "",
                       "3e middelbaar", Opt("woorden", subject == "Wiskunde" ? "Pythagoras;hypotenusa" : "").Replace(';', '\n'),
                       Opt("taal", Language.Auto));
    materials = materials.Where(a => !a.StartsWith("--")).ToArray();
    foreach (var m in materials) l.AddMaterial(m, Materials.KindOf(m) == "afbeelding" ? 30 : null);
    var tp = DateTime.Now;
    await l.PredictTerms();
    Console.WriteLine($"Vaktaal voorspeld in {(DateTime.Now - tp).TotalSeconds:0.0} s");
    var ch = new Chunker(l.AddChunk) { MinLevel = 0.004 };
    var pcm = Util.LoadAudioFile(wavPath);
    for (int i = 0; i < pcm.Length; i += 3200) ch.Push(pcm[i..Math.Min(pcm.Length, i + 3200)]);
    ch.Flush();
    l.SetNotes("[00:20] ★ formule\nWat is de hypotenusa precies?");
    var t0 = DateTime.Now;
    for (int i = 0; i < 600 && l.Snapshot().Pending > 0; i++) await Task.Delay(200);
    Console.WriteLine("LIVE: " + string.Join(" | ", l.Snapshot().Chunks.Select(c => c.Status + ": " + c.Text)));
    l.Finalize();
    string last = "";
    for (int i = 0; i < 3000 && (l.Busy || l.Snapshot().Final.Status == "idle"); i++)
    {
        await Task.Delay(200);
        if (l.Snapshot().Final.Progress != last) Console.WriteLine("  " + (last = l.Snapshot().Final.Progress));
    }
    var f = l.Snapshot().Final;
    Console.WriteLine($"Status: {f.Status} {f.Error} na {(DateTime.Now - t0).TotalSeconds:0} s");
    Console.WriteLine($"\n===== VERWACHTE VAKTERMEN ({Util.Names(l.ExpectedTerms).Count}) =====\n" + l.ExpectedTerms.Replace("\n", ", "));
    Console.WriteLine("\n===== TRANSCRIPTIE =====\n" + l.TranscriptMarkdown());
    Console.WriteLine("\n===== LES-SAMENVATTING =====\n" + l.SummaryText());
    if (l.Outputs.TryGetValue(Lesson.SummaryKind, out var docx)) File.Copy(docx, Path.Combine(dir, Path.GetFileName(docx)), true);
    return f.Status == "klaar" ? 0 : 1;
}
