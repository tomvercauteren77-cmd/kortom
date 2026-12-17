using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Kortom;

public class Chunk
{
    public int Seq;
    public double Start, Dur;
    public bool Silent;
    public string Status = "wachtrij";       // stil | wachtrij | bezig | klaar | fout
    public string Text = "";
    public string? Error;
    public int Tries;                         // pogingen bij netwerkfouten
    public Chunk Copy() => (Chunk)MemberwiseClone();
}

public record FinalState(string Status, string Progress, string? Error);   // idle | bezig | klaar | fout

/// <param name="NetDown">sinds wanneer Gemini onbereikbaar is (stukken wachten), of null</param>
/// <param name="DiskError">waarom opgenomen audio niet op schijf raakt (die wacht in het geheugen), of null</param>
/// <param name="Unsaved">aantal stukken audio dat nog niet op schijf staat</param>
/// <param name="Quota">de AI weigert omdat het tegoed of quotum op is (in plaats van geen verbinding)</param>
public record Snapshot(int Version, List<Chunk> Chunks, FinalState Final, int Pending, DateTime? NetDown,
                       string? DiskError = null, int Unsaved = 0, bool Quota = false);

/// <summary>
/// Eén les: live stukken, eindtranscriptie, lesmateriaal en les-samenvatting. Alles in één map, en alles wat nodig is
/// om na een crash verder te gaan staat op schijf (stukken\*.wav + *.json, info.json met status "opname").
/// </summary>
public class Lesson
{
    public const string SummaryKind = "lessamenvatting";

    public string Title { get; private set; } = "";
    public DateTime Created { get; private set; }
    public string Dir { get; private set; } = "";
    public string Subject { get; set; } = "";
    public string Teacher { get; set; } = "";
    public string Level { get; set; } = "";
    public string Glossary { get; set; } = "";
    /// <summary>Voertaal (code uit <see cref="Language.Spoken"/>), standaard Nederlands of Engels automatisch.</summary>
    public string LanguageCode { get; set; } = Language.Auto;
    /// <summary>Door Gemini voorspelde vaktaal voor deze les, één term per regel (hulp voor de transcriptie).</summary>
    public string ExpectedTerms { get; private set; } = "";
    public string Notes { get; private set; } = "";
    public Dictionary<string, string> Outputs { get; } = new();   // soort -> pad
    /// <summary>"opname" zolang er opgenomen wordt (of na een crash), daarna "gestopt".</summary>
    public string State { get; private set; } = "opname";

    /// <summary>Wachttijd tussen pogingen als Gemini onbereikbaar is (tests zetten dit korter).</summary>
    public static TimeSpan NetRetryDelay = TimeSpan.FromSeconds(30);

    readonly List<Material> _materials = new();
    readonly SortedDictionary<int, Chunk> _chunks = new();
    readonly BlockingCollection<int> _queue = new();
    readonly object _lock = new();
    int _version;
    DateTime? _netDown;
    bool _quota;           // de laatste fout was een leeg tegoed of opgebruikt quotum
    FinalState _final = new("idle", "", null);
    // stukken audio die (nog) niet op schijf konden: blijven in het geheugen tot het wel lukt
    readonly object _diskLock = new();
    readonly List<(int Seq, double Start, byte[] Pcm, bool Silent)> _unsaved = new();
    string? _diskError;
    int _unsavedN;            // = _unsaved.Count, maar leesbaar onder _lock

    Lesson() { }

    public Lesson(string title, string subject, string teacher, string level, string glossary, string? language = null)
    {
        Created = DateTime.Now;
        Subject = subject.Trim();
        LanguageCode = language ?? Language.ForSubject(Subject).Code;
        Teacher = teacher.Trim();
        Level = level.Trim();
        Glossary = glossary;
        Title = title.Trim() != "" ? title.Trim()
              : Subject != "" ? $"{Subject} {Created:d MMMM yyyy}" : $"Les {Created:dd-MM-yyyy HH:mm}";
        var name = Util.Slug(Subject != "" && !Title.StartsWith(Subject, StringComparison.OrdinalIgnoreCase) ? $"{Subject} - {Title}" : Title);
        var baseDir = Path.Combine(Config.DataDir, $"{Created:yyyy-MM-dd HHmm} {(name != "" ? name : "les")}");
        Dir = baseDir;
        for (int n = 2; Directory.Exists(Dir); n++) Dir = $"{baseDir} ({n})";
        Directory.CreateDirectory(Path.Combine(Dir, "stukken"));
        Directory.CreateDirectory(MaterialDir);
        StartWorkers();
        SaveInfo();
    }

    // ------------------------------------------------------------------ levenscyclus (Notulist 2.10)
    // Elke les heeft eigen live-workers. Wie een andere les opent of een nieuwe begint, roept Close(): de workers stoppen,
    // geplande nieuwe pogingen vervallen en lopende aanvragen worden afgebroken. Een eindverwerking die de gebruiker
    // bewust laat doorlopen, wordt niet afgebroken.
    readonly CancellationTokenSource _life = new();
    static int _liveThreads;

    /// <summary>Aantal live-workers dat nu loopt, over alle lessen (voor tests en het logboek).</summary>
    public static int LiveThreads => Volatile.Read(ref _liveThreads);

    public bool Closed => _life.IsCancellationRequested;

    void StartWorkers()
    {
        for (int i = 0; i < Math.Max(1, Config.Int("live_workers")); i++)
            new Thread(() =>
            {
                Interlocked.Increment(ref _liveThreads);
                try { LiveWorker(); }
                finally { Interlocked.Decrement(ref _liveThreads); }
            }) { IsBackground = true, Name = "live" }.Start();
    }

    /// <summary>
    /// De les verlaten: live-verwerking stoppen. Audio die nog niet op schijf staat, moet de aanroeper eerst
    /// veiligstellen (<see cref="SaveUnsaved"/>, <see cref="RescueUnsaved"/>); Close gooit ze niet weg.
    /// </summary>
    public void Close()
    {
        if (Closed) return;
        _life.Cancel();
        try { _queue.CompleteAdding(); } catch (ObjectDisposedException) { }
        lock (_lock)
            foreach (var c in _chunks.Values.Where(c => c.Status == "bezig"))
            {
                c.Status = "wachtrij";
                SaveChunk(c);
            }
        Log.Write($"les gesloten: {Path.GetFileName(Dir)}");
    }

