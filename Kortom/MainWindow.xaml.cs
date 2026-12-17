using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace Kortom;

public sealed partial class MainWindow : Window
{
    const string FinalHint = "Na de les maakt Kortom een volledige transcriptie en daarna de les-samenvatting, met je lesmateriaal erin verwerkt.";
    const string LivePlaceholder = "De transcriptie verschijnt hier tijdens de les, per 15 à 30 seconden.";

    // kleuren per thema (licht/donker), gedefinieerd in App.xaml
    static SolidColorBrush Rec => Sc("RecTextBrush");
    static SolidColorBrush RecFaint => Sc("RecFaintBrush");
    static SolidColorBrush RecSoft => Sc("RecSoftBrush");
    static SolidColorBrush WarnBg => Sc("WarnBgBrush");
    static SolidColorBrush WarnFg => Sc("WarnFgBrush");
    static SolidColorBrush OkFg => Sc("OkFgBrush");
    static SolidColorBrush PauseBg => Sc("PauseBgBrush");
    static Brush Res(string key) => (Brush)Application.Current.Resources[key];
    static SolidColorBrush Sc(string key) => (SolidColorBrush)Application.Current.Resources[key];

    Lesson? _lesson;
    Recorder? _recorder;
    Chunker? _chunker;
    bool _diskWarned;          // melding "audio niet op schijf" staat in beeld
    bool _recording, _paused, _stopped, _loading = true, _closing;
    int _failed, _seenVersion = -1, _ticks, _pulse;
    readonly HashSet<string> _shownDocs = new();
    List<(uint Id, string Name)> _devices = new();
    /// <summary>Lesmateriaal dat gekozen werd voor de les begon (de les en haar map bestaan dan nog niet).</summary>
    readonly List<string> _pendingMaterials = new();
    string _notesSaved = "", _subjectShown = "";
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;

    // bewaking van de opname: in een klas is de leerkracht vaak verder weg, dus een lagere drempel
    readonly SignalWatch _micWatch = new(0.003);
    DateTime _lastAudio = DateTime.Now, _lastRestart = DateTime.MinValue;
    bool _warned;

    // naluisteren
    readonly Player _player = new();

    public MainWindow()
    {
        InitializeComponent();
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "kortom.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1400, 900));
        if (AppWindow.Presenter is OverlappedPresenter op)
        {
            op.PreferredMinimumWidth = 1000;
            op.PreferredMinimumHeight = 640;
            op.Maximize();
        }
        AppWindow.Closing += OnClosing;
        // een instelling die niet op schijf raakt: melden in plaats van stil verliezen (Notulist 2.11.2)
        Config.SaveFailed += why => DispatcherQueue.TryEnqueue(() => SetStatus("⚠ Instelling niet bewaard: " + why));

        PrepExpander.IsExpanded = true;
        LanguageBox.ItemsSource = Language.Spoken;
        LoadSubjects();
        LevelBox.Text = Config.Str("level");
        Render.Placeholder(LiveView, LivePlaceholder);
        FinalText.Text = FinalHint;
        SetStatus("Klaar om te starten");
        LoadDevices();
        RenderMaterials();
        _player.Stopped += () => OnUi("naluisteren", UpdatePlayerUi);
        BuildPracticeTab();
        BuildAskTab();
        _loading = false;
        HookTrace();

        // sneltoetsen
        AddAccel(VirtualKey.S, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
        {
            if (_recording) Stop_Click(this, new RoutedEventArgs());
            else if (!_stopped) Start_Click(this, new RoutedEventArgs());
        });
        AddAccel(VirtualKey.P, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => { if (_recording) Pause_Click(this, new RoutedEventArgs()); });
        AddAccel(VirtualKey.F8, VirtualKeyModifiers.None, MarkImportant);
        AddAccel(VirtualKey.F1, VirtualKeyModifiers.None, ShowHelp);
        AddAccel((VirtualKey)188, VirtualKeyModifiers.Control, () => _ = ShowSettings());     // Ctrl+, (komma)
        var alt = new KeyboardAccelerator { Key = VirtualKey.T, Modifiers = VirtualKeyModifiers.Menu };
        alt.Invoked += (_, e) => { InsertTime(); e.Handled = true; };
        NotesBox.KeyboardAccelerators.Add(alt);
        NotesBox.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(300);
        _timer.Tick += (_, _) =>
        {
            try { UpdateTick(); }
            catch (Exception e) { TickError(e); }
        };
        _timer.Start();
        Root.Loaded += OnLoaded;
        UpdateButtons();
        UpdatePrepSummary();
    }

