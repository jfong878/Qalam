// Saved Phrases / Phrasebook window: starred phrases with search, filters,
// tags and folders, edit and delete, JSON/CSV export and import, local examples
// in context (concordance and grammar cache), and spaced review flashcards
// that share the Study scheduler and study.json deck.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Qalam
{
    internal sealed class SavedPhrasesWindow : Window
    {
        private static SavedPhrasesWindow _instance;

        private readonly TextBox _search;
        private readonly TextBlock _searchPlaceholder;
        private readonly Button _filterButton;
        private readonly TextBlock _stats;
        private readonly TextBlock _status;
        private readonly StackPanel _list;
        private readonly ScrollViewer _listScroll;
        private readonly Button _reviewButton;
        private readonly Border _contextPanel;
        private readonly TextBlock _contextTitle;
        private readonly TextBlock _contextMeaning;
        private readonly TextBlock _contextGrammarTitle;
        private readonly TextBlock _contextGrammar;
        private readonly StackPanel _contextExamples;
        private readonly TextBlock _contextCredit;
        private readonly TextBlock _contextStatus;
        private readonly GrammarService _grammar;

        private readonly Border _reviewPanel;
        private readonly StackPanel _reviewBody;
        private readonly StackPanel _reviewEmptyPanel;
        private readonly TextBlock _reviewEmptyTitle;
        private readonly TextBlock _reviewEmptyBody;
        private readonly Button _reviewAllButton;
        private readonly TextBlock _reviewPair;
        private readonly TextBlock _reviewCounter;
        private readonly TextBlock _reviewFront;
        private readonly StackPanel _reviewBackBlock;
        private readonly TextBlock _reviewBack;
        private readonly TextBlock _reviewNote;
        private readonly TextBlock _reviewStatus;
        private readonly Button _revealButton;
        private readonly Button _deleteReviewButton;
        private readonly Button _clearReviewButton;
        private readonly StackPanel _gradeRow;

        private string _filterKey = "";
        private string _selectedId = "";
        private bool _reviewMode;
        private bool _reviewAll;
        private bool _reviewRevealed;
        private List<PhraseReviewItem> _reviewQueue;
        private int _reviewIndex;
        private PhraseReviewItem _reviewCurrent;
        private int _reviewedCount;

        public SavedPhrasesWindow()
        {
            Title = "Qalam \u2014 Saved Phrases";
            Width = 1040;
            Height = 720;
            MinWidth = 880;
            MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Ui.Window;
            FontFamily = new FontFamily("Segoe UI");
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            _grammar = new GrammarService();

            Border shell = new Border();
            shell.Background = Background;
            shell.Padding = new Thickness(26, 22, 26, 20);

            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            shell.Child = root;

            // Header
            Grid header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel heading = new StackPanel();
            heading.Children.Add(Ui.Label("SAVED PHRASES", 9.5, Ui.Gold, FontWeights.SemiBold));
            TextBlock title = Ui.Label("Phrasebook", 24, Ui.Bright, FontWeights.SemiBold);
            title.Margin = new Thickness(0, 2, 0, 0);
            heading.Children.Add(title);
            TextBlock subtitle = Ui.Label(
                "Starred phrases, local examples, and spaced review  \u00b7  saved on this PC",
                11, Ui.Muted, FontWeights.Normal);
            subtitle.TextWrapping = TextWrapping.Wrap;
            subtitle.Margin = new Thickness(0, 3, 12, 0);
            heading.Children.Add(subtitle);
            header.Children.Add(heading);

            _stats = Ui.Label("", 11, Ui.Gold, FontWeights.SemiBold);
            _stats.VerticalAlignment = VerticalAlignment.Center;
            _stats.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(_stats, 1);
            header.Children.Add(_stats);
            root.Children.Add(header);

            // Search and filter row
            Grid searchRow = new Grid();
            searchRow.Margin = new Thickness(0, 16, 0, 0);
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border searchBorder = new Border();
            searchBorder.Background = Ui.Input;
            searchBorder.BorderBrush = Ui.InputBorder;
            searchBorder.BorderThickness = new Thickness(1);
            searchBorder.CornerRadius = new CornerRadius(8);
            searchBorder.Padding = new Thickness(1);
            Grid searchHost = new Grid();
            _search = new TextBox();
            _search.Background = Brushes.Transparent;
            _search.Foreground = Ui.Bright;
            _search.CaretBrush = Ui.Gold;
            _search.BorderThickness = new Thickness(0);
            _search.FontSize = 12.5;
            _search.FontFamily = new FontFamily("Segoe UI");
            _search.Padding = new Thickness(10, 7, 10, 7);
            _search.ToolTip = "Search phrases, meanings, tags, folders, and notes";
            _search.TextChanged += delegate
            {
                UpdateSearchPlaceholder();
                Reload();
            };
            searchHost.Children.Add(_search);
            _searchPlaceholder = Ui.Label("Search phrases, meanings, tags, folders\u2026", 12.5, Ui.Faint, FontWeights.Normal);
            _searchPlaceholder.IsHitTestVisible = false;
            _searchPlaceholder.Margin = new Thickness(11, 0, 0, 0);
            _searchPlaceholder.VerticalAlignment = VerticalAlignment.Center;
            searchHost.Children.Add(_searchPlaceholder);
            searchBorder.Child = searchHost;
            Grid.SetColumn(searchBorder, 0);
            searchRow.Children.Add(searchBorder);

            _filterButton = Ui.SmallOutlineButton("Filter: All phrases  \u25be", delegate { OpenFilterMenu(); });
            _filterButton.FontSize = 11;
            _filterButton.Margin = new Thickness(10, 0, 0, 0);
            _filterButton.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_filterButton, 1);
            searchRow.Children.Add(_filterButton);
            Grid.SetRow(searchRow, 1);
            root.Children.Add(searchRow);

            // Actions
            WrapPanel actions = new WrapPanel();
            actions.Margin = new Thickness(0, 10, 0, 0);
            Button addButton = Ui.PrimaryButton("Add phrase", delegate { EditPhrase(null); });
            addButton.Margin = new Thickness(0, 0, 8, 6);
            actions.Children.Add(addButton);

            _reviewButton = Ui.SmallOutlineButton("Review (0 due)", delegate { ToggleReview(); });
            _reviewButton.Margin = new Thickness(0, 0, 8, 6);
            actions.Children.Add(_reviewButton);

            Button exportJson = Ui.SmallOutlineButton("Export JSON", delegate { Export(false); });
            exportJson.Margin = new Thickness(0, 0, 8, 6);
            actions.Children.Add(exportJson);

            Button exportCsv = Ui.SmallOutlineButton("Export CSV", delegate { Export(true); });
            exportCsv.Margin = new Thickness(0, 0, 8, 6);
            actions.Children.Add(exportCsv);

            Button import = Ui.SmallOutlineButton("Import", delegate { ImportFile(); });
            import.Margin = new Thickness(0, 0, 8, 6);
            actions.Children.Add(import);
            Grid.SetRow(actions, 2);
            root.Children.Add(actions);

            // Main content: list or review on the left, context on the right.
            Grid content = new Grid();
            content.Margin = new Thickness(0, 10, 0, 0);
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(372) });

            Grid left = new Grid();
            _listScroll = new ScrollViewer();
            _listScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _listScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _list = new StackPanel();
            _listScroll.Content = _list;
            left.Children.Add(_listScroll);

            _reviewPanel = new Border();
            _reviewPanel.Background = Ui.Panel;
            _reviewPanel.BorderBrush = Ui.Line;
            _reviewPanel.BorderThickness = new Thickness(1);
            _reviewPanel.CornerRadius = new CornerRadius(12);
            _reviewPanel.Padding = new Thickness(20, 16, 20, 18);
            _reviewPanel.Visibility = Visibility.Collapsed;
            Grid.SetColumn(_reviewPanel, 0);

            StackPanel reviewRoot = new StackPanel();
            _reviewBody = new StackPanel();
            Grid reviewMeta = new Grid();
            reviewMeta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            reviewMeta.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _reviewPair = Ui.Label("", 9.5, Ui.Gold, FontWeights.SemiBold);
            reviewMeta.Children.Add(_reviewPair);
            _reviewCounter = Ui.Label("", 10, Ui.Muted, FontWeights.SemiBold);
            Grid.SetColumn(_reviewCounter, 1);
            reviewMeta.Children.Add(_reviewCounter);
            _reviewBody.Children.Add(reviewMeta);

            _reviewFront = Ui.Label("", 22, Ui.Bright, FontWeights.Normal);
            _reviewFront.TextWrapping = TextWrapping.Wrap;
            _reviewFront.LineHeight = 32;
            _reviewFront.Margin = new Thickness(0, 14, 0, 0);
            ScrollViewer frontScroll = new ScrollViewer();
            frontScroll.MaxHeight = 180;
            frontScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            frontScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            frontScroll.Content = _reviewFront;
            _reviewBody.Children.Add(frontScroll);

            _reviewBackBlock = new StackPanel();
            _reviewBackBlock.Visibility = Visibility.Collapsed;
            TextBlock backLabel = Ui.Label("MEANING", 9.5, Ui.Gold, FontWeights.SemiBold);
            backLabel.Margin = new Thickness(0, 16, 0, 0);
            _reviewBackBlock.Children.Add(backLabel);
            _reviewBack = Ui.Label("", 18, Ui.Bright, FontWeights.Normal);
            _reviewBack.TextWrapping = TextWrapping.Wrap;
            _reviewBack.LineHeight = 27;
            _reviewBack.Margin = new Thickness(0, 6, 0, 0);
            ScrollViewer backScroll = new ScrollViewer();
            backScroll.MaxHeight = 150;
            backScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            backScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            backScroll.Content = _reviewBack;
            _reviewBackBlock.Children.Add(backScroll);
            _reviewNote = Ui.Label("", 10.5, Ui.Faint, FontWeights.Normal);
            _reviewNote.TextWrapping = TextWrapping.Wrap;
            _reviewNote.Margin = new Thickness(0, 8, 0, 0);
            _reviewNote.Visibility = Visibility.Collapsed;
            _reviewBackBlock.Children.Add(_reviewNote);
            _reviewBody.Children.Add(_reviewBackBlock);

            _reviewStatus = Ui.Label("Recall the meaning, then reveal.", 10.5, Ui.Faint, FontWeights.Normal);
            _reviewStatus.TextWrapping = TextWrapping.Wrap;
            _reviewStatus.Margin = new Thickness(0, 14, 0, 0);
            _reviewBody.Children.Add(_reviewStatus);

            _revealButton = Ui.PrimaryButton("Reveal meaning", delegate { RevealReview(); });
            _revealButton.MinWidth = 150;
            _revealButton.Margin = new Thickness(0, 0, 6, 0);

            StackPanel reviewActions = new StackPanel();
            reviewActions.Orientation = Orientation.Horizontal;
            reviewActions.Margin = new Thickness(0, 12, 0, 0);
            reviewActions.Children.Add(_revealButton);

            _deleteReviewButton = Ui.SmallOutlineButton("Delete card", delegate { DeleteReviewCurrent(); });
            _deleteReviewButton.Margin = new Thickness(0, 0, 6, 0);
            _deleteReviewButton.VerticalAlignment = VerticalAlignment.Center;
            _deleteReviewButton.ToolTip = "Delete this card from saved phrases or the study deck";
            reviewActions.Children.Add(_deleteReviewButton);

            _clearReviewButton = Ui.SmallOutlineButton("Delete all", delegate { DeleteAllReview(); });
            _clearReviewButton.VerticalAlignment = VerticalAlignment.Center;
            _clearReviewButton.ToolTip = "Delete every card in Review";
            reviewActions.Children.Add(_clearReviewButton);
            _reviewBody.Children.Add(reviewActions);

            _gradeRow = new StackPanel();
            _gradeRow.Orientation = Orientation.Horizontal;
            _gradeRow.Margin = new Thickness(0, 12, 0, 0);
            _gradeRow.Visibility = Visibility.Collapsed;
            Button again = Ui.SmallOutlineButton("Again (1)", delegate { GradeReview(StudyGrade.Again); });
            again.Margin = new Thickness(0, 0, 6, 0);
            _gradeRow.Children.Add(again);
            Button hard = Ui.SmallOutlineButton("Hard (2)", delegate { GradeReview(StudyGrade.Hard); });
            hard.Margin = new Thickness(0, 0, 6, 0);
            _gradeRow.Children.Add(hard);
            Button good = Ui.SmallOutlineButton("Good (3)", delegate { GradeReview(StudyGrade.Good); });
            good.Margin = new Thickness(0, 0, 6, 0);
            _gradeRow.Children.Add(good);
            Button easy = Ui.SmallOutlineButton("Easy (4)", delegate { GradeReview(StudyGrade.Easy); });
            _gradeRow.Children.Add(easy);
            _reviewBody.Children.Add(_gradeRow);
            reviewRoot.Children.Add(_reviewBody);

            _reviewEmptyPanel = new StackPanel();
            _reviewEmptyPanel.Visibility = Visibility.Collapsed;
            _reviewEmptyTitle = Ui.Label("Nothing to review yet", 18, Ui.Bright, FontWeights.SemiBold);
            _reviewEmptyPanel.Children.Add(_reviewEmptyTitle);
            _reviewEmptyBody = Ui.Label("", 11.5, Ui.Muted, FontWeights.Normal);
            _reviewEmptyBody.TextWrapping = TextWrapping.Wrap;
            _reviewEmptyBody.LineHeight = 19;
            _reviewEmptyBody.Margin = new Thickness(0, 8, 0, 0);
            _reviewEmptyPanel.Children.Add(_reviewEmptyBody);
            _reviewAllButton = Ui.SmallOutlineButton("Review all phrases", delegate
            {
                _reviewAll = true;
                StartReview(true);
            });
            _reviewAllButton.Margin = new Thickness(0, 14, 0, 0);
            _reviewAllButton.HorizontalAlignment = HorizontalAlignment.Left;
            _reviewEmptyPanel.Children.Add(_reviewAllButton);
            reviewRoot.Children.Add(_reviewEmptyPanel);

            _reviewPanel.Child = reviewRoot;
            left.Children.Add(_reviewPanel);
            Grid.SetColumn(left, 0);
            content.Children.Add(left);

            // Context panel
            _contextPanel = new Border();
            _contextPanel.Background = Ui.Panel;
            _contextPanel.BorderBrush = Ui.Line;
            _contextPanel.BorderThickness = new Thickness(1);
            _contextPanel.CornerRadius = new CornerRadius(12);
            _contextPanel.Padding = new Thickness(16, 14, 16, 16);
            _contextPanel.Margin = new Thickness(14, 0, 0, 0);
            Grid.SetColumn(_contextPanel, 1);

            ScrollViewer contextScroll = new ScrollViewer();
            contextScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            contextScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            StackPanel contextStack = new StackPanel();
            contextStack.Children.Add(Ui.Label("IN CONTEXT", 9.5, Ui.Gold, FontWeights.SemiBold));

            _contextTitle = Ui.Label("", 16, Ui.Bright, FontWeights.SemiBold);
            _contextTitle.TextWrapping = TextWrapping.Wrap;
            _contextTitle.LineHeight = 24;
            _contextTitle.Margin = new Thickness(0, 8, 0, 0);
            contextStack.Children.Add(_contextTitle);

            _contextMeaning = Ui.Label("", 12, Ui.Muted, FontWeights.Normal);
            _contextMeaning.TextWrapping = TextWrapping.Wrap;
            _contextMeaning.LineHeight = 19;
            _contextMeaning.Margin = new Thickness(0, 4, 0, 0);
            contextStack.Children.Add(_contextMeaning);

            _contextGrammarTitle = Ui.Label("GRAMMAR  \u00b7  LOCAL CACHE", 9.5, Ui.Gold, FontWeights.SemiBold);
            _contextGrammarTitle.Margin = new Thickness(0, 14, 0, 0);
            _contextGrammarTitle.Visibility = Visibility.Collapsed;
            contextStack.Children.Add(_contextGrammarTitle);

            _contextGrammar = Ui.Label("", 11, Ui.Bright, FontWeights.Normal);
            _contextGrammar.TextWrapping = TextWrapping.Wrap;
            _contextGrammar.LineHeight = 18;
            _contextGrammar.Margin = new Thickness(0, 5, 0, 0);
            _contextGrammar.Visibility = Visibility.Collapsed;
            contextStack.Children.Add(_contextGrammar);

            TextBlock examplesTitle = Ui.Label("LOCAL EXAMPLES", 9.5, Ui.Gold, FontWeights.SemiBold);
            examplesTitle.Margin = new Thickness(0, 16, 0, 0);
            contextStack.Children.Add(examplesTitle);

            _contextExamples = new StackPanel();
            _contextExamples.Margin = new Thickness(0, 2, 0, 0);
            contextStack.Children.Add(_contextExamples);

            _contextStatus = Ui.Label("", 10.5, Ui.Muted, FontWeights.Normal);
            _contextStatus.TextWrapping = TextWrapping.Wrap;
            _contextStatus.LineHeight = 17;
            _contextStatus.Margin = new Thickness(0, 6, 0, 0);
            contextStack.Children.Add(_contextStatus);

            _contextCredit = Ui.Label("Local phrasebook and concordance  \u00b7  offline", 8.5, Ui.Faint, FontWeights.Normal);
            _contextCredit.TextWrapping = TextWrapping.Wrap;
            _contextCredit.Margin = new Thickness(0, 10, 0, 0);
            contextStack.Children.Add(_contextCredit);

            contextScroll.Content = contextStack;
            _contextPanel.Child = contextScroll;
            content.Children.Add(_contextPanel);
            Grid.SetRow(content, 3);
            root.Children.Add(content);

            // Footer
            Grid footer = new Grid();
            footer.Margin = new Thickness(0, 10, 0, 0);
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _status = Ui.Label("", 10.5, Ui.Muted, FontWeights.Normal);
            _status.TextWrapping = TextWrapping.Wrap;
            _status.VerticalAlignment = VerticalAlignment.Center;
            footer.Children.Add(_status);
            TextBlock hint = Ui.Label("Space reveal  \u00b7  1\u20134 grade in review  \u00b7  Esc closes review", 10, Ui.Faint, FontWeights.Normal);
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(hint, 1);
            footer.Children.Add(hint);
            Grid.SetRow(footer, 4);
            root.Children.Add(footer);

            Content = shell;

            PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (!_reviewMode) return;
                if (Keyboard.FocusedElement is TextBox) return;
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    ToggleReview();
                    return;
                }
                if (!_reviewRevealed && (e.Key == Key.Space || e.Key == Key.Enter))
                {
                    e.Handled = true;
                    RevealReview();
                    return;
                }
                StudyGrade grade;
                if (!_reviewRevealed || !TryGradeKey(e.Key, out grade)) return;
                e.Handled = true;
                GradeReview(grade);
            };

            PhraseStore.Changed += OnPhrasesChanged;
            Closed += delegate
            {
                PhraseStore.Changed -= OnPhrasesChanged;
            };
            UpdateSearchPlaceholder();
        }

        public static void ShowWindow()
        {
            if (_instance == null)
            {
                _instance = new SavedPhrasesWindow();
                _instance.Closed += delegate { _instance = null; };
            }
            if (!_instance.IsVisible) _instance.Show();
            _instance.Reload();
            _instance.Activate();
        }

        private void OnPhrasesChanged(object sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(delegate { OnPhrasesChanged(sender, e); }));
                return;
            }
            if (!IsVisible) return;
            Reload();
        }

        private void Reload()
        {
            if (_list == null) return;
            List<SavedPhrase> all = PhraseStore.All();
            string query = _search == null ? "" : (_search.Text ?? "");
            List<SavedPhrase> visible = new List<SavedPhrase>();
            foreach (SavedPhrase phrase in all)
            {
                if (!MatchesFilter(phrase)) continue;
                if (!PhraseText.Matches(phrase, query)) continue;
                visible.Add(phrase);
            }

            UpdateFilterButton();
            _list.Children.Clear();
            if (all.Count == 0)
            {
                _list.Children.Add(EmptyCard("No saved phrases yet",
                    "Star a phrase from a lookup result, an example line, history, or an entry. Use the star button wherever a phrase appears, or add one here."));
            }
            else if (visible.Count == 0)
            {
                _list.Children.Add(EmptyCard("No matching phrases",
                    "Try a different search word or clear the filter."));
            }
            else
            {
                SavedPhrase selected = null;
                foreach (SavedPhrase phrase in visible)
                {
                    if (string.Equals(phrase.Id, _selectedId, StringComparison.Ordinal)) { selected = phrase; break; }
                }
                if (selected == null)
                {
                    selected = visible[0];
                    _selectedId = selected.Id;
                }
                foreach (SavedPhrase phrase in visible)
                    _list.Children.Add(BuildCard(phrase, phrase == selected));
                ShowContext(selected);
            }
            if (visible.Count == 0) ShowContext(null);

            StudyStats stats = PhraseStore.Stats();
            int due = PhraseReview.Queue(false).Count;
            _stats.Text = stats.Total + " saved  \u00b7  " + due + " due";
            if (!_reviewMode) _reviewButton.Content = "Review (" + due + " due)";
        }

        private Border EmptyCard(string title, string body)
        {
            Border card = new Border();
            card.Background = Ui.Panel;
            card.BorderBrush = Ui.Line;
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(12);
            card.Padding = new Thickness(20, 18, 20, 20);
            StackPanel stack = new StackPanel();
            stack.Children.Add(Ui.Label(title, 17, Ui.Bright, FontWeights.SemiBold));
            TextBlock text = Ui.Label(body, 11.5, Ui.Muted, FontWeights.Normal);
            text.TextWrapping = TextWrapping.Wrap;
            text.LineHeight = 19;
            text.Margin = new Thickness(0, 8, 0, 0);
            stack.Children.Add(text);
            card.Child = stack;
            return card;
        }

        private Border BuildCard(SavedPhrase phrase, bool selected)
        {
            SavedPhrase captured = phrase;
            Border card = new Border();
            card.Background = selected ? Ui.SelectedRow : Ui.Panel;
            card.BorderBrush = selected ? Ui.Gold : Ui.Line;
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(10);
            card.Padding = new Thickness(14, 11, 14, 12);
            card.Margin = new Thickness(0, 0, 0, 9);

            StackPanel stack = new StackPanel();
            Grid top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel texts = new StackPanel();
            TextBlock source = Ui.Label(phrase.Source ?? "", 16, Ui.Bright, FontWeights.Normal);
            source.TextWrapping = TextWrapping.Wrap;
            source.LineHeight = 24;
            ApplyDirection(source, phrase.Source);
            texts.Children.Add(source);

            if (!string.IsNullOrEmpty(phrase.Translation))
            {
                TextBlock translation = Ui.Label(phrase.Translation, 12.5, Ui.Muted, FontWeights.Normal);
                translation.TextWrapping = TextWrapping.Wrap;
                translation.LineHeight = 19;
                translation.Margin = new Thickness(0, 3, 0, 0);
                ApplyDirection(translation, phrase.Translation);
                texts.Children.Add(translation);
            }
            Grid.SetColumn(texts, 0);
            top.Children.Add(texts);

            Button unstar = Ui.IconButton("\u2605", delegate
            {
                PhraseStore.Remove(captured.Id);
                _selectedId = "";
                _status.Text = "Removed from saved phrases.";
                _status.Foreground = Ui.Muted;
            });
            unstar.Foreground = Ui.Gold;
            unstar.FontSize = 14;
            unstar.VerticalAlignment = VerticalAlignment.Top;
            unstar.Margin = new Thickness(8, 0, 0, 0);
            unstar.ToolTip = "Remove from saved phrases";
            Grid.SetColumn(unstar, 1);
            top.Children.Add(unstar);
            stack.Children.Add(top);

            if (!string.IsNullOrEmpty(phrase.Note))
            {
                TextBlock note = Ui.Label(phrase.Note, 10.5, Ui.Muted, FontWeights.Normal);
                note.TextWrapping = TextWrapping.Wrap;
                note.FontStyle = FontStyles.Italic;
                note.Margin = new Thickness(0, 5, 0, 0);
                ApplyDirection(note, phrase.Note);
                stack.Children.Add(note);
            }

            TextBlock meta = Ui.Label(BuildMeta(phrase), 9.5, Ui.Faint, FontWeights.Normal);
            meta.TextWrapping = TextWrapping.Wrap;
            meta.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(meta);

            StackPanel actions = new StackPanel();
            actions.Orientation = Orientation.Horizontal;
            actions.Margin = new Thickness(0, 8, 0, 0);
            Button context = Ui.SmallOutlineButton("Examples", delegate
            {
                _selectedId = captured.Id;
                Reload();
            });
            context.Margin = new Thickness(0, 0, 6, 0);
            context.ToolTip = "Show local example sentences for this phrase";
            actions.Children.Add(context);

            Button edit = Ui.SmallOutlineButton("Edit", delegate { EditPhrase(captured); });
            edit.Margin = new Thickness(0, 0, 6, 0);
            actions.Children.Add(edit);

            Button study = Ui.SmallOutlineButton("Study", delegate { AddToStudy(captured); });
            study.Margin = new Thickness(0, 0, 6, 0);
            study.ToolTip = "Add this pair to the Study deck";
            actions.Children.Add(study);

            Button delete = Ui.SmallOutlineButton("Delete", delegate
            {
                PhraseStore.Remove(captured.Id);
                _selectedId = "";
                _status.Text = "Deleted phrase.";
                _status.Foreground = Ui.Muted;
            });
            delete.ToolTip = "Delete from saved phrases";
            actions.Children.Add(delete);
            stack.Children.Add(actions);

            card.Child = stack;
            return card;
        }

        private static string BuildMeta(SavedPhrase phrase)
        {
            List<string> parts = new List<string>();
            if (!string.IsNullOrEmpty(phrase.Origin)) parts.Add(phrase.Origin);
            if (!string.IsNullOrEmpty(phrase.Detected) || !string.IsNullOrEmpty(phrase.Target))
                parts.Add(PhraseText.LanguagePair(phrase.Detected, phrase.Target));
            if (phrase.Added != default(DateTime)) parts.Add("Starred " + PhraseText.DateLabel(phrase.Added));
            if (!string.IsNullOrEmpty(phrase.Folder)) parts.Add("Folder: " + phrase.Folder);
            if (phrase.Tags != null && phrase.Tags.Count > 0)
                parts.Add("Tags: " + string.Join(", ", phrase.Tags.ToArray()));
            return string.Join("  \u00b7  ", parts.ToArray());
        }

        private bool MatchesFilter(SavedPhrase phrase)
        {
            if (string.IsNullOrEmpty(_filterKey)) return true;
            if (_filterKey == "due")
            {
                if (string.IsNullOrEmpty(phrase.Translation)) return false;
                DateTime due = phrase.Due == default(DateTime) ? DateTime.Now : phrase.Due;
                return due <= DateTime.Now;
            }
            if (_filterKey.StartsWith("tag:", StringComparison.Ordinal))
            {
                string tag = _filterKey.Substring(4);
                if (phrase.Tags == null) return false;
                foreach (string item in phrase.Tags)
                    if (string.Equals(item, tag, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            if (_filterKey.StartsWith("folder:", StringComparison.Ordinal))
            {
                string folder = _filterKey.Substring(7);
                return string.Equals(phrase.Folder ?? "", folder, StringComparison.OrdinalIgnoreCase);
            }
            return true;
        }

        private void UpdateFilterButton()
        {
            string label = "All phrases";
            if (_filterKey == "due") label = "Due for review";
            else if (_filterKey.StartsWith("tag:", StringComparison.Ordinal)) label = "Tag: " + _filterKey.Substring(4);
            else if (_filterKey.StartsWith("folder:", StringComparison.Ordinal)) label = "Folder: " + _filterKey.Substring(7);
            _filterButton.Content = "Filter: " + label + "  \u25be";
        }

        private void OpenFilterMenu()
        {
            ContextMenu menu = new ContextMenu();
            menu.Background = Ui.Menu;
            menu.Foreground = Ui.Bright;
            menu.BorderBrush = Ui.InputBorder;
            AddFilterItem(menu, "All phrases", "");
            AddFilterItem(menu, "Due for review", "due");
            List<string> tags = PhraseStore.AllTags();
            if (tags.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (string tag in tags)
                    AddFilterItem(menu, "Tag: " + tag, "tag:" + tag);
            }
            List<string> folders = PhraseStore.AllFolders();
            if (folders.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (string folder in folders)
                    AddFilterItem(menu, "Folder: " + folder, "folder:" + folder);
            }
            menu.PlacementTarget = _filterButton;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void AddFilterItem(ContextMenu menu, string label, string key)
        {
            MenuItem item = new MenuItem();
            item.Header = label;
            item.IsCheckable = true;
            item.IsChecked = string.Equals(_filterKey, key, StringComparison.Ordinal);
            item.Click += delegate
            {
                _filterKey = key;
                Reload();
            };
            menu.Items.Add(item);
        }

        private void UpdateSearchPlaceholder()
        {
            if (_searchPlaceholder == null) return;
            _searchPlaceholder.Visibility = string.IsNullOrEmpty(_search.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void EditPhrase(SavedPhrase phrase)
        {
            PhraseEditWindow dialog = new PhraseEditWindow(phrase);
            dialog.Owner = this;
            bool? saved = dialog.ShowDialog();
            if (saved == true)
            {
                if (dialog.SavedPhrase != null) _selectedId = dialog.SavedPhrase.Id;
                _status.Text = phrase == null ? "Phrase added." : "Phrase updated.";
                _status.Foreground = Ui.Muted;
                Reload();
            }
        }

        private void AddToStudy(SavedPhrase phrase)
        {
            if (phrase == null) return;
            if (string.IsNullOrEmpty(phrase.Translation))
            {
                _status.Text = "Add a meaning first to study this phrase.";
                _status.Foreground = Ui.WarnBrush;
                return;
            }
            HistoryEntry entry = new HistoryEntry();
            entry.Source = phrase.Source;
            entry.Translation = phrase.Translation;
            entry.Detected = phrase.Detected;
            entry.Target = phrase.Target;
            entry.Time = DateTime.Now;
            int added = StudyStore.Add(entry);
            _status.Text = added > 0 ? "Added to the study deck." : "Already in the study deck.";
            _status.Foreground = Ui.Muted;
        }

        private void Export(bool csv)
        {
            SaveFileDialog dialog = new SaveFileDialog();
            dialog.Title = csv ? "Export saved phrases as CSV" : "Export saved phrases as JSON";
            dialog.FileName = csv ? "qalam-phrases.csv" : "qalam-phrases.json";
            dialog.Filter = csv ? "CSV file (*.csv)|*.csv|All files (*.*)|*.*" : "JSON file (*.json)|*.json|All files (*.*)|*.*";
            dialog.AddExtension = true;
            if (dialog.ShowDialog(this) != true) return;
            bool ok = PhraseStore.ExportFile(dialog.FileName, csv);
            if (ok)
            {
                _status.Text = "Exported " + PhraseStore.Load().Count + " phrases to " + System.IO.Path.GetFileName(dialog.FileName) + ".";
                _status.Foreground = Ui.Muted;
            }
            else
            {
                _status.Text = "Could not export the file.";
                _status.Foreground = Ui.ErrorBrush;
            }
        }

        private void ImportFile()
        {
            OpenFileDialog dialog = new OpenFileDialog();
            dialog.Title = "Import saved phrases";
            dialog.Filter = "Phrase files (*.json;*.csv)|*.json;*.csv|JSON (*.json)|*.json|CSV (*.csv)|*.csv|All files (*.*)|*.*";
            if (dialog.ShowDialog(this) != true) return;
            PhraseImportResult result = PhraseStore.ImportFile(dialog.FileName);
            if (!string.IsNullOrEmpty(result.Error))
            {
                _status.Text = "Import failed: " + result.Error;
                _status.Foreground = Ui.ErrorBrush;
                return;
            }
            string message = "Imported " + result.Added + " phrase" + (result.Added == 1 ? "" : "s");
            if (result.Updated > 0) message += "  \u00b7  updated " + result.Updated;
            if (result.Skipped > 0) message += "  \u00b7  skipped " + result.Skipped + " duplicate" + (result.Skipped == 1 ? "" : "s");
            message += ".";
            _status.Text = message;
            _status.Foreground = Ui.Muted;
            Reload();
        }

        private void ShowContext(SavedPhrase phrase)
        {
            _contextExamples.Children.Clear();
            if (phrase == null)
            {
                _contextTitle.Text = "No phrase selected";
                _contextTitle.FlowDirection = FlowDirection.LeftToRight;
                _contextTitle.TextAlignment = TextAlignment.Left;
                _contextMeaning.Text = "Select or star a phrase to see its meaning and local examples.";
                _contextMeaning.FlowDirection = FlowDirection.LeftToRight;
                _contextMeaning.TextAlignment = TextAlignment.Left;
                _contextGrammarTitle.Visibility = Visibility.Collapsed;
                _contextGrammar.Visibility = Visibility.Collapsed;
                _contextStatus.Text = "";
                return;
            }

            SavedPhrase captured = phrase;
            _contextTitle.Text = phrase.Source ?? "";
            ApplyDirection(_contextTitle, phrase.Source);
            bool hasMeaning = !string.IsNullOrEmpty(phrase.Translation);
            _contextMeaning.Text = hasMeaning ? phrase.Translation : "No meaning saved yet. Use Edit to add one.";
            ApplyDirection(_contextMeaning, phrase.Translation);

            GrammarInfo grammar = null;
            if (IsSingleWord(phrase.Source))
            {
                try { grammar = _grammar.LookupCached(phrase.Source); }
                catch (Exception ex) { Logger.Write("phrases grammar: " + ex.Message); }
            }
            if (grammar != null && grammar.HasContent)
            {
                _contextGrammarTitle.Visibility = Visibility.Visible;
                _contextGrammar.Text = GrammarText.Summary(grammar);
                _contextGrammar.FlowDirection = FlowDirection.LeftToRight;
                _contextGrammar.TextAlignment = TextAlignment.Left;
                _contextGrammar.Visibility = Visibility.Visible;
            }
            else
            {
                _contextGrammarTitle.Visibility = Visibility.Collapsed;
                _contextGrammar.Visibility = Visibility.Collapsed;
            }

            List<ExamplePair> examples = PhraseStore.LocalExamples(phrase, 6);
            if (examples.Count == 0)
            {
                _contextStatus.Text = "No local examples found for this phrase yet. Examples come from the local phrasebook and concordance packs on this PC.";
            }
            else
            {
                _contextStatus.Text = "";
                foreach (ExamplePair pair in examples)
                {
                    ExamplePair capturedPair = pair;
                    Border item = new Border();
                    item.BorderBrush = Ui.Line;
                    item.BorderThickness = new Thickness(0, 0, 0, 1);
                    item.Padding = new Thickness(0, 7, 0, 9);
                    Grid row = new Grid();
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    StackPanel texts = new StackPanel();
                    TextBlock source = Ui.Label(pair.Source ?? "", 10.5, Ui.Muted, FontWeights.Normal);
                    source.TextWrapping = TextWrapping.Wrap;
                    source.LineHeight = 16;
                    ApplyDirection(source, pair.Source);
                    texts.Children.Add(source);
                    TextBlock target = Ui.Label(pair.Target ?? "", 13, Ui.Bright, FontWeights.Normal);
                    target.TextWrapping = TextWrapping.Wrap;
                    target.LineHeight = 19;
                    target.Margin = new Thickness(0, 2, 0, 0);
                    ApplyDirection(target, pair.Target);
                    texts.Children.Add(target);
                    Grid.SetColumn(texts, 0);
                    row.Children.Add(texts);

                    Button star = null;
                    star = Ui.SmallOutlineButton(PhraseStore.IsSaved(pair.Source) ? "\u2605" : "\u2606",
                        delegate
                        {
                            SavedPhrase saved;
                            bool now = PhraseStore.Toggle(capturedPair.Source, capturedPair.Target,
                                captured.Detected, captured.Target, ExampleOrigin(capturedPair), out saved);
                            star.Content = now ? "\u2605" : "\u2606";
                        });
                    star.Margin = new Thickness(8, 0, 0, 0);
                    star.VerticalAlignment = VerticalAlignment.Top;
                    star.ToolTip = "Save this example to Saved Phrases";
                    Grid.SetColumn(star, 1);
                    row.Children.Add(star);
                    item.Child = row;
                    _contextExamples.Children.Add(item);
                }
            }
        }

        private static string ExampleOrigin(ExamplePair pair)
        {
            if (pair == null) return "Example";
            if (pair.FromConcordance)
                return "Concordance \u00b7 " + (string.IsNullOrEmpty(pair.Origin) ? "Open corpus" : pair.Origin);
            if (pair.FromPhrasebook) return "Phrasebook example";
            return "Example";
        }

        private static void ApplyDirection(TextBlock block, string text)
        {
            if (block == null) return;
            bool rtl = ArabicText.ContainsArabic(text);
            block.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            block.TextAlignment = rtl ? TextAlignment.Right : TextAlignment.Left;
            block.FontFamily = ChineseText.ContainsHan(text)
                ? new FontFamily("Microsoft YaHei, Segoe UI")
                : new FontFamily("Segoe UI");
        }

        private static bool IsSingleWord(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length < 2 || text.Length > 40) return false;
            bool hasLetter = false;
            foreach (char c in text)
            {
                if (char.IsLetter(c)) { hasLetter = true; continue; }
                if (c == '-' || c == '\'' || c == '\u2019' || ArabicText.IsMark(c)) continue;
                return false;
            }
            return hasLetter;
        }

        private void ToggleReview()
        {
            if (_reviewMode)
            {
                SetReviewMode(false);
                return;
            }
            _reviewAll = false;
            SetReviewMode(true);
            StartReview(false);
        }

        private void SetReviewMode(bool on)
        {
            _reviewMode = on;
            _listScroll.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            _reviewPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on)
            {
                _reviewButton.Content = "Back to list";
            }
            else
            {
                int due = PhraseReview.Queue(false).Count;
                _reviewButton.Content = "Review (" + due + " due)";
                Reload();
            }
        }

        private void StartReview(bool includeNotDue)
        {
            _reviewQueue = PhraseReview.Queue(includeNotDue);
            _reviewIndex = 0;
            _reviewedCount = 0;
            ShowReviewNext();
        }

        private void ShowReviewNext()
        {
            if (_reviewQueue == null || _reviewIndex >= _reviewQueue.Count)
            {
                ShowReviewEmpty();
                return;
            }
            _reviewCurrent = _reviewQueue[_reviewIndex];
            _reviewRevealed = false;
            _reviewBody.Visibility = Visibility.Visible;
            _reviewEmptyPanel.Visibility = Visibility.Collapsed;
            _reviewFront.Text = _reviewCurrent.Source ?? "";
            ApplyDirection(_reviewFront, _reviewFront.Text);
            _reviewBack.Text = _reviewCurrent.Translation ?? "";
            ApplyDirection(_reviewBack, _reviewBack.Text);

            string note = "";
            if (_reviewCurrent.Phrase != null)
            {
                if (!string.IsNullOrEmpty(_reviewCurrent.Phrase.Note)) note = _reviewCurrent.Phrase.Note;
                else if (_reviewCurrent.Phrase.Tags != null && _reviewCurrent.Phrase.Tags.Count > 0)
                    note = "Tags: " + string.Join(", ", _reviewCurrent.Phrase.Tags.ToArray());
            }
            _reviewNote.Text = note;
            _reviewNote.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
            ApplyDirection(_reviewNote, note);

            string pair = "";
            if (!string.IsNullOrEmpty(_reviewCurrent.Detected) || !string.IsNullOrEmpty(_reviewCurrent.Target))
                pair = "  \u00b7  " + PhraseText.LanguagePair(_reviewCurrent.Detected, _reviewCurrent.Target);
            _reviewPair.Text = (_reviewCurrent.FromSaved ? "SAVED PHRASE" : "STUDY DECK") + pair;
            _reviewCounter.Text = (_reviewIndex + 1) + " / " + _reviewQueue.Count;
            _reviewBackBlock.Visibility = Visibility.Collapsed;
            _gradeRow.Visibility = Visibility.Collapsed;
            _revealButton.Visibility = Visibility.Visible;
            _reviewStatus.Text = "Recall the meaning, then reveal.";
            _reviewStatus.Foreground = Ui.Faint;
        }

        private void ShowReviewEmpty()
        {
            _reviewCurrent = null;
            _reviewRevealed = false;
            _reviewBody.Visibility = Visibility.Collapsed;
            _reviewEmptyPanel.Visibility = Visibility.Visible;
            StudyStats stats = PhraseStore.Stats();
            _stats.Text = stats.Total + " saved  \u00b7  " + PhraseReview.Queue(false).Count + " due";

            if (_reviewedCount > 0 && _reviewQueue != null && _reviewIndex >= _reviewQueue.Count)
            {
                _reviewEmptyTitle.Text = "Session complete";
                _reviewEmptyBody.Text = "You reviewed " + _reviewedCount + " card" + (_reviewedCount == 1 ? "" : "s") + ".";
            }
            else if (StudyReviewTotal() == 0)
            {
                _reviewEmptyTitle.Text = "Nothing to review yet";
                _reviewEmptyBody.Text = "Star a phrase with a meaning, or save a translation to Study. Cards with a meaning appear here as flashcards.";
            }
            else
            {
                _reviewEmptyTitle.Text = "No cards due";
                StudyStats combined = StudyStore.Stats();
                string next = combined.NextDue.HasValue ? " Next card " + combined.NextDue.Value.ToString("MMM d 'at' HH:mm") + "." : "";
                _reviewEmptyBody.Text = "Everything is scheduled for later." + next;
            }
            int allCount = PhraseReview.Queue(true).Count;
            _reviewAllButton.Visibility = !_reviewAll && allCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private int StudyReviewTotal()
        {
            return PhraseReview.Queue(true).Count;
        }

        private void RevealReview()
        {
            if (_reviewCurrent == null || _reviewRevealed) return;
            _reviewRevealed = true;
            _reviewBack.Text = string.IsNullOrEmpty(_reviewCurrent.Translation) ? "No meaning saved." : _reviewCurrent.Translation;
            ApplyDirection(_reviewBack, _reviewBack.Text);
            _reviewBackBlock.Visibility = Visibility.Visible;
            _gradeRow.Visibility = Visibility.Visible;
            _revealButton.Visibility = Visibility.Collapsed;
            _reviewStatus.Text = "How well did you recall it?  1 Again  \u00b7  2 Hard  \u00b7  3 Good  \u00b7  4 Easy";
            _reviewStatus.Foreground = Ui.Muted;
        }

        private void GradeReview(StudyGrade grade)
        {
            if (!_reviewRevealed || _reviewCurrent == null) return;
            if (_reviewCurrent.Phrase != null) PhraseStore.Grade(_reviewCurrent.Phrase, grade);
            else StudyStore.Grade(_reviewCurrent.Card, grade);
            _reviewedCount++;
            _reviewIndex++;
            ShowReviewNext();
            UpdateStatsOnly();
        }

        private void DeleteReviewCurrent()
        {
            if (_reviewCurrent == null) return;
            string message;
            if (_reviewCurrent.Phrase != null)
            {
                SavedPhrase phrase = _reviewCurrent.Phrase;
                PhraseStore.Remove(phrase.Id);
                // A matching study.json card would otherwise come back to Review.
                StudyStore.RemoveBySource(phrase.Source);
                message = "Deleted phrase from saved phrases.";
            }
            else
            {
                StudyCard card = _reviewCurrent.Card;
                bool removed = StudyStore.Remove(card.Source, card.Target);
                message = removed ? "Deleted card from the study deck." : "Card was already removed.";
            }
            _status.Text = message;
            _status.Foreground = Ui.Muted;
            if (_reviewQueue != null && _reviewIndex >= 0 && _reviewIndex < _reviewQueue.Count)
                _reviewQueue.RemoveAt(_reviewIndex);
            else
                _reviewIndex++;
            ShowReviewNext();
            UpdateStatsOnly();
        }

        private void DeleteAllReview()
        {
            List<PhraseReviewItem> all = PhraseReview.Queue(true);
            if (all.Count == 0) return;
            string message = "Delete all " + all.Count + " card" + (all.Count == 1 ? "" : "s") + " in Review?\n\n"
                + "This removes every saved phrase with a meaning and every card in the study deck. It cannot be undone.";
            MessageBoxResult answer = MessageBox.Show(this, message, "Delete all review cards",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
            int removed = DeleteAllReviewCore();
            _status.Text = "Deleted " + removed + " review card" + (removed == 1 ? "" : "s") + ".";
            _status.Foreground = Ui.Muted;
        }

        internal int DeleteAllReviewCore()
        {
            int cards = PhraseReview.Queue(true).Count;
            PhraseStore.RemoveReviewPhrases();
            StudyStore.Clear();
            _reviewQueue = new List<PhraseReviewItem>();
            _reviewIndex = 0;
            _reviewedCount = 0;
            _reviewAll = false;
            ShowReviewNext();
            if (cards > 0)
            {
                _reviewEmptyTitle.Text = "Review cleared";
                _reviewEmptyBody.Text = "Deleted " + cards + " card" + (cards == 1 ? "" : "s")
                    + ". Star a phrase with a meaning, or add a translation to Study, to start again.";
                _reviewAllButton.Visibility = Visibility.Collapsed;
            }
            UpdateStatsOnly();
            return cards;
        }

        internal string CurrentReviewSource
        {
            get { return _reviewCurrent == null ? "" : (_reviewCurrent.Source ?? ""); }
        }

        internal void DeleteReviewCurrentForTest()
        {
            DeleteReviewCurrent();
        }

        private void UpdateStatsOnly()
        {
            StudyStats stats = PhraseStore.Stats();
            int due = PhraseReview.Queue(false).Count;
            _stats.Text = stats.Total + " saved  \u00b7  " + due + " due";
            if (!_reviewMode) _reviewButton.Content = "Review (" + due + " due)";
        }

        private static bool TryGradeKey(Key key, out StudyGrade grade)
        {
            grade = StudyGrade.Good;
            if (key == Key.D1 || key == Key.NumPad1) { grade = StudyGrade.Again; return true; }
            if (key == Key.D2 || key == Key.NumPad2) { grade = StudyGrade.Hard; return true; }
            if (key == Key.D3 || key == Key.NumPad3) { grade = StudyGrade.Good; return true; }
            if (key == Key.D4 || key == Key.NumPad4) { grade = StudyGrade.Easy; return true; }
            return false;
        }

        public void PrepareForRender()
        {
            Width = 1040;
            Height = 720;
            _filterKey = "";
            if (_search != null) _search.Text = "";
            Reload();
        }

        public void PrepareReviewForRender()
        {
            Width = 1040;
            Height = 720;
            _filterKey = "";
            if (_search != null) _search.Text = "";
            Reload();
            SetReviewMode(true);
            StartReview(false);
            if (_reviewCurrent != null) RevealReview();
        }

        public void RenderToPng(string path)
        {
            FrameworkElement root = Content as FrameworkElement;
            if (root == null) return;
            root.Measure(new Size(1040, 720));
            root.Arrange(new Rect(0, 0, 1040, 720));
            root.UpdateLayout();
            RenderTargetBitmap bitmap = new RenderTargetBitmap(1040, 720, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(path)) encoder.Save(stream);
        }
    }

    internal sealed class PhraseEditWindow : Window
    {
        private readonly SavedPhrase _editing;
        private readonly TextBox _source;
        private readonly TextBox _translation;
        private readonly TextBox _tags;
        private readonly TextBox _folder;
        private readonly TextBox _note;
        private readonly TextBlock _status;

        public SavedPhrase SavedPhrase;

        public PhraseEditWindow(SavedPhrase phrase)
        {
            _editing = phrase;
            Title = phrase == null ? "Qalam \u2014 Add phrase" : "Qalam \u2014 Edit phrase";
            Width = 560;
            Height = 560;
            MinWidth = 480;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Ui.Window;
            FontFamily = new FontFamily("Segoe UI");
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;

            Border shell = new Border();
            shell.Background = Background;
            shell.Padding = new Thickness(24, 20, 24, 20);

            StackPanel root = new StackPanel();
            root.Children.Add(Ui.Label("SAVED PHRASE", 9.5, Ui.Gold, FontWeights.SemiBold));
            TextBlock title = Ui.Label(phrase == null ? "Add a phrase" : "Edit phrase", 20, Ui.Bright, FontWeights.SemiBold);
            title.Margin = new Thickness(0, 3, 0, 0);
            root.Children.Add(title);

            root.Children.Add(FieldLabel("PHRASE", 14));
            _source = MakeBox(true, 60, 130);
            _source.Text = phrase == null ? "" : (phrase.Source ?? "");
            _source.TextChanged += delegate { ApplyDirection(_source, _source.Text); };
            root.Children.Add(_source);
            ApplyDirection(_source, _source.Text);

            root.Children.Add(FieldLabel("MEANING OR TRANSLATION", 12));
            _translation = MakeBox(true, 54, 120);
            _translation.Text = phrase == null ? "" : (phrase.Translation ?? "");
            _translation.TextChanged += delegate { ApplyDirection(_translation, _translation.Text); };
            root.Children.Add(_translation);
            ApplyDirection(_translation, _translation.Text);

            root.Children.Add(FieldLabel("TAGS", 12));
            _tags = MakeBox(false, 34, 34);
            _tags.AcceptsReturn = false;
            _tags.TextWrapping = TextWrapping.NoWrap;
            _tags.ToolTip = "Separate tags with commas";
            _tags.Text = phrase == null || phrase.Tags == null ? "" : string.Join(", ", phrase.Tags.ToArray());
            root.Children.Add(_tags);

            root.Children.Add(FieldLabel("FOLDER", 12));
            _folder = MakeBox(false, 34, 34);
            _folder.AcceptsReturn = false;
            _folder.TextWrapping = TextWrapping.NoWrap;
            _folder.Text = phrase == null ? "" : (phrase.Folder ?? "");
            root.Children.Add(_folder);

            root.Children.Add(FieldLabel("NOTE", 12));
            _note = MakeBox(true, 48, 90);
            _note.Text = phrase == null ? "" : (phrase.Note ?? "");
            _note.TextChanged += delegate { ApplyDirection(_note, _note.Text); };
            root.Children.Add(_note);
            ApplyDirection(_note, _note.Text);

            _status = Ui.Label("", 10.5, Ui.ErrorBrush, FontWeights.Normal);
            _status.TextWrapping = TextWrapping.Wrap;
            _status.Margin = new Thickness(0, 10, 0, 0);
            root.Children.Add(_status);

            StackPanel buttons = new StackPanel();
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Margin = new Thickness(0, 12, 0, 0);
            Button cancel = Ui.SmallOutlineButton("Cancel", delegate { Close(); });
            cancel.Margin = new Thickness(0, 0, 8, 0);
            buttons.Children.Add(cancel);
            Button save = Ui.PrimaryButton("Save phrase", delegate { Save(); });
            save.MinWidth = 108;
            buttons.Children.Add(save);
            root.Children.Add(buttons);

            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            scroll.Content = root;
            shell.Child = scroll;
            Content = shell;

            PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Close();
                }
                else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    e.Handled = true;
                    Save();
                }
            };
            Loaded += delegate { _source.Focus(); };
        }

        private static TextBlock FieldLabel(string text, double topMargin)
        {
            TextBlock label = Ui.Label(text, 9.5, Ui.Gold, FontWeights.SemiBold);
            label.Margin = new Thickness(0, topMargin, 0, 5);
            return label;
        }

        private static TextBox MakeBox(bool multiline, double minHeight, double maxHeight)
        {
            TextBox box = new TextBox();
            box.Background = Ui.Input;
            box.Foreground = Ui.Bright;
            box.CaretBrush = Ui.Gold;
            box.SelectionBrush = Ui.Selection;
            box.BorderBrush = Ui.InputBorder;
            box.BorderThickness = new Thickness(1);
            box.FontSize = 13;
            box.FontFamily = new FontFamily("Segoe UI");
            box.Padding = new Thickness(10, 8, 10, 8);
            box.AcceptsReturn = multiline;
            box.TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
            box.VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            box.MinHeight = minHeight;
            box.MaxHeight = maxHeight;
            box.VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center;
            return box;
        }

        private static void ApplyDirection(TextBox box, string text)
        {
            if (box == null) return;
            bool rtl = ArabicText.ContainsArabic(text);
            box.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            box.TextAlignment = rtl ? TextAlignment.Right : TextAlignment.Left;
        }

        private static List<string> SplitTags(string value)
        {
            List<string> tags = new List<string>();
            if (string.IsNullOrWhiteSpace(value)) return tags;
            string[] parts = value.Split(new char[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                string tag = part.Trim();
                if (tag.Length > 0) tags.Add(tag);
            }
            return tags;
        }

        private void Save()
        {
            string source = _source.Text == null ? "" : _source.Text.Trim();
            if (source.Length == 0)
            {
                _status.Text = "Enter the phrase text first.";
                _source.Focus();
                return;
            }
            string translation = _translation.Text ?? "";
            List<string> tags = SplitTags(_tags.Text);
            string folder = _folder.Text ?? "";
            string note = _note.Text ?? "";

            if (_editing == null)
            {
                bool added;
                SavedPhrase created = PhraseStore.Add(source, translation, null, null, "Manual", out added);
                if (created == null)
                {
                    _status.Text = "Could not save the phrase.";
                    return;
                }
                if (!added)
                {
                    _status.Text = "That phrase is already saved. Edit it from the list.";
                    return;
                }
                PhraseStore.Update(created.Id, created.Source, translation, tags, folder, note);
                SavedPhrase = PhraseStore.FindBySource(source);
            }
            else
            {
                bool ok = PhraseStore.Update(_editing.Id, source, translation, tags, folder, note);
                if (!ok)
                {
                    _status.Text = "Another saved phrase already has that text.";
                    return;
                }
                SavedPhrase = PhraseStore.FindBySource(source);
            }
            DialogResult = true;
            Close();
        }
    }
}