    /// <summary>Stuk in de live-wachtrij zetten, behalve als de les gesloten is.</summary>
    void Enqueue(int seq)
    {
        if (Closed) return;
        try { _queue.Add(seq); }
        catch (InvalidOperationException) { }      // net gesloten
    }

    string ChunkPath(int seq) => Path.Combine(Dir, "stukken", $"{seq:00000}.wav");
    public string MaterialDir => Path.Combine(Dir, "materiaal");

    // ------------------------------------------------------------------ opslag
    public void SaveInfo()
    {
        JsonArray mats;
        lock (_lock)
            mats = new JsonArray(_materials.Select(m => (JsonNode)new JsonObject
            {
                ["bestand"] = m.File, ["soort"] = m.Kind, ["tijd"] = m.AtSec is double t ? Math.Round(t, 1) : null,
            }).ToArray());
        var info = new JsonObject
        {
            ["titel"] = Title,
            ["vak"] = Subject,
            ["leerkracht"] = Teacher,
            ["niveau"] = Level,
            ["taal"] = LanguageCode,
            ["aangemaakt"] = Created.ToString("s"),
            ["status"] = State,
            ["woordenlijst"] = new JsonArray(Util.Names(Glossary).Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
            ["materiaal"] = mats,
            ["verwachte_termen"] = new JsonArray(Util.Names(ExpectedTerms).Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
            ["verwacht_voor"] = _termsKey,
            ["modellen"] = Config.Models(),
            ["app"] = "Kortom " + typeof(Lesson).Assembly.GetName().Version?.ToString(3),
        };
        lock (_lock) Util.WriteAtomic(Path.Combine(Dir, "info.json"), Util.Json(info));
    }

    public void SetDetails(string title, string subject, string teacher, string level, string glossary, string? language = null)
    {
        if (language != null) LanguageCode = language;
        if (title.Trim() != "") Title = title.Trim();
        Subject = subject.Trim();
        Teacher = teacher.Trim();
        Level = level.Trim();
        Glossary = glossary;
        SaveInfo();
    }

    string _notesWritten = "";

    /// <summary>Notities: altijd meteen in het geheugen (de samenvatting gebruikt zo de laatste versie, ook als schrijven
    /// mislukt); het bestand wordt opnieuw geschreven tot dat lukt (Notulist 2.11.2).</summary>
    public void SetNotes(string text)
    {
        Notes = text;
        if (text == _notesWritten) return;
        Util.WriteAtomic(Path.Combine(Dir, "notities.md"), text);
        _notesWritten = text;
    }

    /// <summary>De opname is gestopt: na een herstart niet meer voorstellen om verder te gaan.</summary>
    public void MarkStopped()
    {
        State = "gestopt";
        SaveInfo();
    }

    // ------------------------------------------------------------------ vaktaal voorspellen
    string _termsKey = "";
    int _termsRunning;
    volatile bool _termsAgain;

    /// <summary>Waarop de voorspelling steunt: verandert dit, dan opnieuw voorspellen.</summary>
    string TermsKey() => string.Join("|", Subject, Title, Level, LanguageCode, string.Join(",", GetMaterials().Select(m => m.File)));

    /// <summary>
    /// De vaktaal van deze les voorspellen uit vak, onderwerp, niveau, taal en lesmateriaal (Gemini, snel model).
    /// Doet niets als er niets veranderd is sinds de vorige voorspelling.
    /// </summary>
    public async Task PredictTerms()
    {
        var key = TermsKey();
        if (key == _termsKey) return;
        var mats = GetMaterials();
        if (Subject == "" && mats.Count == 0 && Title.StartsWith("Les ")) return;      // niets om op te steunen
        var t0 = DateTime.Now;
        var matParts = Materials.TermsParts(Dir, mats);
        var parts = new JsonArray(Gemini.Text(Prompts.Terms(this, matParts.Count > 0)));
        foreach (var p in matParts) parts.Add(p!.DeepClone());
        var text = await Gemini.Generate(Config.Str("live_model"), parts, temperature: 0.2, thinking: 512, timeoutSec: 90,
                                         maxTokens: 4096, attempts: 2,
                                         fake: $"{(Subject != "" ? Subject : "Vak")}\nPythagoras\nhypotenusa\nrechthoekszijde");
        var terms = Prompts.ParseTerms(text);
        if (Util.Names(terms).Count == 0) throw new AiException("Geen vaktermen ontvangen.");
        lock (_lock)
        {
            ExpectedTerms = terms;
            _termsKey = key;
            _version++;
        }
        SaveInfo();
        Log.Write($"vaktermen voorspeld: {Util.Names(terms).Count} in {(DateTime.Now - t0).TotalSeconds:0.0} s ({mats.Count} materiaal)");
    }

    /// <summary>Voorspellen op de achtergrond (bij de start en als er materiaal bijkomt); één tegelijk.</summary>
    public void PredictTermsInBackground()
    {
        _termsAgain = true;
        if (Interlocked.CompareExchange(ref _termsRunning, 1, 0) != 0) return;
        Task.Run(async () =>
        {
            try
            {
                while (_termsAgain)
                {
                    _termsAgain = false;
                    try { await PredictTerms(); }
                    catch (Exception e) { Log.Write("vaktermen voorspellen mislukt: " + e.Message); }
                }
            }
            finally { Interlocked.Exchange(ref _termsRunning, 0); }
        });
    }

    // ------------------------------------------------------------------ lesmateriaal
    public List<Material> GetMaterials()
    {
        lock (_lock) return _materials.ToList();
    }

    /// <summary>Een bestand kopiëren naar de map materiaal; <paramref name="atSec"/>: tijdens de opname toegevoegd.</summary>
    public Material AddMaterial(string path, double? atSec = null)
    {
        var name = Path.GetFileName(path);
        var dest = Path.Combine(MaterialDir, name);
        for (int n = 2; File.Exists(dest); n++)
            dest = Path.Combine(MaterialDir, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
        Directory.CreateDirectory(MaterialDir);
        File.Copy(path, dest);
        var m = new Material(Path.GetFileName(dest), Materials.KindOf(dest), atSec);
        lock (_lock)
        {
            _materials.Add(m);
            _version++;
        }
        try { SaveInfo(); }
        catch
        {
            // niet bewaard: geheugen en map zoals voorheen, zodat scherm en les niet uiteenlopen (Notulist 2.11.2)
            lock (_lock)
            {
                _materials.Remove(m);
                _version++;
            }
            try { File.Delete(dest); } catch { }
            throw;
        }
        Log.Write($"lesmateriaal toegevoegd: {m.File} ({m.Kind})");
        return m;
    }

    public void RemoveMaterial(string file)
    {
        List<Material> removed;
        lock (_lock)
        {
            removed = _materials.Where(m => m.File == file).ToList();
            _materials.RemoveAll(m => m.File == file);
            _version++;
        }
        // eerst info.json: lukt dat niet, dan houdt de les het materiaal (en het bestand)
        try { SaveInfo(); }
        catch
        {
            lock (_lock)
            {
                _materials.AddRange(removed);
                _version++;
            }
            throw;
        }
        foreach (var p in new[] { Path.Combine(MaterialDir, file), Path.Combine(MaterialDir, file + ".pdf") })
            try { if (File.Exists(p)) File.Delete(p); } catch (Exception e) { Log.Write($"materiaal weghalen: {e.Message}"); }
    }

    // ------------------------------------------------------------------ live
    void SaveChunk(Chunk c)
    {
        var j = new JsonObject
        {
            ["start"] = Math.Round(c.Start, 2), ["duur"] = Math.Round(c.Dur, 2), ["stil"] = c.Silent,
            ["status"] = c.Status, ["tekst"] = c.Text, ["fout"] = c.Error,
        };
        try { Util.WriteAtomic(Path.ChangeExtension(ChunkPath(c.Seq), ".json"), Util.Json(j)); }
        catch (Exception e) { Log.Write($"stuk #{c.Seq} bewaren: {e.Message}"); }
    }

    /// <summary>
    /// Nieuw stuk audio van de <see cref="Chunker"/> (het kanaal, laatste argument, wordt niet gebruikt). Lukt het
    /// wegschrijven niet (schijf vol, map onbereikbaar, bestand vergrendeld), dan blijft het stuk in het geheugen en
    /// wordt het bij het volgende stuk, bij het afsluiten en voor de eindverwerking opnieuw geprobeerd. De fout staat
    /// intussen in <see cref="Snapshot"/>.DiskError.
    /// </summary>
    public void AddChunk(int seq, double start, byte[] pcm, bool silent, string? _ = null)
    {
        lock (_diskLock)
        {
            _unsaved.Add((seq, start, pcm, silent));
            SaveUnsaved();
        }
    }

    /// <summary>Stukken die nog in het geheugen wachten op schijf zetten. Geeft terug hoeveel er nog wachten.</summary>
    public int SaveUnsaved()
    {
        lock (_diskLock)
        {
            while (_unsaved.Count > 0)
            {
                var u = _unsaved[0];
                try { StoreChunk(u.Seq, u.Start, u.Pcm, u.Silent); }
                catch (Exception e)
                {
                    lock (_lock)
                    {
                        if (_diskError != e.Message) Log.Write($"FOUT stuk #{u.Seq} niet bewaard ({_unsaved.Count} in het geheugen): {e.Message}");
                        _diskError = e.Message;
                        _unsavedN = _unsaved.Count;
                        _version++;
                    }
                    return _unsaved.Count;
                }
                _unsaved.RemoveAt(0);
            }
            lock (_lock)
            {
                _unsavedN = 0;
                if (_diskError != null)
                {
                    Log.Write("alle audio staat weer op schijf");
                    _diskError = null;
                    _version++;
                }
            }
            return 0;
        }
    }

    void StoreChunk(int seq, double start, byte[] pcm, bool silent)
    {
        // atomair: een half geschreven wav (schijf vol, crash) staat nooit onder de echte naam
        Util.WriteAtomic(ChunkPath(seq), Util.WavBytes(pcm));
        var c = new Chunk
        {
            Seq = seq, Start = start, Dur = pcm.Length / 2.0 / Util.SR, Silent = silent,
            Status = silent ? "stil" : "wachtrij",
        };
        lock (_lock)
        {
            _chunks[seq] = c;
            _version++;
            SaveChunk(c);
        }
        if (!silent) Enqueue(seq);
    }

    /// <summary>
    /// Audio die niet in de map van de les raakt, elders veiligstellen (map "gered" naast de instellingen), zodat de
    /// gebruiker de les kan verlaten zonder ze te verliezen (Notulist 2.10). Geeft de map terug, of null als er niets
    /// wachtte. Lukt ook dat niet, dan een uitzondering en blijft alles in het geheugen.
    /// </summary>
    public string? RescueUnsaved()
    {
        lock (_diskLock)
        {
            if (_unsaved.Count == 0) return null;
            var dir = Path.Combine(Path.GetDirectoryName(Config.Path)!, "gered", Path.GetFileName(Dir), "stukken");
            Directory.CreateDirectory(dir);
            foreach (var u in _unsaved)
            {
                Util.WriteAtomic(Path.Combine(dir, $"{u.Seq:00000}.wav"), Util.WavBytes(u.Pcm));
                Util.WriteAtomic(Path.Combine(dir, $"{u.Seq:00000}.json"), Util.Json(new JsonObject
                {
                    ["start"] = Math.Round(u.Start, 2), ["duur"] = Math.Round(u.Pcm.Length / 2.0 / Util.SR, 2), ["stil"] = u.Silent,
                    ["status"] = u.Silent ? "stil" : "wachtrij", ["tekst"] = "",
                }));
            }
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(dir)!, "LEESMIJ.txt"),
                $"Deze stukken audio van \"{Title}\" konden niet in {Dir} bewaard worden ({_diskError}).\r\n" +
                "Kopieer de map 'stukken' naar de map van de les (bestaande bestanden niet overschrijven) en open de\r\n" +
                "les opnieuw in Kortom; daarna kan de transcriptie opnieuw gemaakt worden.\r\n");
            Log.Write($"{_unsaved.Count} stuk(ken) audio veiliggesteld in {dir}");
            _unsaved.Clear();
            lock (_lock)
            {
                _unsavedN = 0;
                _diskError = null;
                _version++;
            }
            return Path.GetDirectoryName(dir);
        }
    }

    /// <summary>Volgend volgnummer en de opgenomen tijd (in monsters), om na een herstel verder te knippen.</summary>
    public (int NextSeq, int Samples) Position()
    {
        lock (_lock)
        {
            if (_chunks.Count == 0) return (0, 0);
            var last = _chunks.Values.Last();
            return (last.Seq + 1, (int)Math.Round((last.Start + last.Dur) * Util.SR));
        }
    }

    public void Retry(int seq)
    {
        lock (_lock)
        {
            if (!_chunks.TryGetValue(seq, out var c) || c.Status != "fout") return;
            c.Status = "wachtrij";
            c.Error = null;
            c.Tries = 0;
            _version++;
        }
        Enqueue(seq);
    }

    string Context(int seq)
    {
        lock (_lock)
        {
            var s = string.Join(" ", _chunks.Where(kv => kv.Key < seq && kv.Value.Text != "").Select(kv => kv.Value.Text));
            return s.Length > 400 ? s[^400..] : s;
        }
    }

    static string Clean(string text, string glossary) =>
        Util.ApplyGlossary(Util.CleanTranscript(text, Array.Empty<string>()), glossary);

    void LiveWorker()
    {
        try { LiveLoop(); }
        catch (OperationCanceledException) { }        // les gesloten
    }

    void LiveLoop()
    {
        foreach (var seq in _queue.GetConsumingEnumerable(_life.Token))
        {
            Chunk? c;
            lock (_lock)
            {
                if (!_chunks.TryGetValue(seq, out c) || c.Status is "klaar" or "bezig" or "stil") continue;
                c.Status = "bezig";
                _version++;
            }
            try
            {
                var wav = Util.WavBytes(Util.Normalize(Util.ReadPcmFile(ChunkPath(seq))));
                var t0 = DateTime.Now;
                var text = Gemini.Generate(Config.Str("live_model"), Prompts.TranscribeParts(wav, Subject, Glossary, Context(seq), LanguageCode, ExpectedTerms),
                    thinking: 0, timeoutSec: 45, maxTokens: 1024, attempts: 2, ct: _life.Token).GetAwaiter().GetResult();
                // stille stukken komen hier niet (status "stil"): een leeg antwoord is dus een mislukking, geen stilte
                if (text.Trim() == "") throw new AiException("leeg antwoord voor een stuk met spraak");
                lock (_lock)
                {
                    c.Text = Clean(text, Glossary);
                    c.Status = "klaar";
                    c.Error = null;
                    _netDown = null;
                    _quota = false;
                    _version++;
                    SaveChunk(c);
                }
                Log.Write($"live #{seq} ({c.Dur:0} s, {Config.Str("live_model")}) in {(DateTime.Now - t0).TotalSeconds:0.0} s");
                WriteLive();
            }
            catch (Exception) when (Closed)
            {
                // les gesloten tijdens de aanvraag: het stuk blijft in de wachtrij voor wie ze later heropent
                lock (_lock)
                {
                    c.Status = "wachtrij";
                    SaveChunk(c);
                }
                return;
            }
            catch (Exception e) when (AiException.IsTransient(e))
            {
                // netwerk weg of Gemini overbelast: het stuk blijft in de wachtrij en wordt later opnieuw geprobeerd.
                // Tegoed of quotum op: de gedeelde pauze (Breaker) houdt alle aanvragen tegen; dit stuk wacht minstens
                // tot die voorbij is, zodat er geen stroom van nutteloze pogingen ontstaat.
                bool quota = AiException.IsQuota(e);
                int tries;
                lock (_lock)
                {
                    c.Status = "wachtrij";
                    c.Error = quota ? "wacht op Gemini-tegoed" : "wacht op netwerk";
                    tries = ++c.Tries;
                    _netDown ??= DateTime.Now;
                    _quota = quota;
                    _version++;
                    SaveChunk(c);
                }
                var wait = quota
                    ? TimeSpan.FromTicks(NetRetryDelay.Ticks * Math.Min(2 + tries, 6))
                    : TimeSpan.FromTicks(Math.Min(NetRetryDelay.Ticks * 2, NetRetryDelay.Ticks / 6 * Math.Min(tries, 12)));
                if (quota && Breaker.PausedUntil(Gemini.Service) is DateTime until && until - DateTime.Now > wait)
                    wait = until - DateTime.Now + TimeSpan.FromMilliseconds(Random.Shared.Next(50, 500));
                if (tries <= 3 || tries % 10 == 0)      // bij een lange pauze niet elk stuk elke keer in het logboek
                    Log.Write($"live #{seq}: {e.Message} - nieuwe poging over {wait.TotalSeconds:0} s");
                Task.Delay(wait, _life.Token).ContinueWith(t => { if (!t.IsCanceled) Enqueue(seq); });
            }
            catch (Exception e)
            {
                lock (_lock)
                {
                    c.Status = "fout";
                    c.Error = e.Message.Length > 200 ? e.Message[..200] : e.Message;
                    _version++;
                    SaveChunk(c);
                }
                Log.Write($"live #{seq} FOUT: {e.Message}");
            }
        }
    }

    void WriteLive()
    {
        List<Chunk> items;
        lock (_lock) items = _chunks.Values.Select(c => c.Copy()).ToList();
        var sb = new StringBuilder($"# {Title}: live transcriptie\n\n");
        foreach (var c in items.Where(c => c.Text != ""))
            sb.Append($"**[{Util.FmtT(c.Start)}]**\n\n{c.Text}\n\n");
        lock (_lock)
            try { Util.WriteAtomic(Path.Combine(Dir, "live.md"), sb.ToString()); }
            catch (Exception e) { Log.Write("live.md bewaren: " + e.Message); }    // alleen een kopie; de stukken zijn bewaard
    }

    // ------------------------------------------------------------------ audio terugluisteren
    /// <summary>PCM (16 kHz mono) vanaf <paramref name="t"/> seconden in de opname, hoogstens <paramref name="seconds"/> lang.</summary>
    public byte[] AudioAt(double t, double seconds)
    {
        List<Chunk> items;
        lock (_lock) items = _chunks.Values.Select(c => c.Copy()).ToList();
        using var ms = new MemoryStream();
        foreach (var c in items.OrderBy(c => c.Start))
        {
            if (c.Start + c.Dur <= t) continue;
            if (c.Start >= t + seconds) break;
            byte[] pcm;
            try { pcm = Util.ReadPcmFile(ChunkPath(c.Seq)); }
            catch { continue; }
            int from = Math.Max(0, (int)((t - c.Start) * Util.SR)) * 2;
            int to = Math.Min(pcm.Length, (int)((t + seconds - c.Start) * Util.SR) * 2);
            if (to > from) ms.Write(pcm, from, to - from);
        }
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ eindtranscriptie en samenvatting
    void Progress(string status, string msg = "", string? error = null)
    {
        lock (_lock)
        {
            _final = new FinalState(status, msg, error);
            _version++;
        }
        if (msg != "") Log.Write("eind: " + msg);
    }

    public bool Busy
    {
        get { lock (_lock) return _final.Status == "bezig"; }
    }

    /// <summary>Opnieuw proberen zolang Gemini onbereikbaar is, tot network_wait_seconds (standaard 15 min).</summary>
    async Task<T> WithNetRetry<T>(Func<Task<T>> f, string what)
    {
        DateTime? first = null;
        while (true)
        {
            try
            {
                var r = await f();
                lock (_lock) { _netDown = null; _quota = false; }
                return r;
            }
            catch (Exception e) when (AiException.IsTransient(e))
            {
                first ??= DateTime.Now;
                bool quota = AiException.IsQuota(e);
                lock (_lock)
                {
                    _netDown ??= DateTime.Now;
                    _quota = quota;
                    _version++;
                }
                if ((DateTime.Now - first.Value).TotalSeconds > Config.Int("network_wait_seconds")) throw;
                Log.Write($"{what}: {e.Message} - wachten op netwerk");
                Progress("bezig", quota
                    ? $"{what}: tegoed of quotum van de AI op; vul het aan bij de dienst. Nieuwe poging over {NetRetryDelay.TotalSeconds:0} s…"
                    : $"{what}: geen verbinding met de AI; nieuwe poging over {NetRetryDelay.TotalSeconds:0} s…");
                await Task.Delay(NetRetryDelay);
            }
        }
    }

    /// <summary>Eindtranscriptie maken (als die er nog niet is) en daarna, als <paramref name="summary"/>, de les-samenvatting.</summary>
    public void Finalize(bool summary = true)
    {
        lock (_lock)
        {
            if (_final.Status == "bezig") return;
            _final = new FinalState("bezig", "Voorbereiden…", null);
            _version++;
        }
        if (State == "opname") MarkStopped();
        Log.Write($"eind: transcriptie met {Config.Str("final_model")}" +
                  (summary ? $", les-samenvatting door {TextAi.Current.Name} ({TextAi.Model(TextAi.Current)})" : ""));
        Task.Run(async () =>
        {
            try
            {
                lock (_lock) _warnings.Clear();
                // zonder alle audio op schijf zou de eindtranscriptie stukken missen
                if (SaveUnsaved() is > 0 and var n)
                    throw new IOException($"{n} stuk(ken) audio staan nog niet op schijf ({_diskError}). " +
                                          "Maak ruimte vrij of controleer de map en probeer opnieuw; de audio blijft tot dan in het geheugen.");
                if (!File.Exists(TranscriptPath))
                {
                    Progress("bezig", "Vaktermen voorspellen…");
                    try { await PredictTerms(); }
                    catch (Exception e) { Log.Write("vaktermen voorspellen mislukt: " + e.Message); }
                    await FinalTranscript();
                }
                if (TranscriptWarning() is string tw) Warn(tw);
                if (summary) await MakeSummary();
                List<string> w;
                lock (_lock) w = _warnings.ToList();
                // onvolledig is niet hetzelfde als klaar: de leerling ziet wat er ontbreekt en kan opnieuw proberen
                Progress("klaar", w.Count == 0 ? "Klaar" : "⚠ Klaar, maar onvolledig: " + string.Join(" ", w));
            }
            catch (Exception e)
            {
                Log.Write("eind FOUT: " + e);
                Progress("fout", "", e.Message.Length > 400 ? e.Message[..400] : e.Message);
            }
        });
    }

    readonly List<string> _warnings = new();     // wat bij de laatste verwerking onvolledig bleef

    void Warn(string w)
    {
        lock (_lock) if (!_warnings.Contains(w)) _warnings.Add(w);
        Log.Write("eind: waarschuwing: " + w);
    }

    /// <summary>Begin van de regel die in transcriptie.md aangeeft dat ze onvolledig is (en die mee naar de samenvatting gaat).</summary>
    public const string IncompleteMark = "**Let op:**";

    /// <summary>De waarschuwing uit transcriptie.md als ze onvolledig is, anders null.</summary>
    public string? TranscriptWarning()
    {
        if (!File.Exists(TranscriptPath)) return null;
        var l = File.ReadLines(TranscriptPath).FirstOrDefault(x => x.StartsWith(IncompleteMark));
        return l?[IncompleteMark.Length..].Trim();
    }

    /// <summary>opname.wav stap voor stap uit de stukken schrijven: nooit de hele opname tegelijk in het geheugen
    /// (een les van twee uur is ± 230 MB).</summary>
    void WriteRecording(List<Chunk> items)
    {
        var path = Path.Combine(Dir, "opname.wav");
        var tmp = path + ".tmp";
        long n = 0;
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        {
            fs.Write(Util.WavBytes([]));                    // kop; lengtes worden achteraf ingevuld
            foreach (var c in items)
            {
                var pcm = Util.ReadPcmFile(ChunkPath(c.Seq));
                fs.Write(pcm);
                n += pcm.Length;
            }
            if (n > int.MaxValue - 36) throw new IOException("Opname te lang voor één WAV-bestand (meer dan 18 uur).");
            fs.Position = 4;
            fs.Write(BitConverter.GetBytes((int)(36 + n)));
            fs.Position = 40;
            fs.Write(BitConverter.GetBytes((int)n));
        }
        File.Move(tmp, path, true);
    }

    async Task FinalTranscript()
    {
        List<Chunk> items;
        lock (_lock) items = _chunks.Values.Select(c => c.Copy()).ToList();
        if (items.Count == 0) throw new InvalidOperationException("Er is geen audio opgenomen.");
        WriteRecording(items);
        var groups = new List<List<Chunk>>();
        var cur = new List<Chunk>();
        double dur = 0;
        foreach (var c in items.Where(c => !c.Silent))
        {
            cur.Add(c);
            dur += c.Dur;
            if (dur >= Config.Int("final_group_seconds"))
            {
                groups.Add(cur);
                cur = new();
                dur = 0;
            }
        }
        if (cur.Count > 0) groups.Add(cur);
        int done = 0;
        Progress("bezig", $"Transcriptie: 0/{groups.Count} delen");
        using var gate = new SemaphoreSlim(Math.Max(1, Config.Int("final_workers")));
        Exception? setupError = null;     // sleutel/model fout: alle delen zouden zo mislukken
        string? firstError = null;

        // Kind per deel: "ok", "afgekapt" (Gemini stopte op de maximale lengte), "live" (eindverwerking mislukt, live-tekst
        // gebruikt) of "ontbreekt" (mislukt en ook geen live-tekst). Alles behalve "ok" komt zichtbaar in transcriptie.md.
        async Task<(double Start, double End, string Text, string Kind)> Run(List<Chunk> g)
        {
            await gate.WaitAsync();
            var end = g[^1].Start + g[^1].Dur;
            try
            {
                if (Volatile.Read(ref setupError) != null) return (g[0].Start, end, "", "live");   // wordt toch niet gebruikt
                using var ms = new MemoryStream();
                foreach (var c in g) ms.Write(Util.ReadPcmFile(ChunkPath(c.Seq)));
                var wav = Util.WavBytes(Util.Normalize(ms.ToArray()));
                string txt, kind = "ok";
                try
                {
                    var (t, finish) = await WithNetRetry(() => Gemini.GenerateFull(Config.Str("final_model"),
                        Prompts.TranscribeParts(wav, Subject, Glossary, "", LanguageCode, ExpectedTerms), thinking: 1024, timeoutSec: 300, maxTokens: 32000), "Transcriptie");
                    // een leeg antwoord voor een deel met spraak is geen stilte maar een mislukking
                    if (t.Trim() == "") throw new AiException("leeg antwoord voor een deel met spraak");
                    txt = Clean(t, Glossary);
                    if (finish == "MAX_TOKENS") kind = "afgekapt";
                }
                catch (Exception e) when (AiException.IsSetup(e))
                {
                    // geen live-tekst als noodoplossing: eerst de instellingen herstellen, dan opnieuw
                    Log.Write("eindtranscriptie: instellingen fout, gestopt: " + e.Message);
                    Interlocked.CompareExchange(ref setupError, e, null);
                    return (g[0].Start, end, "", "live");
                }
                catch (Exception e)
                {
                    // één deel dat niet lukt (blijvend netwerk weg, geweigerd of leeg antwoord): live-tekst voor dat deel
                    Log.Write("eindtranscriptie: deel mislukt, live-tekst gebruikt: " + e.Message);
                    Interlocked.CompareExchange(ref firstError, e.Message, null);
                    txt = string.Join("\n", g.Where(c => c.Text != "").Select(c => c.Text));
                    kind = txt.Trim() == "" ? "ontbreekt" : "live";
                }
                Progress("bezig", $"Transcriptie: {Interlocked.Increment(ref done)}/{groups.Count} delen");
                return (g[0].Start, end, txt, kind);
            }
            finally { gate.Release(); }
        }

        var parts = await Task.WhenAll(groups.Select(Run));
        // Geen transcriptie.md bij een fout in de instellingen of als geen enkel deel lukte: dan zou een samenvatting
        // op (soms lege) live-tekst gebouwd worden, en een bestaande transcriptie.md wordt nooit opnieuw gemaakt.
        // Zonder bestand maakt "Les-samenvatting maken" de transcriptie later gewoon opnieuw.
        if (setupError is { } se)
            throw new AiException("Eindtranscriptie niet gemaakt: " + se.Message, setup: true);
        if (parts.Length > 0 && parts.All(x => x.Kind is "live" or "ontbreekt"))
            throw new AiException($"Eindtranscriptie niet gemaakt: geen enkel deel lukte ({firstError}). " +
                                  "De opname is bewaard; probeer later opnieuw.");
        var md = new StringBuilder($"# {Title}: transcriptie\n\n");
        md.Append($"*{Created:dd-MM-yyyy HH:mm}{(Subject != "" ? " · " + Subject : "")}{(Teacher != "" ? " · " + Teacher : "")}*\n\n");
        // Deze regel blijft in TranscriptText (dus ook in de opdracht voor de samenvatting) en wordt bij het openen herkend.
        var issues = new List<string>();
        void Count(string kind, string what)
        {
            var list = parts.Where(x => x.Kind == kind).ToList();
            if (list.Count > 0)
                issues.Add($"{list.Count} van {parts.Length} delen {what} ({string.Join(", ", list.Select(x => $"{Util.FmtT(x.Start)}–{Util.FmtT(x.End)}"))})");
        }
        Count("live", "alleen als live-tekst (eindverwerking mislukt)");
        Count("ontbreekt", "zonder tekst (verwerking mislukt)");
        Count("afgekapt", "afgekapt");
        if (issues.Count > 0)
            md.Append($"{IncompleteMark} de transcriptie is onvolledig: {string.Join("; ", issues)}. Kies Opnieuw transcriberen om het nog eens te proberen.\n\n");
        foreach (var (start, end, txt, kind) in parts)
        {
            md.Append($"**[{Util.FmtT(start)}]**{kind switch { "live" => "  *(live-tekst)*", "afgekapt" => "  *(afgekapt)*", _ => "" }}\n\n");
            if (kind == "ontbreekt")
                md.Append($"[ontbreekt: {Util.FmtT(start)}–{Util.FmtT(end)} kon niet getranscribeerd worden]\n\n");
            else
                md.Append(string.Join("\n\n", txt.Split('\n').Where(l => l.Trim() != "")) + "\n\n");
        }
        // atomair: een half geschreven transcriptie.md (crash, schijf vol) zou anders nooit opnieuw gemaakt worden
        Util.WriteAtomic(TranscriptPath, md.ToString());
        Outputs["transcriptie"] = TranscriptPath;
    }

    public string TranscriptPath => Path.Combine(Dir, "transcriptie.md");

    public string TranscriptMarkdown() => File.Exists(TranscriptPath) ? File.ReadAllText(TranscriptPath) : "";

    /// <summary>De transcriptie zonder titel en kanttekeningen, maar met de tijdkoppen.</summary>
    public string TranscriptText()
    {
        if (!File.Exists(TranscriptPath)) return "";
        return string.Join("\n", File.ReadAllLines(TranscriptPath).Where(l => !Regex.IsMatch(l, @"^\s*(#|\*[^*]|>)")));
    }

    /// <summary>Handmatig verbeterde transcriptie bewaren (de vorige versie blijft als transcriptie.vorige.md).</summary>
    public void SaveTranscript(string md)
    {
        md = md.Replace("\r\n", "\n").Replace('\r', '\n');
        if (File.Exists(TranscriptPath)) File.Copy(TranscriptPath, Path.Combine(Dir, "transcriptie.vorige.md"), true);
        Util.WriteAtomic(TranscriptPath, md);
        Outputs["transcriptie"] = TranscriptPath;
        Log.Write("transcriptie handmatig aangepast");
    }

    /// <summary>De eindtranscriptie opnieuw laten maken (bv. na het aanpassen van de woordenlijst).</summary>
    public void RedoTranscript()
    {
        if (Busy) return;
        if (File.Exists(TranscriptPath)) File.Move(TranscriptPath, Path.Combine(Dir, "transcriptie.vorige.md"), true);
        Outputs.Remove("transcriptie");
        Finalize(summary: false);
    }

    public string SummaryPath => Path.Combine(Dir, SummaryKind + ".md");

    /// <summary>De volledige aanvraag voor de samenvatting: opdracht, lesmateriaal, notities en transcriptie.</summary>
    public async Task<JsonArray> SummaryRequest(Action<string>? progress = null, TextAi.Provider? ai = null)
    {
        var (matParts, list) = await Materials.Prepare(Dir, GetMaterials(), progress, ai ?? TextAi.Current);
        var parts = new JsonArray(Gemini.Text(Prompts.Summary(this, list)));
        foreach (var p in matParts) parts.Add(p!.DeepClone());
        parts.Add(Gemini.Text($"=== EIGEN NOTITIES VAN DE LEERLING ===\n{Prompts.Notes(this)}\n\n=== TRANSCRIPTIE VAN DE LES ===\n{TranscriptText()}"));
        return parts;
    }

    async Task MakeSummary()
    {
        Progress("bezig", "Lesmateriaal klaarzetten…");
        var ai = TextAi.Current;
        var parts = await WithNetRetry(() => SummaryRequest(msg => Progress("bezig", msg), ai), "Lesmateriaal");
        var gap = TranscriptWarning();
        if (gap != null)
            parts.Insert(1, Gemini.Text("BELANGRIJK: de transcriptie is onvolledig (" + gap + "). Delen met [ontbreekt: ...] of " +
                                        "*(afgekapt)* missen tekst. Verzin niets voor die delen en schrijf niet alsof de les volledig " +
                                        "is weergegeven; vul ze alleen aan met wat het lesmateriaal zelf zegt, en zeg dat er."));
        Progress("bezig", $"Les-samenvatting schrijven met {ai.Name}…");
        var text = await WithNetRetry(() => TextAi.Generate(AiTask.Summary, parts, provider: ai), "Les-samenvatting");
        if (text.Trim() == "") throw new AiException("Les-samenvatting: de AI gaf een leeg antwoord; er is niets bewaard. Probeer opnieuw.");
        if (TextAi.IsTruncated(text)) Warn("Les-samenvatting afgekapt (maximale lengte bereikt).");
        text = Regex.Replace(text.Trim(), @"^(oké|ok|hier is|zeker)[^\n]*\n+", "", RegexOptions.IgnoreCase);
        text = Util.ApplyGlossary(text, Glossary);
        var meta = string.Join(" · ", new[] { Created.ToString("dd-MM-yyyy"), Teacher, Level }.Where(x => x.Trim() != ""));
        var title = Subject != "" && !Title.StartsWith(Subject, StringComparison.OrdinalIgnoreCase) ? $"{Subject}: {Title}" : Title;
        // een onvolledige transcriptie staat altijd zichtbaar bovenaan, ook als de AI het niet vermeldt
        var note = gap != null ? $"> {IncompleteMark} gemaakt op basis van een onvolledige transcriptie: {gap}\n\n" : "";
        text = $"# {title}\n\n*{meta}*\n\n" + note + text;
        Util.WriteAtomic(SummaryPath, text + "\n");   // nooit een half overschreven samenvatting
        // geen : / \ * ? " < > | in de bestandsnaam
        var safe = Regex.Replace(title, @"[<>:""/\\|?*\x00-\x1F]", "-").Trim(' ', '.');
        if (safe.Length > 70) safe = safe[..70].Trim(' ', '.');
        var docx = DocxIO.MarkdownToDocx(text, Path.Combine(Dir, $"Lessamenvatting - {safe}.docx"), $"Lessamenvatting {title}");
        Outputs[SummaryKind] = docx;
        SaveInfo();
        Log.Write($"les-samenvatting klaar: {docx}");
    }

    public string SummaryText() => File.Exists(SummaryPath) ? File.ReadAllText(SummaryPath) : "";

    public Snapshot Snapshot()
    {
        lock (_lock)
            return new Snapshot(_version, _chunks.Values.Select(c => c.Copy()).ToList(), _final,
                                _chunks.Values.Count(c => c.Status is "wachtrij" or "bezig"), _netDown, _diskError, _unsavedN, _quota);
    }

    // ------------------------------------------------------------------ bestaande les openen
    /// <summary>
    /// Een les uit haar map laden. <paramref name="resume"/>: na een crash verder gaan; stukken zonder live-tekst gaan
    /// terug in de wachtrij.
    /// </summary>
    public static Lesson Open(string dir, bool resume = false)
    {
        var infoPath = Path.Combine(dir, "info.json");
        if (!File.Exists(infoPath)) throw new InvalidOperationException("Geen les van Kortom (info.json ontbreekt): " + dir);
        var info = JsonNode.Parse(File.ReadAllText(infoPath)) as JsonObject ?? new JsonObject();
        string S(string k) => info[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        List<string> L(string k) => (info[k] as JsonArray ?? new JsonArray()).Select(x => x?.ToString() ?? "").Where(x => x != "").ToList();
        var m = new Lesson
        {
            Dir = dir,
            Title = S("titel") is { Length: > 0 } t ? t : Path.GetFileName(dir),
            Subject = S("vak"),
            Teacher = S("leerkracht"),
            Level = S("niveau"),
            Created = DateTime.TryParse(S("aangemaakt"), out var cr) ? cr : Directory.GetCreationTime(dir),
            State = S("status") is { Length: > 0 } st ? st : "gestopt",
            Glossary = string.Join("\n", L("woordenlijst")),
            LanguageCode = S("taal") is { Length: > 0 } lc ? lc : Language.Default.Code,
            ExpectedTerms = string.Join("\n", L("verwachte_termen")),
            _termsKey = S("verwacht_voor"),
        };
        Directory.CreateDirectory(Path.Combine(dir, "stukken"));
        foreach (var x in (info["materiaal"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
            var f = x["bestand"]?.ToString() ?? "";
            if (f == "") continue;
            double? at = x["tijd"] is JsonValue tv && tv.TryGetValue<double>(out var d) ? d : null;
            m._materials.Add(new Material(f, x["soort"]?.ToString() ?? Materials.KindOf(f), at));
        }
        var notes = Path.Combine(dir, "notities.md");
        if (File.Exists(notes)) m.Notes = m._notesWritten = File.ReadAllText(notes);
        if (File.Exists(m.SummaryPath))
        {
            var docx = Directory.GetFiles(dir, "Lessamenvatting - *.docx").OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
            m.Outputs[SummaryKind] = docx ?? m.SummaryPath;
        }
        if (File.Exists(m.TranscriptPath)) m.Outputs["transcriptie"] = m.TranscriptPath;

        double pos = 0;
        // Ontbrekende of onleesbare metagegevens (crash tussen wav en json, schijffout): de lengte komt uit de wav, en het
        // stuk geldt als niet verwerkt, zodat het opnieuw in de wachtrij kan (Notulist 2.10). Alleen als de
        // eindtranscriptie er al is, maakt dat niet meer uit.
        bool hasFinal = File.Exists(m.TranscriptPath);
        int repaired = 0;
        foreach (var wav in Directory.GetFiles(Path.Combine(dir, "stukken"), "*.wav").OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(wav), out var seq)) continue;
            var c = new Chunk { Seq = seq, Start = pos, Dur = Math.Max(0, new FileInfo(wav).Length - 44) / 2.0 / Util.SR, Status = "klaar" };
            var meta = Path.ChangeExtension(wav, ".json");
            bool metaOk = false;
            if (File.Exists(meta))
            {
                try
                {
                    var j = JsonNode.Parse(File.ReadAllText(meta))!;
                    c.Start = j["start"]?.GetValue<double>() ?? pos;
                    c.Dur = j["duur"]?.GetValue<double>() ?? c.Dur;
                    c.Silent = j["stil"]?.GetValue<bool>() ?? false;
                    c.Status = j["status"]?.ToString() ?? "klaar";
                    c.Text = j["tekst"]?.ToString() ?? "";
                    c.Error = j["fout"]?.ToString();
                    metaOk = true;
                }
                catch (Exception e) { Log.Write($"stuk #{seq}: metagegevens onleesbaar: {e.Message}"); }
            }
            if (!metaOk && !hasFinal)
            {
                c.Start = pos;
                c.Silent = false;
                c.Text = "";
                c.Status = "wachtrij";
                c.Error = "metagegevens ontbraken; opnieuw te verwerken";
                repaired++;
            }
            if (c.Status == "bezig") c.Status = "wachtrij";
            if (!resume && c.Status == "wachtrij") c.Status = "fout";
            if (c.Status == "fout" && c.Error is null) c.Error = "niet verwerkt";
            m._chunks[seq] = c;
            if (!metaOk && !hasFinal) m.SaveChunk(c);         // hersteld: volgende keer gewoon leesbaar
            pos = c.Start + c.Dur;
        }
        if (repaired > 0) Log.Write($"{repaired} stuk(ken) zonder geldige metagegevens: opnieuw te verwerken");
        m.StartWorkers();
        if (resume)
            foreach (var c in m._chunks.Values.Where(c => c.Status is "wachtrij" or "fout" && !c.Silent))
            {
                c.Status = "wachtrij";
                c.Error = null;
                m.Enqueue(c.Seq);
            }
        if (!resume && m.State == "opname") m.MarkStopped();
        Log.Write($"les geopend{(resume ? " (herstel)" : "")}: {dir}, {m._chunks.Count} stukken");
        return m;
    }

    /// <summary>Lessen die nog op "opname" staan (crash, stroom weg, afgesloten tijdens de opname).</summary>
    public static List<(string Dir, string Title, DateTime Created, double Seconds)> FindUnfinished(int days = 7)
    {
        var res = new List<(string, string, DateTime, double)>();
        if (!Directory.Exists(Config.DataDir)) return res;
        foreach (var d in Directory.GetDirectories(Config.DataDir))
        {
            try
            {
                var p = Path.Combine(d, "info.json");
                if (!File.Exists(p) || (DateTime.Now - File.GetLastWriteTime(p)).TotalDays > days) continue;
                var info = JsonNode.Parse(File.ReadAllText(p))!;
                if (info["status"]?.ToString() != "opname") continue;
                var wavs = Directory.GetFiles(Path.Combine(d, "stukken"), "*.wav");
                if (wavs.Length == 0) continue;
                var secs = wavs.Sum(w => Math.Max(0, new FileInfo(w).Length - 44)) / 2.0 / Util.SR;
                res.Add((d, info["titel"]?.ToString() ?? Path.GetFileName(d),
                         DateTime.TryParse(info["aangemaakt"]?.ToString(), out var c) ? c : File.GetCreationTime(p), secs));
            }
            catch { /* map overslaan */ }
        }
        return res.OrderByDescending(x => x.Item3).ToList();
    }

    /// <summary>Recentste lessen in de gegevensmap (nieuwste eerst).</summary>
    public static List<(string Dir, string Title)> Recent(int n = 20)
    {
        if (!Directory.Exists(Config.DataDir)) return new();
        return Directory.GetDirectories(Config.DataDir)
            .Where(d => File.Exists(Path.Combine(d, "info.json")))
            .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)
            .Take(n)
            .Select(d =>
            {
                string t;
                try
                {
                    var j = JsonNode.Parse(File.ReadAllText(Path.Combine(d, "info.json")));
                    var vak = j?["vak"]?.ToString() ?? "";
                    t = j?["titel"]?.ToString() ?? "";
                    if (vak != "" && !t.StartsWith(vak, StringComparison.OrdinalIgnoreCase)) t = $"{vak}: {t}";
                }
                catch { t = ""; }
                return (d, t != "" ? t : Path.GetFileName(d));
            }).ToList();
    }
}
