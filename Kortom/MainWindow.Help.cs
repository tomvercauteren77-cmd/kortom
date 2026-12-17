using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Kortom;

/// <summary>Handleiding (Assets\Help.md) in een eigen venster; F1 of de ?-knop.</summary>
public sealed partial class MainWindow
{
    Window? _help;

    static string HelpPath => Path.Combine(AppContext.BaseDirectory, "Assets", "Help.md");

    void Help_Click(object sender, RoutedEventArgs e) => ShowHelp();

    void About_Click(object sender, RoutedEventArgs e) => _ = ShowAbout();

    /// <summary>Waarom de naam Kortom; dezelfde tekst staat in Help.md (Over Kortom).</summary>
    public const string WhyName =
        "Omdat het woord zelf al de belofte is: “kortom” is precies wat je zegt vlak voor je iets samenvat. " +
        "Twee uur les, en dan: kortom, dit moet je weten.";

    async Task ShowAbout()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        var secondary = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var panel = new StackPanel { Spacing = 10, MaxWidth = 460 };
        panel.Children.Add(new TextBlock { Text = $"Versie {version}", Foreground = secondary });
        panel.Children.Add(new TextBlock
        {
            Text = "Neemt een les op, schrijft ze uit en maakt er een les-samenvatting van om te studeren, met het " +
                   "lesmateriaal van de leerkracht erin verwerkt. Daarna oefen je met flashcards en een quiz, en stel je vragen over " +
                   "alles wat je leerde. Met Google Gemini, en naar keuze Claude of ChatGPT.",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Waarom Kortom?", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            Margin = new Thickness(0, 6, 0, 0),
        });
        panel.Children.Add(new TextBlock { Text = WhyName, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock
        {
            Text = "Vraag altijd eerst aan de leerkracht of je de les mag opnemen.",
            TextWrapping = TextWrapping.Wrap, Foreground = secondary, Margin = new Thickness(0, 6, 0, 0),
        });
        var dlg = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Over Kortom", Content = panel,
            PrimaryButtonText = "Handleiding", CloseButtonText = "Sluiten", DefaultButton = ContentDialogButton.Close,
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary) ShowHelp();
    }

    void ShowHelp()
    {
        if (_help != null)
        {
            _help.Activate();
            return;
        }
        string md;
        try { md = File.ReadAllText(HelpPath); }
        catch (Exception ex)
        {
            _ = Info("Kortom", "De handleiding ontbreekt: " + ex.Message);
            return;
        }
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        var box = new RichTextBlock { IsTextSelectionEnabled = true, FontSize = 15, LineHeight = 22, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
        Render.Markdown(box, md);
        var word = new Button { Content = "Openen in Word" };
        word.Click += (_, _) =>
        {
            try
            {
                var path = Path.Combine(Path.GetTempPath(), $"Kortom handleiding {version}.docx");
                DocxIO.MarkdownToDocx(md, path, "Kortom: handleiding");
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Write("handleiding naar Word: " + ex.Message); }
        };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(24, 12, 24, 0) };
        bar.Children.Add(word);
        bar.Children.Add(new TextBlock
        {
            Text = $"Kortom {version}", VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        var scroll = new ScrollViewer { Content = box, Padding = new Thickness(24, 8, 24, 24) };
        Grid.SetRow(scroll, 1);
        root.Children.Add(bar);
        root.Children.Add(scroll);
        var w = new Window { Title = "Kortom: handleiding", Content = root, SystemBackdrop = new MicaBackdrop() };
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "kortom.ico");
        if (File.Exists(icon)) w.AppWindow.SetIcon(icon);
        var scale = Root.XamlRoot?.RasterizationScale ?? 1;
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        w.AppWindow.Resize(new Windows.Graphics.SizeInt32(Math.Min(area.Width, (int)(940 * scale)), Math.Min(area.Height - 40, (int)(1000 * scale))));
        w.Closed += (_, _) => _help = null;
        _help = w;
        w.Activate();
    }
}
