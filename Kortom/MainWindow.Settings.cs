using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace Kortom;

/// <summary>Instellingen: Gemini-sleutel, vakken, opname, taal, modellen, opslagmap (knop Instellingen of Ctrl+,).</summary>
public sealed partial class MainWindow
{
    bool _settingsOpen;

    void Settings_Click(object sender, RoutedEventArgs e) => _ = ShowSettings();

    static readonly string[] GeminiModels = ["gemini-3.5-flash", "gemini-2.5-pro", "gemini-3.1-pro-preview", "gemini-3-flash-preview", "gemini-3.5-flash-lite", "gemini-2.5-flash"];

    async Task ShowSettings()
    {
        if (_settingsOpen) return;
        _settingsOpen = true;
        try { await SettingsDialog(); }
        catch (Exception ex) { Log.Write("instellingen: " + ex); }
        finally { _settingsOpen = false; }
    }

    async Task SettingsDialog()
    {
        var secondary = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var panel = new StackPanel { Spacing = 10, Width = 640 };

        void Section(string t) =>
            panel.Children.Add(new TextBlock { Text = t, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(0, 14, 0, 0) });
        void Hint(string t) =>
            panel.Children.Add(new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, Foreground = secondary, FontSize = 13 });
        static StackPanel Row(params UIElement[] items)
        {
            var r = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var i in items) r.Children.Add(i);
            return r;
        }

        // ---------------------------------------------------------------- AI en sleutels
        Section("AI");
        Hint("De transcriptie gebeurt altijd met Google Gemini (Claude kan geen audio beluisteren; de opname gaat niet naar OpenAI). " +
             "De les-samenvatting, de quiz en flashcards en de antwoorden bij \"Vraag het Kortom\" maakt de AI die je hier kiest.");
        var aiBox = new ComboBox { Header = "Samenvatting, quiz en vragen met", Width = 380, ItemsSource = TextAi.All.Select(p => p.Name).ToList() };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(aiBox, "TextAi");
        aiBox.SelectedIndex = Array.IndexOf(TextAi.All, TextAi.Current);
        panel.Children.Add(aiBox);
        Hint("Sleutels worden bewaard als Windows-omgevingsvariabelen van deze gebruiker (GEMINI_API_KEY, dezelfde als Notulist; " +
             "ANTHROPIC_API_KEY; OPENAI_API_KEY), niet in een bestand. Een bewaarde sleutel wordt nooit getoond; typ een nieuwe om hem te vervangen." +
             (Keys.ProcessOnly ? " (Testmodus: de sleutel blijft alleen in dit proces.)" : ""));
        // per AI: nieuwe sleutel (null = verwijderen), alleen als er iets veranderde
        var keyChanges = new Dictionary<TextAi.Provider, string?>();
        foreach (var prov in TextAi.All)
        {
            var p = prov;
            var box = new PasswordBox { Header = $"{p.Name}-sleutel", Width = 380, PlaceholderText = "plak hier een nieuwe sleutel" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(box, "Key_" + p.KeyVar);
            var state = new TextBlock { Foreground = secondary, FontSize = 13, TextWrapping = TextWrapping.Wrap };
            void ShowState() => state.Text = keyChanges.TryGetValue(p, out var k)
                ? (k is null ? "wordt verwijderd bij Bewaren" : "nieuwe sleutel, wordt bewaard bij Bewaren")
                : "Huidige sleutel: " + Keys.Describe(TextAi.Key(p)) + (p == TextAi.Gemini_ ? " (altijd nodig voor de transcriptie)" : "");
            var test = new Button { Content = "Testen", VerticalAlignment = VerticalAlignment.Bottom };
            var del = new Button { Content = "Verwijderen", VerticalAlignment = VerticalAlignment.Bottom };
            box.PasswordChanged += (_, _) =>
            {
                if (box.Password.Trim() != "") keyChanges[p] = box.Password.Trim();
                else if (keyChanges.TryGetValue(p, out var k) && k != null) keyChanges.Remove(p);
                ShowState();
            };
            test.Click += async (_, _) =>
            {
                var key = box.Password.Trim() is { Length: > 0 } typed ? typed : TextAi.Key(p);
                if (key is null) { state.Text = "Geen sleutel om te testen."; return; }
                test.IsEnabled = false;
                state.Text = "Testen…";
                var err = await TextAi.CheckKey(p, key);
                state.Text = err is null ? "✓ De sleutel werkt." : "⚠ " + err;
                test.IsEnabled = true;
            };
            del.Click += (_, _) =>
            {
                box.Password = "";
                keyChanges[p] = null;
                ShowState();
            };
            panel.Children.Add(Row(box, test, del));
            panel.Children.Add(Row(state, new HyperlinkButton { Content = "Sleutel aanmaken", NavigateUri = new Uri(p.KeyUrl), Padding = new Thickness(0) }));
            ShowState();
        }
        Hint("Zet facturering aan op het Google-project: in het gratis abonnement gebruikt Google je audio en lesmateriaal om zijn producten te verbeteren. " +
             "Claude en ChatGPT rekenen per gebruik af via hun eigen ontwikkelaarsaccount (los van een ChatGPT- of Claude-abonnement).");

        // ---------------------------------------------------------------- vakken
        Section("Vakken");
        var subjects = new TextBox
        {
            Header = "Eén vak per regel (de keuzelijst bovenaan)", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Height = 160, Width = 380, Text = string.Join("\r", Subjects.List()),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(subjects, "SetSubjects");
        var resetSubjects = new Button { Content = "Standaardlijst", VerticalAlignment = VerticalAlignment.Bottom };
        resetSubjects.Click += (_, _) => subjects.Text = string.Join("\r", Subjects.Defaults);
        panel.Children.Add(Row(subjects, resetSubjects));
        Hint("Voor bekende vakken (wiskunde, wetenschappen, talen, geschiedenis …) past de samenvatting zich aan: formules en " +
             "stappenplannen, woordenlijsten, een tijdlijn. Een vak dat je bovenaan intypt, komt vanzelf in de lijst.");

        // ---------------------------------------------------------------- opname
        Section("Opname");
        var mics = _devices.Select(d => d.Name).ToList();
        var micBox = new ComboBox { Header = "Voorkeursmicrofoon", ItemsSource = mics, Width = 380, IsEnabled = !_recording };
        micBox.SelectedIndex = Math.Max(0, mics.IndexOf(Config.Str("mic")));
        panel.Children.Add(micBox);
        if (_recording) Hint("De microfoon kies je na de opname.");
        var silence = new NumberBox
        {
            Header = "Waarschuwen als het zo lang stil blijft (seconden)", Value = Math.Max(20, Config.Int("silence_warn_seconds")),
            Minimum = 20, Maximum = 900, SmallChange = 10, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 380,
        };
        panel.Children.Add(silence);
        Hint("Tip: leg de laptop zo dicht mogelijk bij de leerkracht, of gebruik een externe microfoon. Vraag altijd eerst of je de les mag opnemen.");

        // ---------------------------------------------------------------- taal
        Section("Taal");
        var langBox = new ComboBox { Header = "Standaard taal van de les (voor een vak zonder eigen keuze)", Width = 380, DisplayMemberPath = "Label", ItemsSource = Language.Spoken };
        langBox.SelectedItem = Language.Default;
        panel.Children.Add(langBox);
        var outBox = new ComboBox { Header = "Taal van de les-samenvatting", Width = 380, DisplayMemberPath = "Label", ItemsSource = Language.Written };
        outBox.SelectedItem = Language.Written.FirstOrDefault(o => o.Code == Config.Str("output_language")) ?? Language.Written[0];
        panel.Children.Add(outBox);
        Hint("In een taalles (Frans, Engels, Duits …) worden de talen vanzelf door elkaar getranscribeerd; er wordt niets vertaald.");

        // ---------------------------------------------------------------- modellen
        Section("Modellen");
        ComboBox Model(string header, string key, string[] list)
        {
            var cur = Config.Str(key);
            var c = new ComboBox { Header = header, IsEditable = true, Width = 300, ItemsSource = list.Contains(cur) ? list : list.Prepend(cur).ToArray() };
            c.SelectedItem = cur;
            return c;
        }
        var finalModel = Model("Gemini: eindtranscriptie", "final_model", GeminiModels);
        var summaryModel = Model("Gemini: samenvatting, quiz, vragen", "summary_model", GeminiModels);
        panel.Children.Add(Row(finalModel, summaryModel));
        var liveModel = Model("Gemini: live-transcriptie en vaktaal", "live_model", GeminiModels);
        panel.Children.Add(liveModel);
        var claudeModel = Model("Claude", "claude_model", TextAi.Claude.Models);
        var openAiModel = Model("ChatGPT", "openai_model", TextAi.OpenAI.Models);
        panel.Children.Add(Row(claudeModel, openAiModel));
        Hint("Een model dat niet in de lijst staat, kun je zelf intypen.");

        // ---------------------------------------------------------------- bijwerken
        Section("Bijwerken");
        var autoUpdate = new ToggleSwitch
        {
            Header = "Automatisch bijwerken", IsOn = Config.Bool("auto_update"),
            OnContent = "Nieuwe versies ophalen en installeren als Kortom sluit", OffContent = "Uit",
        };
        panel.Children.Add(autoUpdate);
        var checkNow = new Button { Content = "Nu zoeken naar een nieuwe versie" };
        var updateState = new TextBlock { Foreground = secondary, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        checkNow.Click += async (_, _) =>
        {
            checkNow.IsEnabled = false;
            await CheckForUpdate(manual: true, report: m => updateState.Text = m);
            checkNow.IsEnabled = true;
        };
        panel.Children.Add(Row(checkNow, new TextBlock
        {
            Text = $"Deze versie: {Updater.Current.ToString(3)}", VerticalAlignment = VerticalAlignment.Center, Foreground = secondary,
        }));
        panel.Children.Add(updateState);
        Hint("Kortom kijkt hoogstens één keer per dag op GitHub of er een nieuwe versie is, haalt ze op en controleert ze (sha256) " +
             "voor ze geïnstalleerd wordt. Je lessen en instellingen blijven staan.");

        // ---------------------------------------------------------------- opslag en netwerk
        Section("Opslag en netwerk");
        var dirBox = new TextBox { Header = "Map voor de lessen", Text = Config.Str("data_dir"), Width = 450 };
        var pick = new Button { Content = "Kies…", VerticalAlignment = VerticalAlignment.Bottom };
        pick.Click += async (_, _) =>
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSingleFolderAsync() is { } f) dirBox.Text = f.Path;
        };
        panel.Children.Add(Row(dirBox, pick));
        if (Environment.GetEnvironmentVariable("KORTOM_DATA") is { Length: > 0 })
            Hint("(Testmodus: KORTOM_DATA gaat voor op deze map.)");
        var netWait = new NumberBox
        {
            Header = "Zonder internet de verwerking zo lang laten wachten (minuten)", Value = Math.Max(1, Config.Int("network_wait_seconds") / 60),
            Minimum = 1, Maximum = 240, SmallChange = 5, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 380,
        };
        panel.Children.Add(netWait);

        var cfg = new HyperlinkButton { Content = "Instellingenbestand openen (config.json)", Padding = new Thickness(0), Margin = new Thickness(0, 14, 0, 0) };
        cfg.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(Config.Path) { UseShellExecute = true }); } catch { } };
        panel.Children.Add(cfg);

        foreach (var c in panel.Children.OfType<FrameworkElement>().Where(c => c is TextBox or NumberBox or ComboBox or PasswordBox))
            c.HorizontalAlignment = HorizontalAlignment.Left;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Instellingen",
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(400, Root.ActualHeight - 220), Padding = new Thickness(0, 0, 16, 0) },
            PrimaryButtonText = "Bewaren", CloseButtonText = "Annuleren", DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 760.0;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        // ---------------------------------------------------------------- bewaren
        var changed = new List<string>();
        foreach (var (p, k) in keyChanges)
        {
            Keys.Set(p.KeyVar, k);
            changed.Add($"{p.Name}-sleutel");
        }
        void SetIf(string key, JsonNode value, string label)
        {
            if (Config.Node(key)?.ToJsonString() == value.ToJsonString()) return;
            Config.Set(key, value);
            changed.Add(label);
        }
        var subjList = Util.Names(subjects.Text).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (subjList.Count > 0) SetIf("subjects", new JsonArray(subjList.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()), "vakken");
        if (micBox.SelectedItem is string mic) SetIf("mic", mic, "microfoon");
        if (!double.IsNaN(silence.Value)) SetIf("silence_warn_seconds", (int)Math.Clamp(silence.Value, 20, 900), "stiltewaarschuwing");
        if (langBox.SelectedItem is Language.Option lo) SetIf("language", lo.Code, "voertaal");
        if (outBox.SelectedItem is Language.Option wo) SetIf("output_language", wo.Code, "schrijftaal");
        string Text(ComboBox c) => (c.Text is { Length: > 0 } t ? t : c.SelectedItem as string ?? "").Trim();
        if (Text(finalModel) is { Length: > 0 } fm) SetIf("final_model", fm, "model eindtranscriptie");
        if (Text(summaryModel) is { Length: > 0 } sm) SetIf("summary_model", sm, "model samenvatting");
        if (Text(liveModel) is { Length: > 0 } lm) SetIf("live_model", lm, "model live");
        if (Text(claudeModel) is { Length: > 0 } cm) SetIf("claude_model", cm, "model Claude");
        if (Text(openAiModel) is { Length: > 0 } om) SetIf("openai_model", om, "model ChatGPT");
        if (aiBox.SelectedIndex >= 0) SetIf("text_ai", TextAi.All[aiBox.SelectedIndex].Code, "AI");
        SetIf("auto_update", autoUpdate.IsOn, "automatisch bijwerken");
        if (dirBox.Text.Trim() is { Length: > 0 } dir) SetIf("data_dir", dir, "map");
        if (!double.IsNaN(netWait.Value)) SetIf("network_wait_seconds", (int)Math.Clamp(netWait.Value, 1, 240) * 60, "wachttijd netwerk");

        if (!_recording) LoadDevices();
        if (changed.Contains("vakken"))
        {
            var cur = SubjectText();
            var was = _loading;
            _loading = true;
            SubjectBox.ItemsSource = Subjects.List();
            SetSubjectText(cur);
            _loading = was;
        }
        SetStatus(changed.Count == 0 ? "Instellingen: niets gewijzigd" : "✓ Instellingen bewaard: " + string.Join(", ", changed));
    }
}