    void AddAccel(VirtualKey key, VirtualKeyModifiers mods, Action act)
    {
        var a = new KeyboardAccelerator { Key = key, Modifiers = mods };
        a.Invoked += (_, e) => { act(); e.Handled = true; };
        Root.KeyboardAccelerators.Add(a);
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        TitleBox.Focus(FocusState.Programmatic);
        if (Keys.Gemini is null && !Gemini.Fake &&
            await Ask("Geen Gemini API-sleutel", "Er is nog geen Gemini API-sleutel ingesteld. Zonder sleutel werken de transcriptie " +
                      "en de samenvatting niet. Nu instellen?", "Instellingen openen", "Later"))
            await ShowSettings();
        await OfferRecovery();
        await CheckForUpdate();
        // deze versie start goed: de terugvaloptie mag weg, maar pas na een minuut (install.ps1 kijkt de eerste 10 s na
        // of de nieuwe versie blijft draaien, en zet anders de vorige terug)
        _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromMinutes(1)); Updater.CleanupPrevious(); });
        await StartupCheck();
        if (Config.Damaged is { } bad)
            await Info("Instellingen onleesbaar", "Het bestand met de instellingen was beschadigd; Kortom start met de standaardinstellingen. " +
                       $"Een kopie van het beschadigde bestand staat in:\n{bad}");
        else if (Config.Frozen)
            await Info("Instellingen onleesbaar", "Het bestand met de instellingen is beschadigd en kon niet apart gezet worden. Kortom start " +
                       $"met de standaardinstellingen en bewaart tot een herstart geen wijzigingen, zodat het origineel niet verloren gaat:\n{Config.Path}");
    }

    /// <summary>
    /// Sleutel, gekozen modellen en een echte proeftranscriptie nakijken (Health.Run, op de achtergrond; Notulist 2.9).
    /// Is een gekozen model verdwenen, dan kan de gebruiker meteen terug naar het standaardmodel.
    /// </summary>
    async Task StartupCheck()
    {
        if (Gemini.Fake || Keys.Gemini is null) return;
        Health.Report r;
        try { r = await Task.Run(() => Health.Run()); }
        catch (Exception e)
        {
            Log.Write("controle bij opstart mislukt: " + e.Message);
            return;
        }
        bool idle = !_recording && _lesson is null;
        if (r.Offline)
        {
            if (idle) SetStatus("⚠ Controle bij opstart: Gemini is niet bereikbaar. Kijk de internetverbinding na.");
            return;
        }
        if (r.Problems.Count == 0)
        {
            if (idle) SetStatus("✓ Controle bij opstart in orde: sleutel, modellen en proeftranscriptie");
            return;
        }
        var fixable = r.Problems.Where(p => p.ConfigKey != null).ToList();
        var text = string.Join("\n\n", r.Problems.Select(p => "• " + p.Text)) +
                   "\n\nZonder oplossing kan de transcriptie of de les-samenvatting mislukken.";
        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Controle bij opstart",
            Content = new ScrollViewer { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, MaxHeight = 420 },
            PrimaryButtonText = fixable.Count > 0 ? "Standaardmodel gebruiken" : "",
            SecondaryButtonText = "Instellingen openen", CloseButtonText = "Later",
            DefaultButton = fixable.Count > 0 ? ContentDialogButton.Primary : ContentDialogButton.Secondary,
        };
        ContentDialogResult res;
        try { res = await d.ShowAsync(); }
        catch (Exception e)       // er stond al een ander dialoogvenster open
        {
            Log.Write("controle bij opstart: melding niet getoond: " + e.Message);
            SetStatus("⚠ Controle bij opstart: " + r.Problems[0].Text);
            return;
        }
        if (res == ContentDialogResult.Primary)
        {
            // de genoemde instelling, en elke andere Gemini-instelling met hetzelfde kapotte model
            var keys = fixable.Select(p => p.ConfigKey!)
                .Concat(fixable.Where(p => p.Model != null)
                    .SelectMany(p => Health.GeminiRoles.Select(g => g.Key).Where(k => Config.Str(k) == p.Model &&
                        Config.Default(k) is { } def && def.ToString() != p.Model)))
                .Distinct().ToList();
            foreach (var k in keys)
            {
                Config.Set(k, Config.Default(k));
                Log.Write($"controle: {k} terug naar standaard ({Config.Str(k)})");
            }
            SetStatus("✓ Standaardmodel ingesteld: " + string.Join(", ", keys.Select(Config.Str).Distinct()));
            UpdatePrepSummary();
        }
        else if (res == ContentDialogResult.Secondary) await ShowSettings();
        else SetStatus("⚠ Controle bij opstart: " + r.Problems[0].Text);
    }

    // ------------------------------------------------------------------ herstel na een crash
    async Task OfferRecovery()
    {
        List<(string Dir, string Title, DateTime Created, double Seconds)> open;
        try { open = Lesson.FindUnfinished(); }
        catch (Exception e)
        {
            Log.Write("herstel zoeken: " + e.Message);
            return;
        }
        foreach (var u in open.Take(3))
        {
            var d = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, Title = "Les niet afgesloten",
                Content = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"De opname van \"{u.Title}\" ({u.Created:dd-MM-yyyy HH:mm}) werd niet gestopt: Kortom of de " +
                           $"computer viel uit, of ging in slaapstand. {Util.FmtT(u.Seconds)} opname is bewaard.\n\n" +
                           "Verder opnemen: de opname loopt verder in dezelfde les.\n" +
                           "Afsluiten en verwerken: transcriptie en les-samenvatting maken van wat er is.\n" +
                           "Laten staan: niets doen; je kunt ze later openen via Les openen.",
                },
                PrimaryButtonText = "Verder opnemen", SecondaryButtonText = "Afsluiten en verwerken", CloseButtonText = "Laten staan",
                DefaultButton = ContentDialogButton.Primary,
            };
            var r = await d.ShowAsync();
            if (r == ContentDialogResult.None)
            {
                try { Lesson.Open(u.Dir).MarkStopped(); } catch (Exception e) { Log.Write("herstel: " + e.Message); }
                continue;
            }
            Lesson m;
            try { m = Lesson.Open(u.Dir, resume: true); }
            catch (Exception e)
            {
                await Info("Kortom", "Kon de les niet openen:\n" + e.Message);
                continue;
            }
            LoadLessonIntoUi(m, resume: true);
            if (r == ContentDialogResult.Secondary)
            {
                _stopped = true;
                UpdateButtons();
                _lesson!.Finalize();
            }
            else SetStatus("✓ Les hersteld: klik Verder opnemen");
            return;
        }
    }

    // ------------------------------------------------------------------ bestaande les openen
    void OpenLessonMenu_Opening(object sender, object e)
    {
        OpenLessonMenu.Items.Clear();
        List<(string Dir, string Title)> recent;
        try { recent = Lesson.Recent(20); }
        catch { recent = new(); }
        foreach (var (dir, title) in recent)
        {
            var date = Path.GetFileName(dir) is { Length: >= 15 } n && DateTime.TryParseExact(n[..15], "yyyy-MM-dd HHmm",
                null, System.Globalization.DateTimeStyles.None, out var dt) ? dt.ToString("dd-MM-yyyy  ") : "";
            var it = new MenuFlyoutItem { Text = date + title };
            var d = dir;
            it.Click += async (_, _) => await OpenLesson(d);
            OpenLessonMenu.Items.Add(it);
        }
        if (recent.Count == 0) OpenLessonMenu.Items.Add(new MenuFlyoutItem { Text = "(nog geen lessen)", IsEnabled = false });
        OpenLessonMenu.Items.Add(new MenuFlyoutSeparator());
        var other = new MenuFlyoutItem { Text = "Andere map…", Icon = new FontIcon { Glyph = "" } };
        other.Click += async (_, _) =>
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var f = await picker.PickSingleFolderAsync();
            if (f != null) await OpenLesson(f.Path);
        };
        OpenLessonMenu.Items.Add(other);
    }

    async Task OpenLesson(string dir)
    {
        if (_recording)
        {
            await Info("Kortom", "Sluit eerst de lopende les af.");
            return;
        }
        if (_lesson is { Busy: true } && !await Ask("Kortom", "De verwerking loopt nog. Toch een andere les openen?"))
            return;
        if (_lesson != null && !_stopped && _lesson.Snapshot().Chunks.Count > 0 &&
            !await Ask("Kortom", "De huidige les is nog niet verwerkt. Toch een andere openen? (Ze blijft bewaard.)"))
            return;
        // eerst nakijken of het een les is, dan de huidige veilig verlaten, pas dan openen
        if (!File.Exists(Path.Combine(dir, "info.json")))
        {
            await Info("Kortom", "Geen les van Kortom (info.json ontbreekt):\n" + dir);
            return;
        }
        if (!await LeaveLesson()) return;
        try
        {
            var m = Lesson.Open(dir);
            LoadLessonIntoUi(m, resume: false);
            SetStatus($"Geopend: {m.Title}");
        }
        catch (Exception e)
        {
            await Info("Kortom", "Kon de les niet openen:\n" + e.Message);
        }
    }

    /// <summary>Een geopende of herstelde les in het venster zetten.</summary>
    void LoadLessonIntoUi(Lesson m, bool resume)
    {
        _player.Stop();
        if (_lesson != null && !ReferenceEquals(_lesson, m)) _lesson.Close();   // vangnet: geen live-workers van de vorige les
        _notesError = null;
        _loading = true;
        try
        {
            _lesson = m;
            _pendingMaterials.Clear();
            SetSubjectText(m.Subject);
            TitleBox.Text = m.Title;
            TeacherBox.Text = m.Teacher;
            LevelBox.Text = m.Level;
            LanguageBox.SelectedItem = Language.Get(m.LanguageCode);
            ShowExpected(m);
            GlossaryBox.Text = m.Glossary;
            NotesBox.Text = m.Notes;
            _notesSaved = m.Notes;
            foreach (var v in new[] { TranscriptView, SummaryView }) v.Blocks.Clear();
            _shownDocs.Clear();
            _seenVersion = -1;
            _failed = 0;
            SetFinal(FinalHint);
            var (seq, samples) = m.Position();
            TimerText.Text = Util.FmtT(samples / (double)Util.SR);
            if (resume)
            {
                _chunker = new Chunker(m.AddChunk, startSeq: seq, startSamples: samples) { MinLevel = 0.004 };
                _stopped = false;
                Tabs.SelectedItem = TabLive;
            }
            else
            {
                _chunker = null;
                _stopped = true;
                Tabs.SelectedItem = m.Outputs.ContainsKey(Lesson.SummaryKind) ? TabSummary : TabTranscript;
            }
        }
        finally { _loading = false; }
        RenderMaterials();
        UpdatePrepSummary();
        if (!resume) ShowOutputs();
        UpdateTick();
        UpdateButtons();
    }

    // ------------------------------------------------------------------ dialogen en meldingen
    async Task<bool> Ask(string title, string text, string yes = "Ja", string no = "Nee")
    {
        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = yes, CloseButtonText = no, DefaultButton = ContentDialogButton.Primary,
        };
        return await d.ShowAsync() == ContentDialogResult.Primary;
    }

    async Task Info(string title, string text)
    {
        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK", DefaultButton = ContentDialogButton.Close,
        };
        await d.ShowAsync();
    }

    static string Kind(string msg) =>
        msg.StartsWith('⚠') ? "warn" : msg.StartsWith('●') ? "rec" :
        msg.StartsWith('⏸') ? "pause" : msg.StartsWith('✓') || msg.StartsWith('★') ? "ok" : "plain";

    void SetStatus(string msg)
    {
        if (StatusText.Text == msg && StatusBorder.Tag is not null) return;
        StatusBorder.Tag = true;
        StatusText.Text = msg;
        var k = Kind(msg);
        StatusBorder.Background = k switch
        {
            "warn" => WarnBg, "rec" => RecSoft, "pause" => PauseBg, _ => new SolidColorBrush(Colors.Transparent),
        };
        StatusText.Foreground = k switch
        {
            "warn" => WarnFg, "rec" => Rec, "ok" => OkFg, "pause" => Res("TextFillColorPrimaryBrush"),
            _ => Res("TextFillColorSecondaryBrush"),
        };
        StatusText.FontWeight = k is "warn" or "rec" ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
    }

    void SetFinal(string msg, bool busy = false)
    {
        FinalText.Text = msg;
        var k = Kind(msg);
        FinalText.Foreground = k switch { "warn" => WarnFg, "ok" => OkFg, _ => Res("TextFillColorSecondaryBrush") };
        BusyRing.IsActive = busy;
        BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ vak, leerkracht, vaktermen
    void LoadSubjects()
    {
        var was = _loading;
        _loading = true;
        var list = Subjects.List();
        SubjectBox.ItemsSource = list;
        var last = Config.Str("subject");
        if (last != "") SetSubjectText(last);
        ApplySubject(SubjectText(), force: true);
        _loading = was;
    }

    string SubjectText() => (SubjectBox.Text is { Length: > 0 } t ? t : SubjectBox.SelectedItem as string ?? "").Trim();

    void SetSubjectText(string s)
    {
        var was = _loading;
        _loading = true;
        var idx = (SubjectBox.ItemsSource as List<string>)?.FindIndex(x => x.Equals(s, StringComparison.OrdinalIgnoreCase)) ?? -1;
        SubjectBox.SelectedIndex = idx;
        SubjectBox.Text = s;
        _subjectShown = s;
        _loading = was;
    }

    void SubjectBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SubjectBox.SelectedItem is not string s) return;
        ApplySubject(s);
    }

    void SubjectBox_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args) => ApplySubject(args.Text.Trim());

    void SubjectBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_loading) ApplySubject(SubjectText());
    }

    /// <summary>
    /// Ander vak gekozen: leerkracht en vaktermen van dat vak tonen (zolang de les nog niet begonnen is). Wat je voor
    /// het vorige vak intypte, wordt eerst bij dat vak onthouden.
    /// </summary>
    void ApplySubject(string s, bool force = false)
    {
        if (!force && s.Equals(_subjectShown, StringComparison.OrdinalIgnoreCase)) return;
        if (_lesson is null)
        {
            RememberSubjectDetails(_subjectShown);
            TeacherBox.Text = Config.ForSubject(s, "teacher");
            GlossaryBox.Text = Config.ForSubject(s, "glossary");
            LanguageBox.SelectedItem = Language.ForSubject(s);
        }
        _subjectShown = s;
        UpdatePrepSummary();
    }

    void RememberSubjectDetails(string subject)
    {
        if (subject.Trim() == "") return;
        Config.SetForSubject(subject, "teacher", TeacherBox.Text.Trim());
        Config.SetForSubject(subject, "glossary", NormGlossary());
        Config.SetForSubject(subject, "language", LanguageCode());
    }

    string LanguageCode() => (LanguageBox.SelectedItem as Language.Option ?? Language.Default).Code;

    void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (_lesson is null) RememberSubjectDetails(SubjectText());
        else SyncDetails();
    }

    /// <summary>De door Gemini voorspelde vaktaal tonen (onder de vaktermen).</summary>
    void ShowExpected(Lesson? m)
    {
        var terms = m is null ? new List<string>() : Util.Names(m.ExpectedTerms);
        if (terms.Count == 0)
        {
            ExpectedText.Text = "Bij de start voorspelt Gemini de vaktaal uit het vak, het onderwerp en het lesmateriaal.";
            ToolTipService.SetToolTip(ExpectedText, null);
            return;
        }
        ExpectedText.Text = $"Gemini verwacht ook ({terms.Count}): " + string.Join(", ", terms);
        ToolTipService.SetToolTip(ExpectedText, string.Join("\n", terms));
    }

    void PrepExpander_Changed(Expander sender, object args) => UpdatePrepSummary();

    void UpdatePrepSummary()
    {
        if (PrepSummary is null || TeacherBox is null) return;          // tijdens het opbouwen van het venster
        if (PrepExpander.IsExpanded)
        {
            PrepSummary.Text = "";
            return;
        }
        var parts = new List<string>();
        if (TeacherBox.Text.Trim() != "") parts.Add(TeacherBox.Text.Trim());
        if (LevelBox.Text.Trim() != "") parts.Add(LevelBox.Text.Trim());
        if (Util.Names(NormGlossary()).Count is int g and > 0) parts.Add($"{g} vakterm(en)");
        PrepSummary.Text = string.Join(", ", parts);
    }

    string NotesText() => NotesBox.Text.Replace("\r\n", "\n").Replace('\r', '\n');
    string NormGlossary() => GlossaryBox.Text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>Wat er in het venster staat (vak, onderwerp, leerkracht ...) overnemen in de les.</summary>
    void SyncDetails()
    {
        if (_lesson is null) return;
        _lesson.SetDetails(TitleBox.Text, SubjectText(), TeacherBox.Text, LevelBox.Text, NormGlossary(), LanguageCode());
        RememberSubjectDetails(SubjectText());
        if (!_stopped) _lesson.PredictTermsInBackground();      // onderwerp of taal veranderd tijdens de les
    }

    // ------------------------------------------------------------------ lesmateriaal
    async void AddMaterial_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        foreach (var ext in Materials.Extensions) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var files = await picker.PickMultipleFilesAsync();
        if (files is { Count: > 0 }) await AddMaterials(files.Select(f => f.Path));
    }

    void Material_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Toevoegen als lesmateriaal";
    }

    async void Material_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        await AddMaterials(items.OfType<StorageFile>().Select(f => f.Path));
    }

    async Task AddMaterials(IEnumerable<string> paths)
    {
        var ok = new List<string>();
        var skipped = new List<string>();
        foreach (var p in paths)
        {
            if (!Materials.Extensions.Contains(Path.GetExtension(p).ToLowerInvariant()))
            {
                skipped.Add(Path.GetFileName(p));
                continue;
            }
            try
            {
                if (_lesson != null)
                {
                    // tijdens de opname: foto's krijgen het tijdstip in de les mee
                    double? at = _recording && Materials.KindOf(p) == "afbeelding" ? _chunker?.Seconds : null;
                    _lesson.AddMaterial(p, at);
                }
                else if (!_pendingMaterials.Contains(p)) _pendingMaterials.Add(p);
                ok.Add(Path.GetFileName(p));
            }
            catch (Exception ex)
            {
                Log.Write($"lesmateriaal toevoegen ({p}): {ex.Message}");
                skipped.Add($"{Path.GetFileName(p)} ({ex.Message})");
            }
        }
        RenderMaterials();
        if (ok.Count > 0 && _lesson != null && !_stopped) _lesson.PredictTermsInBackground();
        if (ok.Count > 0)
            SetStatus(_lesson is { } l && _stopped && l.Outputs.ContainsKey(Lesson.SummaryKind)
                ? $"✓ Toegevoegd: {string.Join(", ", ok)}. Klik Maak les-samenvatting opnieuw om het te verwerken."
                : $"✓ Toegevoegd: {string.Join(", ", ok)}");
        if (skipped.Count > 0)
            await Info("Lesmateriaal", "Niet toegevoegd:\n" + string.Join("\n", skipped) +
                       "\n\nMogelijk: PowerPoint (.pptx), pdf, Word (.docx), afbeeldingen (jpg, png, webp, heic) en tekst.");
        UpdateButtons();
    }

    void RenderMaterials()
    {
        MaterialList.Items.Clear();
        var items = _lesson != null
            ? _lesson.GetMaterials().Select(m => (Name: m.File, Label: Materials.Label(m)))
            : _pendingMaterials.Select(p => (Name: Path.GetFileName(p), Label: Materials.Label(new Material(p, Materials.KindOf(p)))));
        var list = items.ToList();
        if (list.Count == 0)
        {
            MaterialList.Items.Add(new TextBlock
            {
                Text = "Nog geen lesmateriaal. Voeg de PowerPoint of cursus van de leerkracht toe, of een foto van het bord: " +
                       "de samenvatting verwijst dan naar de dia's en vult aan met wat er gezegd werd. Kan ook na de les.",
                Foreground = Res("TextFillColorTertiaryBrush"), TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false,
            });
            return;
        }
        foreach (var (name, label) in list)
        {
            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(2, 2, 2, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var glyph = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".pptx" or ".ppt" => "", ".pdf" => "", ".docx" => "", ".txt" or ".md" => "", _ => "",
            };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
            var txt = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            txt.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = name });
            txt.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "   " + label, Foreground = Res("TextFillColorSecondaryBrush"), FontSize = 12 });
            Grid.SetColumn(txt, 1);
            row.Children.Add(txt);
            var del = new Button { Padding = new Thickness(6), Content = new FontIcon { Glyph = "", FontSize = 10 } };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(del, name + " weghalen");
            ToolTipService.SetToolTip(del, "Weghalen");
            var n = name;
            del.Click += (_, _) => DispatcherQueue.TryEnqueue(() => RemoveMaterial(n));
            Grid.SetColumn(del, 2);
            row.Children.Add(del);
            MaterialList.Items.Add(row);
        }
    }

    void RemoveMaterial(string name)
    {
        if (_lesson is { Busy: true }) return;
        if (_lesson != null)
        {
            _lesson.RemoveMaterial(name);
            if (!_stopped) _lesson.PredictTermsInBackground();
        }
        else _pendingMaterials.RemoveAll(p => Path.GetFileName(p) == name);
        RenderMaterials();
    }

    // ------------------------------------------------------------------ microfoons
    void LoadDevices()
    {
        try { _devices = Recorder.ListDevices(); }
        catch (Exception e)
        {
            _devices = new();
            SetStatus("⚠ Microfoons: " + e.Message);
        }
        var was = _loading;
        _loading = true;
        MicBox.ItemsSource = _devices.Select(d => d.Name).ToList();
        var want = Config.Str("mic");
        var idx = _devices.FindIndex(d => d.Name == want);
        MicBox.SelectedIndex = idx >= 0 ? idx : (_devices.Count > 0 ? 0 : -1);
        _loading = was;
    }

    void RefreshMics_Click(object sender, RoutedEventArgs e) => LoadDevices();

    void MicBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && MicBox.SelectedItem is string s) Config.Set("mic", s);
    }

    uint DeviceId() => MicBox.SelectedIndex >= 0 && MicBox.SelectedIndex < _devices.Count
        ? _devices[MicBox.SelectedIndex].Id : Recorder.WaveMapper;

    // ------------------------------------------------------------------ opname
    void NewLessonObj()
    {
        var subject = SubjectText();
        _lesson = new Lesson(TitleBox.Text, subject, TeacherBox.Text, LevelBox.Text, NormGlossary(), LanguageCode());
        foreach (var p in _pendingMaterials)
        {
            try { _lesson.AddMaterial(p); }
            catch (Exception e) { Log.Write($"lesmateriaal {p}: {e.Message}"); }
        }
        _pendingMaterials.Clear();
        // vak, niveau, leerkracht en vaktermen onthouden; een nieuw vak komt in de lijst
        Config.Set("subject", subject);
        Config.Set("level", LevelBox.Text.Trim());
        RememberSubjectDetails(subject);
        var list = Subjects.List();
        if (subject != "" && !list.Contains(subject, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(subject);
            Config.Set("subjects", list);
            var was = _loading;
            _loading = true;
            SubjectBox.ItemsSource = list;
            SetSubjectText(subject);
            _loading = was;
        }
        if (TitleBox.Text.Trim() == "") TitleBox.Text = _lesson.Title;
        _lesson.SetNotes(NotesText());
        _notesSaved = NotesText();
        _chunker = new Chunker(_lesson.AddChunk) { MinLevel = 0.004 };
        _lesson.PredictTermsInBackground();
        _seenVersion = -1;
        _shownDocs.Clear();
        _stopped = false;
        RenderMaterials();
    }

    void OnAudio(byte[] data)
    {
        var now = DateTime.Now;
        _lastAudio = now;
        _micWatch.Feed(Util.Rms(data), now);
        if (_paused || _chunker is null) return;
        _chunker.Push(data);
    }

    async void Start_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_lesson is null) NewLessonObj();
            _paused = false;
            _recorder = new Recorder(DeviceId(), OnAudio);
            _recorder.Start();
        }
        catch (Exception ex)
        {
            _recorder = null;
            await Info("Kortom", "Opname starten mislukt:\n" + ex.Message);
            return;
        }
        _recording = true;
        ResetWatch();
        _player.Stop();
        UpdateButtons();
        SetStatus(RecStatus);
        Tabs.SelectedItem = TabLive;
        PrepExpander.IsExpanded = false;          // tijdens de les: ruimte voor lesmateriaal en notities
        NotesBox.Focus(FocusState.Programmatic);
    }

    const string RecStatus = "● Opname loopt";

    void Pause_Click(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        if (_paused) _chunker?.Flush();
        else
        {
            ResetWatch();
            _player.Stop();
        }
        SetStatus(_paused ? "⏸ Gepauzeerd: wat nu gezegd wordt, komt niet in de opname" : RecStatus);
        UpdateButtons();
    }

    async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (!await Ask("Les afsluiten?", "Opname stoppen en de transcriptie en de les-samenvatting maken?" +
                       (_lesson?.GetMaterials().Count == 0 ? "\n\nTip: je hebt nog geen lesmateriaal toegevoegd. Dat kan ook later; " +
                                                             "maak dan de samenvatting opnieuw." : ""),
                       "Afsluiten en verwerken", "Verder opnemen"))
            return;
        _paused = true;
        _recorder?.Stop();
        _recorder = null;
        _chunker?.Flush();
        _recording = false;
        _stopped = true;
        UpdateButtons();
        SaveNotes();
        SyncDetails();
        _lesson!.Finalize();
    }

    async void TranscribeFile_Click(object sender, RoutedEventArgs e)
    {
        if (_lesson != null && !_stopped)
        {
            await Info("Kortom", "Sluit eerst de lopende les af (Les afsluiten of Nieuwe les).");
            return;
        }
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
        foreach (var ext in new[] { ".wav", ".mp3", ".m4a", ".ogg", ".flac" }) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var f = await picker.PickSingleFileAsync();
        if (f is null) return;
        if (_lesson != null && _stopped)
        {
            if (!await LeaveLesson()) return;
            ResetForNewLesson(keepMaterials: false);
        }
        if (TitleBox.Text.Trim() == "") TitleBox.Text = Path.GetFileNameWithoutExtension(f.Path);
        NewLessonObj();
        _stopped = true;
        UpdateButtons();
        SetStatus("Audiobestand inlezen…");
        var (m, ch, path) = (_lesson!, _chunker!, f.Path);
        try
        {
            await Task.Run(() =>
            {
                var pcm = Util.LoadAudioFile(path);
                for (int i = 0; i < pcm.Length; i += Util.SR * 2)
                    ch.Push(pcm[i..Math.Min(pcm.Length, i + Util.SR * 2)]);
                ch.Flush();
            });
            SaveNotes();
            m.Finalize();
        }
        catch (Exception ex)
        {
            await Info("Kortom", "Kon het bestand niet verwerken:\n" + ex.Message);
        }
    }

    // ------------------------------------------------------------------ ★ belangrijk en notities
    void Star_Click(object sender, RoutedEventArgs e) => MarkImportant();

    /// <summary>★ met het tijdstip in de notities; de samenvatting legt de nadruk op wat rond dat moment gezegd werd.</summary>
    void MarkImportant()
    {
        if (!_recording) return;
        var t = _chunker?.Seconds ?? 0;
        var notes = NotesText();
        var sep = notes == "" || notes.EndsWith('\n') ? "" : "\n";
        NotesBox.Text = notes + sep + $"[{Util.FmtT(t)}] ★ ";
        NotesBox.SelectionStart = NotesBox.Text.Length;
        NotesBox.Focus(FocusState.Programmatic);
        SaveNotes();
        SetStatus($"★ Gemarkeerd als belangrijk op {Util.FmtT(t)}; typ eventueel waarom");
        Log.Step($"★ op {Util.FmtT(t)}");
    }

    void NotesBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Alt+T via de KeyboardAccelerator; dit vangt het geval waarin Alt als systeemtoets binnenkomt
        if (e.Key == VirtualKey.T && InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            InsertTime();
            e.Handled = true;
        }
    }

    void InsertTime()
    {
        var s = _chunker?.Seconds ?? 0;
        var ins = $"[{Util.FmtT(s)}] ";
        var pos = Math.Min(NotesBox.SelectionStart, NotesBox.Text.Length);
        NotesBox.Text = NotesBox.Text.Insert(pos, ins);
        NotesBox.SelectionStart = pos + ins.Length;
    }

    /// <summary>
    /// Notities bewaren. Gooit nooit (ook niet vanuit de timer of Les afsluiten): bij een fout false, één melding in de
    /// statusbalk per nieuwe fout, en de notities blijven "niet bewaard" zodat de volgende poging ze opnieuw probeert.
    /// </summary>
    bool SaveNotes() => SaveNotes(out _);

    string? _notesError;

    bool SaveNotes(out string? error)
    {
        error = null;
        var txt = NotesText();
        if (_lesson is null || txt == _notesSaved) return true;
        try
        {
            _lesson.SetNotes(txt);
            _notesSaved = txt;
            if (_notesError != null) SetStatus("✓ Notities weer bewaard");
            _notesError = null;
            return true;
        }
        catch (Exception e)
        {
            error = e.Message;
            if (_notesError != e.Message)
            {
                Log.Write("notities bewaren: " + e.Message);
                SetStatus("⚠ Notities niet bewaard: " + e.Message);
            }
            _notesError = e.Message;
            return false;
        }
    }

    /// <summary>
    /// Notities wegschrijven voor een les uit beeld gaat (andere les, afsluiten). Mislukt het, dan opnieuw proberen of
    /// bewust verdergaan (de laatste wijzigingen gaan dan verloren).
    /// </summary>
    async Task SaveWork()
    {
        while (_lesson != null && !SaveNotes(out var error))
            if (!await Ask("Kortom", $"Je notities konden niet bewaard worden ({error}).\n\nKopieer ze eventueel eerst; " +
                                     "zonder bewaren gaan de laatste wijzigingen verloren.", "Opnieuw proberen", "Toch verder"))
                return;
    }

    /// <summary>
    /// Eén controle voor elke overgang naar een andere les (nieuw, openen, audiobestand): audio die nog alleen in het
    /// geheugen staat, eerst op schijf zetten, of anders elders veiligstellen. Lukt geen van beide, dan false: de les
    /// blijft open, er gaat niets verloren.
    /// </summary>
    bool SecureAudio(out string? note)
    {
        note = null;
        var m = _lesson;
        if (m is null || m.SaveUnsaved() == 0) return true;
        try
        {
            var dir = m.RescueUnsaved();
            note = $"Een deel van de audio kon niet in de map van de les bewaard worden. Het is veiliggesteld in\n{dir}\n\n" +
                   "Zie LEESMIJ.txt in die map om het terug bij de les te zetten.";
            return true;
        }
        catch (Exception e)
        {
            Log.Write("audio veiligstellen mislukt: " + e.Message);
            return false;
        }
    }

    /// <summary>De huidige les verlaten (na <see cref="SecureAudio"/>) en haar live-verwerking stoppen (Notulist 2.10-2.11).</summary>
    async Task<bool> LeaveLesson()
    {
        if (_lesson is null) return true;
        string? note;
        while (!SecureAudio(out note))
        {
            var s = _lesson.Snapshot();
            if (!await Ask("Kortom", $"{s.Unsaved} stuk(ken) audio staan nog niet op schijf ({s.DiskError}) en konden ook niet elders " +
                                     "veiliggesteld worden.\n\nMaak ruimte vrij of controleer de map en probeer opnieuw. Tot dan blijft deze " +
                                     "les open, zodat de audio niet verloren gaat.", "Opnieuw proberen", "Annuleren"))
                return false;
        }
        if (note != null) await Info("Audio veiliggesteld", note);
        await SaveWork();
        _lesson.Close();
        return true;
    }

    // ------------------------------------------------------------------ na afloop
    void MakeSummary_Click(object sender, RoutedEventArgs e)
    {
        if (_lesson is null || _lesson.Busy) return;
        SaveNotes();
        SyncDetails();
        _shownDocs.Remove(Lesson.SummaryKind);
        _lesson.Finalize();
    }

    void Word_Click(object sender, RoutedEventArgs e)
    {
        if (_lesson?.Outputs.GetValueOrDefault(Lesson.SummaryKind) is string p && File.Exists(p))
            Process.Start(new ProcessStartInfo(p) { UseShellExecute = true });
    }

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_lesson is null) return;
        var transcript = ReferenceEquals(Tabs.SelectedItem, TabTranscript) && _lesson.Outputs.ContainsKey("transcriptie");
        var dp = new DataPackage();
        dp.SetText(transcript ? _lesson.TranscriptMarkdown() : _lesson.SummaryText());
        Clipboard.SetContent(dp);
        SetStatus(transcript ? "✓ Transcriptie gekopieerd" : "✓ Les-samenvatting gekopieerd");
    }

    void Folder_Click(object sender, RoutedEventArgs e)
    {
        if (_lesson != null) Process.Start(new ProcessStartInfo(_lesson.Dir) { UseShellExecute = true });
    }

    void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_lesson is null) return;
        foreach (var c in _lesson.Snapshot().Chunks.Where(c => c.Status == "fout")) _lesson.Retry(c.Seq);
    }

    async void New_Click(object sender, RoutedEventArgs e)
    {
        if (_lesson is { Busy: true } && !await Ask("Kortom", "De verwerking loopt nog. Toch een nieuwe les beginnen?"))
            return;
        if (!await LeaveLesson()) return;      // audio die nog niet op schijf staat eerst veiligstellen
        ResetForNewLesson();
    }

    void ResetForNewLesson(bool keepMaterials = false)
    {
        SyncDetails();
        _player.Stop();
        _lesson?.Close();
        _lesson = null;
        _notesError = null;
        _chunker = null;
        _stopped = false;
        _failed = 0;
        if (!keepMaterials) _pendingMaterials.Clear();
        ShowExpected(null);
        TitleBox.Text = "";
        NotesBox.Text = "";
        _notesSaved = "";
        foreach (var v in new[] { TranscriptView, SummaryView }) v.Blocks.Clear();
        Render.Placeholder(LiveView, LivePlaceholder);
        TimerText.Text = "00:00";
        SetFinal(FinalHint);
        PrepExpander.IsExpanded = true;
        Tabs.SelectedItem = TabLive;
        SetStatus("Klaar om te starten");
        ShowTranscriptEditor(false);
        RenderMaterials();
        UpdateButtons();
    }

    // ------------------------------------------------------------------ periodiek bijwerken
    static void Show(UIElement el, bool on) => el.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    void UpdateButtons()
    {
        var m = _lesson;
        var busy = m is { Busy: true };
        Show(StartBtn, !_recording && !_stopped);
        Show(StarBtn, _recording);
        Show(PauseBtn, _recording);
        Show(StopBtn, _recording);
        Show(RecButtons, _recording || !_stopped);
        Show(RecDot, _recording || !_stopped);
        StartText.Text = m != null ? "Verder opnemen" : "Les opnemen";
        PauseText.Text = _paused ? "Hervatten" : "Pauze";
        PauseIcon.Glyph = _paused ? "" : "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StartBtn, StartText.Text);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PauseBtn, PauseText.Text);
        FileBtn.IsEnabled = OpenLessonBtn.IsEnabled = !_recording;
        MicBox.IsEnabled = RefreshMics.IsEnabled = !_recording;
        AddMaterialBtn.IsEnabled = !busy;
        var canDoc = m != null && _stopped && !busy;
        var hasOut = m != null && m.Outputs.ContainsKey(Lesson.SummaryKind);
        MakeSummaryBtn.Content = hasOut ? "Maak les-samenvatting opnieuw" : "Maak les-samenvatting";
        RetryBtn.Content = $"⚠  Mislukte stukken opnieuw ({_failed})";
        Show(WordBtn, hasOut);
        Show(CopyBtn, hasOut || m != null && m.Outputs.ContainsKey("transcriptie"));
        Show(MakeSummaryBtn, canDoc);
        Show(FolderBtn, m != null);
        Show(NewBtn, m != null && _stopped);
        Show(RetryBtn, m != null && _failed > 0);
        Show(TranscriptTools, canDoc && m!.Outputs.ContainsKey("transcriptie"));
        RefreshPractice();
    }

    void UpdateTick()
    {
        var ch = _chunker;
        if (ch != null) TimerText.Text = Util.FmtT(ch.Seconds);
        var live = _recording && !_paused;
        _pulse = (_pulse + 1) % 4;
        RecDot.Fill = live ? (_pulse < 2 ? Rec : RecFaint)
                           : _recording ? Res("TextFillColorTertiaryBrush") : new SolidColorBrush(Colors.Transparent);
        TimerText.Foreground = live ? Rec : Res("TextFillColorPrimaryBrush");
        static double Meter(double lvl) => lvl > 0 ? Math.Clamp((Math.Log10(lvl + 1e-5) + 3) * 45, 0, 100) : 0;
        LevelBar.Value = _recording ? Meter(_micWatch.Level) : 0;
        if (live) CheckSignals();
        if (_player.Playing) StopPlayText.Text = $"Stop afspelen ({Util.FmtT(_player.Position)})";
        var m = _lesson;
        if (m is null) return;
        if (++_ticks % 7 == 0) SaveNotes();          // notities ongeveer elke 2 s bewaren
        // audio die niet op schijf kon: ongeveer elke 10 s opnieuw proberen (ook als er geen nieuwe stukken komen)
        if (_ticks % 33 == 0) m.SaveUnsaved();
        var snap = m.Snapshot();
        if (snap.Version == _seenVersion) return;
        _seenVersion = snap.Version;
        var atBottom = LiveScroll.VerticalOffset >= LiveScroll.ScrollableHeight - 40;
        if (snap.Chunks.Count > 0) Render.Live(LiveView, snap.Chunks, PlayAt);
        ShowExpected(m);
        if (atBottom) LiveScroll.UpdateLayout();
        if (atBottom) LiveScroll.ChangeView(null, LiveScroll.ScrollableHeight, null, true);
        _failed = snap.Chunks.Count(c => c.Status == "fout");
        var f = snap.Final;
        if (f.Status == "bezig")
        {
            SetFinal(f.Progress, busy: true);
            SetStatus("Verwerken…");
        }
        else if (f.Status == "fout")
        {
            SetFinal("⚠ Verwerking mislukt: " + f.Error);
            SetStatus("⚠ Verwerking mislukt");
        }
        else if (f.Status == "klaar")
        {
            SetFinal($"✓ Klaar en bewaard in de map {Path.GetFileName(m.Dir)}");
            SetStatus("✓ Klaar");
        }
        if (f.Status is "klaar" or "fout") ShowOutputs();
        if (snap.DiskError is string de && snap.Unsaved > 0)
        {
            // gaat voor alles: zonder ingreep gaat deze audio verloren bij het afsluiten
            SetFinal($"⚠ Audio kan niet bewaard worden ({de}): {snap.Unsaved} stuk(ken) wachten in het geheugen en worden " +
                     "vanzelf opnieuw weggeschreven. Maak ruimte vrij of controleer de map van de les.");
            SetStatus("⚠ Audio niet op schijf");
            _diskWarned = true;
        }
        else if (_diskWarned)
        {
            _diskWarned = false;
            SetFinal("✓ Alle audio staat weer op schijf");
            if (_recording) SetStatus(_paused ? "⏸ Gepauzeerd: wat nu gezegd wordt, komt niet in de opname" : RecStatus);
        }
        else if (f.Status is "klaar" or "fout") { }
        else if (snap.NetDown is DateTime nq && snap.Pending > 0 && snap.Quota)
            SetFinal($"⚠ Gemini-tegoed of -quotum op (sinds {nq:HH:mm}): {snap.Pending} stuk(ken) wachten. Vul het tegoed aan op " +
                     "aistudio.google.com; daarna gaan ze vanzelf verder. De opname loopt gewoon door.");
        else if (snap.NetDown is DateTime nd && snap.Pending > 0)
            SetFinal($"⚠ Geen verbinding met Gemini (sinds {nd:HH:mm}): {snap.Pending} stuk(ken) wachten en worden vanzelf opnieuw verstuurd. " +
                     "De opname loopt gewoon door.");
        else if (snap.Pending > 0 && _recording) SetFinal($"In verwerking: {snap.Pending} stuk(ken)");
        UpdateButtons();
    }

    // ------------------------------------------------------------------ bewaking van de opname
    void ResetWatch()
    {
        var now = DateTime.Now;
        _micWatch.Reset(now);
        _lastAudio = now;
        _warned = false;
    }

    /// <summary>
    /// Een stille fout kost de hele les: waarschuwen als de microfoon te lang zwijgt, en de opname opnieuw starten als
    /// er helemaal geen audio meer binnenkomt (slaapstand, apparaat losgekoppeld).
    /// </summary>
    void CheckSignals()
    {
        var now = DateTime.Now;
        var lim = Math.Max(20, Config.Int("silence_warn_seconds"));
        string? warn = null;
        var gap = (now - _lastAudio).TotalSeconds;
        if (gap > 3)
        {
            if ((now - _lastRestart).TotalSeconds > 5) RestartCapture(gap);
            warn = _recorder is null
                ? "⚠ De microfoon is niet beschikbaar; Kortom probeert ze opnieuw te openen. Kies eventueel een andere microfoon."
                : "⚠ De microfoon gaf geen geluid meer (slaapstand of losgekoppeld); de opname is opnieuw gestart";
        }
        else if (_micWatch.DeadFor(now) > 3 && _micWatch.Level == 0)
            warn = "⚠ Deze microfoon geeft geen geluid; kies een andere of controleer of ze gedempt is";
        else if (_micWatch.DeadFor(now) > lim)
            warn = $"⚠ Al {_micWatch.DeadFor(now):0} s geen signaal van de microfoon: gedempt of losgekoppeld?";
        else if (_micWatch.SilentFor(now) > lim)
            warn = $"⚠ Al {_micWatch.SilentFor(now):0} s niemand te horen: is dit de juiste microfoon? Of is het stil in de klas (dan mag je dit negeren)?";
        if (warn != null)
        {
            SetStatus(warn);
            LevelBar.Foreground = WarnFg;
            if (!_warned)
            {
                _warned = true;
                Log.Write("waarschuwing: " + warn);
                FlashTaskbar();
            }
        }
        else if (_warned)
        {
            _warned = false;
            LevelBar.ClearValue(Control.ForegroundProperty);
            SetStatus(RecStatus);
            Log.Write("opname: signaal weer in orde");
        }
    }

    void RestartCapture(double gap)
    {
        _lastRestart = DateTime.Now;
        Log.Write($"opname: {gap:0} s geen audio, opname opnieuw starten");
        try { _recorder?.Stop(); } catch { }
        _recorder = null;
        try
        {
            var rec = new Recorder(DeviceId(), OnAudio);
            rec.Start();
            _recorder = rec;
            _lastAudio = DateTime.Now;
            _micWatch.Reset(DateTime.Now);
        }
        catch (Exception e) { Log.Write("opname opnieuw starten mislukt: " + e.Message); }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct FlashInfo { public uint Size; public IntPtr Hwnd; public uint Flags, Count, Timeout; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool FlashWindowEx(ref FlashInfo fi);

    /// <summary>Taakbalkknop laten knipperen (geen geluid: dat zou in de opname komen).</summary>
    void FlashTaskbar()
    {
        try
        {
            var fi = new FlashInfo
            {
                Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FlashInfo>(),
                Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this), Flags = 3 | 12, Count = 0, Timeout = 0,   // ALL | TIMERNOFG
            };
            FlashWindowEx(ref fi);
        }
        catch { }
    }

    // ------------------------------------------------------------------ naluisteren
    async void PlayAt(double t)
    {
        if (_lesson is not { } m) return;
        if (_recording && !_paused)
        {
            SetStatus("⚠ Naluisteren kan tijdens de pauze of na de opname (anders komt het geluid mee in de opname)");
            return;
        }
        var from = Math.Max(0, t - 2);
        try
        {
            var pcm = await Task.Run(() => m.AudioAt(from, 90));
            if (pcm.Length == 0)
            {
                SetStatus("⚠ Geen audio op dat tijdstip");
                return;
            }
            _player.Play(pcm, from);
            SetStatus($"▶ Afspelen vanaf {Util.FmtT(from)}");
        }
        catch (Exception e)
        {
            Log.Write("afspelen: " + e);
            SetStatus("⚠ Afspelen lukt niet: " + e.Message);
        }
        UpdatePlayerUi();
    }

    void UpdatePlayerUi()
    {
        Show(StopPlayBtn, _player.Playing);
        if (_player.Playing) StopPlayText.Text = $"Stop afspelen ({Util.FmtT(_player.Position)})";
    }

    void StopPlay_Click(object sender, RoutedEventArgs e) => _player.Stop();

    // ------------------------------------------------------------------ uitvoer tonen, transcriptie verbeteren
    void ShowOutputs()
    {
        var m = _lesson!;
        if (File.Exists(m.TranscriptPath) && _shownDocs.Add("transcriptie"))
            RenderTranscript();
        if (m.Outputs.ContainsKey(Lesson.SummaryKind) && _shownDocs.Add(Lesson.SummaryKind))
        {
            Render.Markdown(SummaryView, m.SummaryText());
            Tabs.SelectedItem = TabSummary;
        }
    }

    void RenderTranscript()
    {
        if (_lesson is not { } m) return;
        var md = m.TranscriptMarkdown();
        var times = Timing.Estimate(md, m.Snapshot().Chunks);
        Render.Transcript(TranscriptView, md, times, PlayAt);
    }

    void ShowTranscriptEditor(bool on)
    {
        EditTranscriptBtn.IsChecked = on;
        EditTranscriptText.Text = on ? "Bewaren" : "Bewerken";
        Show(TranscriptEdit, on);
        Show(TranscriptScroll, !on);
        RedoTranscriptBtn.IsEnabled = !on;
    }

    async void EditTranscript_Click(object sender, RoutedEventArgs e)
    {
        if (_lesson is not { } m) return;
        if (EditTranscriptBtn.IsChecked == true)
        {
            TranscriptEdit.Text = m.TranscriptMarkdown();
            ShowTranscriptEditor(true);
            TranscriptEdit.Focus(FocusState.Programmatic);
            return;
        }
        try { m.SaveTranscript(TranscriptEdit.Text); }
        catch (Exception ex)
        {
            await Info("Kortom", "Bewaren mislukt:\n" + ex.Message);
            EditTranscriptBtn.IsChecked = true;
            return;
        }
        ShowTranscriptEditor(false);
        RenderTranscript();
        SetStatus("✓ Transcriptie bewaard; klik Maak les-samenvatting opnieuw om de samenvatting bij te werken");
    }

    async void RedoTranscript_Click(object sender, RoutedEventArgs e)
    {
        if (_lesson is not { } m || m.Busy) return;
        if (!await Ask("Opnieuw transcriberen?", "De transcriptie opnieuw laten maken met de huidige vaktermen? De huidige versie " +
                       "blijft bewaard als transcriptie.vorige.md. Daarna kun je de samenvatting opnieuw maken.",
                       "Opnieuw transcriberen", "Annuleren"))
            return;
        SyncDetails();
        _shownDocs.Remove("transcriptie");
        TranscriptView.Blocks.Clear();
        m.RedoTranscript();
        UpdateButtons();
    }

    async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closing) return;
        if (_recording)
        {
            args.Cancel = true;
            if (!await Ask("Kortom", "De opname loopt nog. Toch afsluiten?", "Afsluiten", "Annuleren")) return;
        }
        _closing = true;
        _paused = true;
        _recorder?.Stop();
        _recorder = null;
        // het lopende stuk (tot 30 s) staat nog alleen in het geheugen: wegschrijven, zodat herstel het terugvindt
        try { _chunker?.Flush(); }
        catch (Exception e) { Log.Write("afsluiten: laatste audio bewaren: " + e.Message); }
        if ((_lesson?.SaveUnsaved() ?? 0) > 0)
        {
            args.Cancel = true;
            // zoals bij wisselen: eerst elders veiligstellen; pas als ook dat niet lukt, "Toch afsluiten" aanbieden
            string? note;
            while (!SecureAudio(out note) &&
                   await Ask("Kortom", $"{_lesson!.Snapshot().Unsaved} stuk(ken) audio staan nog niet op schijf ({_lesson.Snapshot().DiskError}) " +
                                       "en konden ook niet elders veiliggesteld worden.\n\n" +
                                       "Maak ruimte vrij of controleer de map en probeer opnieuw. Afsluiten gooit deze audio weg.",
                             "Opnieuw proberen", "Toch afsluiten")) { }
            if (note != null) await Info("Audio veiliggesteld", note);
        }
        if (!SaveNotes())
        {
            args.Cancel = true;
            await SaveWork();
        }
        _lesson?.Close();
        if (_lesson is null) RememberSubjectDetails(SubjectText());
        else SyncDetails();
        _player.Dispose();
        _help?.Close();
        _timer.Stop();
        InstallUpdateOnClose();
        if (args.Cancel) Close();
    }
}
