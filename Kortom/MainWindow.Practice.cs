using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace Kortom;

/// <summary>Tab "Oefenen": flashcards en een quiz over de les die open staat.</summary>
public sealed partial class MainWindow
{
    PracticeSet? _practice;
    string? _practiceDir;
    bool _practiceBusy;
    int _cardIx, _quizIx, _quizScore, _quizDone;
    bool _cardFlipped, _quizChecked;
    List<int> _cardOrder = new();

    Button _makePracticeBtn = null!, _exportBtn = null!;
    TextBlock _practiceInfo = null!;
    ProgressRing _practiceRing = null!;
    SelectorBar _practiceMode = null!;
    Grid _cardsView = null!, _quizView = null!;
    Border _card = null!;
    TextBlock _cardSide = null!, _cardText = null!, _cardCount = null!;
    TextBlock _quizCount = null!, _quizQuestion = null!, _quizFeedback = null!;
    RadioButtons _quizOptions = null!;
    Button _quizCheck = null!;

    void BuildPracticeTab()
    {
        var secondary = Res("TextFillColorSecondaryBrush");
        var root = new Grid { Padding = new Thickness(16, 12, 16, 12), RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _makePracticeBtn = new Button { Content = "Maak quiz en flashcards" };
        _makePracticeBtn.Click += async (_, _) => await MakePractice();
        _exportBtn = new Button { Content = "Flashcards exporteren…" };
        ToolTipService.SetToolTip(_exportBtn, "Als tekstbestand voor Anki of Quizlet (voorkant, tab, achterkant)");
        _exportBtn.Click += async (_, _) => await ExportCards();
        _practiceRing = new ProgressRing { Width = 16, Height = 16, IsActive = false, Visibility = Visibility.Collapsed };
        _practiceInfo = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = secondary, TextWrapping = TextWrapping.Wrap };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(_makePracticeBtn);
        top.Children.Add(_exportBtn);
        top.Children.Add(_practiceRing);
        top.Children.Add(_practiceInfo);
        root.Children.Add(top);

        _practiceMode = new SelectorBar();
        _practiceMode.Items.Add(new SelectorBarItem { Text = "Flashcards", IsSelected = true });
        _practiceMode.Items.Add(new SelectorBarItem { Text = "Quiz" });
        _practiceMode.SelectionChanged += (_, _) => ShowPracticeMode();
        Grid.SetRow(_practiceMode, 1);
        root.Children.Add(_practiceMode);

        // ---- flashcards
        _cardsView = new Grid { RowSpacing = 10 };
        _cardsView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _cardsView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _cardSide = new TextBlock { Foreground = secondary, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
        _cardText = new TextBlock
        {
            FontSize = 22, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            IsTextSelectionEnabled = true,
        };
        var cardStack = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28) };
        cardStack.Children.Add(_cardSide);
        cardStack.Children.Add(_cardText);
        _card = new Border
        {
            Child = cardStack, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), MinHeight = 220,
            BorderBrush = Res("CardStrokeColorDefaultBrush"), Background = Res("CardBackgroundFillColorDefaultBrush"),
        };
        ToolTipService.SetToolTip(_card, "Klik of druk op de spatiebalk om de kaart om te draaien");
        _card.Tapped += (_, _) => FlipCard();
        _cardsView.Children.Add(_card);
        var nav = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        Button B(string text, Action act)
        {
            var b = new Button { Content = text };
            b.Click += (_, _) => act();
            nav.Children.Add(b);
            return b;
        }
        B("◀ Vorige", () => MoveCard(-1));
        B("Omdraaien", FlipCard);
        B("Volgende ▶", () => MoveCard(1));
        _cardCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = secondary, Margin = new Thickness(8, 0, 8, 0) };
        nav.Children.Add(_cardCount);
        B("Schudden", ShuffleCards);
        Grid.SetRow(nav, 1);
        _cardsView.Children.Add(nav);

        // ---- quiz
        _quizView = new Grid { RowSpacing = 10, Visibility = Visibility.Collapsed };
        var quiz = new StackPanel { Spacing = 12, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        _quizCount = new TextBlock { Foreground = secondary };
        _quizQuestion = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        _quizOptions = new RadioButtons();
        _quizFeedback = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        _quizCheck = new Button { Content = "Controleer", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        _quizCheck.Click += (_, _) => QuizButton();
        quiz.Children.Add(_quizCount);
        quiz.Children.Add(_quizQuestion);
        quiz.Children.Add(_quizOptions);
        quiz.Children.Add(_quizCheck);
        quiz.Children.Add(_quizFeedback);
        _quizView.Children.Add(new ScrollViewer { Content = quiz });

        var body = new Grid();
        body.Children.Add(_cardsView);
        body.Children.Add(_quizView);
        Grid.SetRow(body, 2);
        root.Children.Add(body);
        TabPractice.Content = root;

        var space = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Space };
        space.Invoked += (_, e) => { if (_cardsView.Visibility == Visibility.Visible) { FlipCard(); e.Handled = true; } };
        _card.KeyboardAccelerators.Add(space);
        RefreshPractice();
    }

    /// <summary>Na het openen of afsluiten van een les: oefenmateriaal van die les laden en de knoppen bijwerken.</summary>
    void RefreshPractice()
    {
        if (_makePracticeBtn is null) return;          // venster nog in opbouw
        var m = _lesson;
        if (m?.Dir != _practiceDir)
        {
            _practiceDir = m?.Dir;
            _practice = m != null ? Practice.Load(m.Dir) : null;
            _cardOrder = Enumerable.Range(0, _practice?.Cards.Count ?? 0).ToList();
            _cardIx = 0;
            _cardFlipped = false;
            ResetQuiz();
        }
        var ready = m != null && _stopped && !m.Busy && (m.Outputs.ContainsKey(Lesson.SummaryKind) || m.Outputs.ContainsKey("transcriptie"));
        _makePracticeBtn.IsEnabled = ready && !_practiceBusy;
        _makePracticeBtn.Content = _practice != null ? "Maak quiz en flashcards opnieuw" : "Maak quiz en flashcards";
        _exportBtn.IsEnabled = _practice is { Cards.Count: > 0 };
        if (!_practiceBusy)
            _practiceInfo.Text = _practice is { } p
                ? $"{p.Cards.Count} flashcards en {p.Quiz.Count} quizvragen, gemaakt met {p.Ai} op {p.Made:d-M-yyyy}"
                : ready ? $"Kortom maakt flashcards en een quiz uit de samenvatting en de transcriptie van deze les (met {TextAi.Current.Name})."
                : "Na de les (als de samenvatting of de transcriptie klaar is) kun je hier oefenen.";
        ShowCard();
        ShowQuestion();
    }

    async Task MakePractice()
    {
        if (_lesson is not { } m || _practiceBusy) return;
        _practiceBusy = true;
        _practiceRing.IsActive = true;
        _practiceRing.Visibility = Visibility.Visible;
        _practiceInfo.Text = $"Quiz en flashcards maken met {TextAi.Current.Name}…";
        RefreshPractice();
        try
        {
            SaveNotes();
            var set = await Task.Run(() => Practice.Make(m));
            if (_lesson == m)
            {
                _practice = set;
                _cardOrder = Enumerable.Range(0, set.Cards.Count).ToList();
                _cardIx = 0;
                _cardFlipped = false;
                ResetQuiz();
            }
            SetStatus($"✓ {set.Cards.Count} flashcards en {set.Quiz.Count} quizvragen klaar");
        }
        catch (Exception ex)
        {
            Log.Write("oefenen: " + ex.Message);
            await Info("Quiz en flashcards", "Het lukte niet:\n" + ex.Message);
        }
        finally
        {
            _practiceBusy = false;
            _practiceRing.IsActive = false;
            _practiceRing.Visibility = Visibility.Collapsed;
            RefreshPractice();
        }
    }

    void ShowPracticeMode()
    {
        var quiz = _practiceMode.SelectedItem == _practiceMode.Items[1];
        Show(_quizView, quiz);
        Show(_cardsView, !quiz);
    }

    // ------------------------------------------------------------------ flashcards
    void ShowCard()
    {
        if (_practice is not { Cards.Count: > 0 } p)
        {
            _cardSide.Text = "";
            _cardText.Text = "Nog geen flashcards.";
            _cardCount.Text = "";
            return;
        }
        var c = p.Cards[_cardOrder[_cardIx]];
        _cardSide.Text = _cardFlipped ? "ANTWOORD" : "VRAAG";
        _cardText.Text = _cardFlipped ? c.Back : c.Front;
        _cardText.FontSize = _cardFlipped ? 18 : 22;
        _cardCount.Text = $"{_cardIx + 1} / {p.Cards.Count}";
    }

    void FlipCard()
    {
        if (_practice is not { Cards.Count: > 0 }) return;
        _cardFlipped = !_cardFlipped;
        ShowCard();
    }

    void MoveCard(int d)
    {
        if (_practice is not { Cards.Count: > 0 } p) return;
        _cardIx = (_cardIx + d + p.Cards.Count) % p.Cards.Count;
        _cardFlipped = false;
        ShowCard();
    }

    void ShuffleCards()
    {
        _cardOrder = _cardOrder.OrderBy(_ => Random.Shared.Next()).ToList();
        _cardIx = 0;
        _cardFlipped = false;
        ShowCard();
    }

    async Task ExportCards()
    {
        if (_practice is not { Cards.Count: > 0 } p || _lesson is not { } m) return;
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = $"Flashcards {m.Title}" };
        picker.FileTypeChoices.Add("Tekst met tabs (Anki, Quizlet)", [".txt"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (await picker.PickSaveFileAsync() is not { } f) return;
        await File.WriteAllTextAsync(f.Path, Practice.ToTsv(p), new System.Text.UTF8Encoding(false));
        SetStatus($"✓ {p.Cards.Count} flashcards bewaard in {f.Name}");
    }

    // ------------------------------------------------------------------ quiz
    void ResetQuiz()
    {
        _quizIx = _quizScore = _quizDone = 0;
        _quizChecked = false;
    }

    void ShowQuestion()
    {
        _quizFeedback.Text = "";
        if (_practice is not { Quiz.Count: > 0 } p)
        {
            _quizCount.Text = "";
            _quizQuestion.Text = "Nog geen quiz.";
            _quizOptions.ItemsSource = null;
            _quizCheck.Visibility = Visibility.Collapsed;
            return;
        }
        _quizCheck.Visibility = Visibility.Visible;
        if (_quizIx >= p.Quiz.Count)
        {
            _quizCount.Text = "";
            _quizQuestion.Text = $"Klaar! Je score: {_quizScore} / {p.Quiz.Count}" +
                                 (_quizScore == p.Quiz.Count ? " 🎉" : _quizScore >= p.Quiz.Count * 0.7 ? " — goed gedaan" : " — herlees de samenvatting en probeer opnieuw");
            _quizOptions.ItemsSource = null;
            _quizCheck.Content = "Opnieuw";
            return;
        }
        var q = p.Quiz[_quizIx];
        _quizCount.Text = $"Vraag {_quizIx + 1} van {p.Quiz.Count}  ·  score {_quizScore} / {_quizDone}";
        _quizQuestion.Text = q.Question;
        _quizOptions.ItemsSource = q.Options.Select((o, i) => $"{(char)('A' + i)}.  {o}").ToList();
        _quizOptions.SelectedIndex = -1;
        _quizOptions.IsEnabled = true;
        _quizChecked = false;
        _quizCheck.Content = "Controleer";
    }

    void QuizButton()
    {
        if (_practice is not { Quiz.Count: > 0 } p) return;
        if (_quizIx >= p.Quiz.Count)
        {
            ResetQuiz();
            ShowQuestion();
            return;
        }
        if (_quizChecked)
        {
            _quizIx++;
            ShowQuestion();
            return;
        }
        if (_quizOptions.SelectedIndex < 0)
        {
            _quizFeedback.Text = "Kies eerst een antwoord.";
            return;
        }
        var q = p.Quiz[_quizIx];
        var ok = _quizOptions.SelectedIndex == q.Answer;
        _quizDone++;
        if (ok) _quizScore++;
        _quizChecked = true;
        _quizOptions.IsEnabled = false;
        _quizFeedback.Foreground = ok ? OkFg : Rec;
        _quizFeedback.Text = (ok ? "✓ Juist! " : $"✗ Niet juist. Het juiste antwoord is {(char)('A' + q.Answer)}: {q.Options[q.Answer]}. ") + q.Explanation;
        _quizCheck.Content = _quizIx + 1 < p.Quiz.Count ? "Volgende vraag" : "Bekijk je score";
        _quizCount.Text = $"Vraag {_quizIx + 1} van {p.Quiz.Count}  ·  score {_quizScore} / {_quizDone}";
    }
}
