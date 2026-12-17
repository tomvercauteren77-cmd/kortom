using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kortom;

/// <summary>Tab "Vraag het Kortom": vragen stellen over alle lessen die met Kortom verwerkt werden.</summary>
public sealed partial class MainWindow
{
    const string AllSubjects = "Alle vakken";
    readonly List<(string Q, string A)> _askHistory = new();
    string? _askSystem;
    bool _askBusy;
    CancellationTokenSource? _askCts;

    ComboBox _askSubject = null!;
    TextBlock _askInfo = null!;
    StackPanel _askChat = null!;
    ScrollViewer _askScroll = null!;
    TextBox _askBox = null!;
    Button _askBtn = null!;
    ProgressRing _askRing = null!;

    void BuildAskTab()
    {
        var secondary = Res("TextFillColorSecondaryBrush");
        var root = new Grid { Padding = new Thickness(16, 12, 16, 12), RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _askSubject = new ComboBox { Width = 200 };
        ToolTipService.SetToolTip(_askSubject, "Alleen de lessen van dit vak gebruiken");
        _askSubject.SelectionChanged += (_, _) => { if (!_loading) NewConversation(); };
        var newBtn = new Button { Content = "Nieuw gesprek" };
        newBtn.Click += (_, _) => NewConversation();
        _askInfo = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = secondary, TextWrapping = TextWrapping.Wrap };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(_askSubject);
        top.Children.Add(newBtn);
        top.Children.Add(_askInfo);
        root.Children.Add(top);

        _askChat = new StackPanel { Spacing = 14 };
        _askScroll = new ScrollViewer { Content = _askChat, Padding = new Thickness(0, 0, 12, 0) };
        Grid.SetRow(_askScroll, 1);
        root.Children.Add(_askScroll);

        _askBox = new TextBox
        {
            PlaceholderText = "Stel een vraag over je lessen, bv. \"Wat is het verschil tussen mitose en meiose?\" (Enter = vragen)",
            AcceptsReturn = false, TextWrapping = TextWrapping.Wrap,
        };
        _askBox.KeyDown += async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { e.Handled = true; await AskQuestion(); }
        };
        _askBtn = new Button { Content = "Vraag", Style = (Style)Application.Current.Resources["AccentButtonStyle"], VerticalAlignment = VerticalAlignment.Bottom };
        _askBtn.Click += async (_, _) => await AskQuestion();
        _askRing = new ProgressRing { Width = 18, Height = 18, IsActive = false, Visibility = Visibility.Collapsed };
        var bottom = new Grid { ColumnSpacing = 8 };
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.Children.Add(_askBox);
        Grid.SetColumn(_askRing, 1);
        bottom.Children.Add(_askRing);
        Grid.SetColumn(_askBtn, 2);
        bottom.Children.Add(_askBtn);
        Grid.SetRow(bottom, 2);
        root.Children.Add(bottom);
        TabAsk.Content = root;
        Tabs.SelectionChanged += (_, _) => { if (ReferenceEquals(Tabs.SelectedItem, TabAsk)) RefreshAskSubjects(); };
        RefreshAskSubjects();
    }

    /// <summary>De keuzelijst met vakken bijwerken (vakken met verwerkte lessen), zonder het gesprek te wissen.</summary>
    void RefreshAskSubjects()
    {
        var docs = Library.Load();
        var subjects = Library.Subjects(docs);
        var cur = _askSubject.SelectedItem as string ?? AllSubjects;
        var was = _loading;
        _loading = true;
        _askSubject.ItemsSource = subjects.Prepend(AllSubjects).ToList();
        _askSubject.SelectedItem = subjects.Contains(cur) ? cur : AllSubjects;
        _loading = was;
        var n = AskSubject() is { } s ? docs.Count(d => d.Subject.Equals(s, StringComparison.OrdinalIgnoreCase)) : docs.Count;
        if (_askHistory.Count == 0)
            _askInfo.Text = n == 0 ? "Nog geen verwerkte lessen. Neem een les op; daarna kun je hier vragen stellen over alles wat je leerde."
                                   : $"{n} les(sen) met samenvatting of transcriptie · antwoorden met {TextAi.Current.Name}";
        _askBtn.IsEnabled = _askBox.IsEnabled = n > 0 && !_askBusy;
        if (_askChat.Children.Count == 0 && n > 0)
            AddChat(null, "Stel een vraag over je lessen. Kortom zoekt de lessen die erbij passen en zegt uit welke les het antwoord komt.", hint: true);
    }

    string? AskSubject() => _askSubject.SelectedItem is string s && s != AllSubjects ? s : null;

    void NewConversation()
    {
        _askCts?.Cancel();
        _askHistory.Clear();
        _askSystem = null;
        _askChat.Children.Clear();
        RefreshAskSubjects();
    }

    void AddChat(string? question, string answer, bool hint = false, bool error = false)
    {
        if (question != null)
            _askChat.Children.Add(new Border
            {
                Background = Res("AccentFillColorDefaultBrush"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8),
                HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 640,
                Child = new TextBlock
                {
                    Text = question, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                    Foreground = Res("TextOnAccentFillColorPrimaryBrush"),
                },
            });
        if (hint || error)
        {
            _askChat.Children.Add(new TextBlock
            {
                Text = answer, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Foreground = error ? Rec : Res("TextFillColorSecondaryBrush"), FontStyle = hint ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
            });
        }
        else
        {
            var box = new RichTextBlock { IsTextSelectionEnabled = true, FontSize = 15, LineHeight = 22 };
            Render.Markdown(box, answer);
            _askChat.Children.Add(box);
        }
        _askScroll.UpdateLayout();
        _askScroll.ChangeView(null, _askScroll.ScrollableHeight, null, true);
    }

    async Task AskQuestion()
    {
        var q = _askBox.Text.Trim();
        if (q == "" || _askBusy) return;
        _askBusy = true;
        _askBox.Text = "";
        if (_askChat.Children.Count == 1 && _askHistory.Count == 0) _askChat.Children.Clear();     // de uitleg weg
        AddChat(q, "", hint: true);
        var waiting = (TextBlock)_askChat.Children[^1];
        waiting.Text = "Kortom zoekt in je lessen…";
        _askRing.IsActive = true;
        _askRing.Visibility = Visibility.Visible;
        _askBtn.IsEnabled = false;
        _askCts = new CancellationTokenSource();
        var ct = _askCts.Token;
        try
        {
            if (_askSystem is null)
            {
                // de leerstof wordt één keer per gesprek gekozen, met de eerste vraag
                var subject = AskSubject();
                var (system, info) = await Task.Run(() =>
                {
                    var docs = Library.Load(subject);
                    var (ctx, used, full) = Library.BuildContext(docs, q);
                    return (Library.System(ctx, used.Count, docs.Count - used.Count),
                            $"{used.Count} les(sen), waarvan {full.Count} met de volledige transcriptie" +
                            (docs.Count > used.Count ? $"; {docs.Count - used.Count} paste(n) niet meer mee" : ""));
                });
                _askSystem = system;
                _askInfo.Text = $"Leerstof voor dit gesprek: {info} · {TextAi.Current.Name}";
                Log.Write($"vragen: {info}, {system.Length} tekens");
            }
            var sys = _askSystem;
            var history = _askHistory.ToList();
            waiting.Text = $"{TextAi.Current.Name} denkt na…";
            var answer = await Task.Run(() => Library.Ask(sys, history, q, ct), ct);
            if (ct.IsCancellationRequested) return;
            _askChat.Children.Remove(waiting);
            AddChat(null, answer);
            _askHistory.Add((q, answer));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write("vragen: " + ex.Message);
            _askChat.Children.Remove(waiting);
            AddChat(null, "⚠ Het lukte niet: " + ex.Message, error: true);
        }
        finally
        {
            _askBusy = false;
            _askRing.IsActive = false;
            _askRing.Visibility = Visibility.Collapsed;
            _askBtn.IsEnabled = true;
            _askBox.Focus(FocusState.Programmatic);
        }
    }
}
