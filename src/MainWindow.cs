// The normal, visible Qalam window. Ctrl + C + C still opens the compact
// popup; this window is the launcher/taskbar surface and a full translation
// workspace. Closing it hides the window and leaves the hook running.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Speech.Recognition;
using Drawing = System.Drawing;

namespace Qalam
{
    internal sealed class MainWindow : Window
    {
        private readonly Config _config;
        private readonly TranslationService _translator;
        private readonly TashkeelClient _tashkeel;
        private readonly GrammarService _grammar;
        private readonly Action<TranslationResult> _onResult;
        private readonly Action _onTranslateDocument;

        private readonly TextBox _input;
        private readonly TextBlock _placeholder;
        private readonly TextBlock _status;
        private readonly Grid _sourceRow;
        private readonly TextBlock _sourceText;
        private readonly TextBlock _translation;
        private readonly TextBlock _langPair;
        private readonly Border _contextBadge;
        private readonly TextBlock _contextNote;
        private readonly TextBlock _contextTip;
        private readonly TextBlock _tashkeelText;
        private readonly TextBlock _tashkeelTitle;
        private readonly TextBlock _tashkeelRoman;
        private readonly StackPanel _inlineTransliteration;
        private readonly TextBlock _inputRoman;
        private readonly Button _restoreOriginalButton;
        private string _originalInputText = "";
        private string _transcriptionSpeech = "";
        private string _transcriptionSpeechLang = "ar";
        private string _transcriptionKind = "TASHKEEL";
        private readonly Border _resultCard;
        private readonly Border _tashkeelCard;
        private readonly Border _grammarCard;
        private readonly TextBlock _grammarTitle;
        private readonly TextBlock _grammarText;
        private readonly Border _lexiconCard;
        private readonly TextBlock _lexiconTitle;
        private readonly TextBlock _lexiconText;
        private readonly TextBlock _lexiconCredit;
        private readonly Button _targetButton;
        private readonly Button _providerButton;
        private readonly Button _translateButton;
        private readonly Button _copyButton;
        private readonly Button _starButton;
        private readonly Button _grammarStar;
        private readonly Button _lexiconStar;
        private readonly ContextMenu _targetMenu;
        private readonly ContextMenu _providerMenu;
        private readonly Button _themeButton;
        private readonly ContextMenu _themeMenu;
        private readonly Button _wordingButton;
        private readonly Border _wordingCard;
        private readonly TextBlock _wordingText;
        private readonly Button _sourceListenButton;
        private readonly Button _translationListenButton;
        private readonly Button _swapButton;
        private readonly Button _dictateButton;
        private readonly Button _dictatePicker;
        private readonly ContextMenu _dictateMenu;
        private readonly Button _whisperLanguageButton;
        private readonly ContextMenu _whisperLanguageMenu;
        private readonly TextBlock _dictateHint;
        private List<RecognizerInfo> _dictationChoices;
        private RecognizerInfo _dictationRecognizer;
        private DictationEngine _dictation;
        private WhisperDictation _whisper;
        private bool _whisperDownloading;
        // Sentinel stored in Config.DictationRecognizer: the picker holds
        // culture names, so the bundled engine needs a name of its own.
        private const string WhisperChoice = "whisper";
        // The bundled model is offered for the two languages it was measured
        // on; an explicit choice keeps dictation off the translation target.
        private static readonly string[] WhisperLanguages = new string[] { "ar", "ur" };
        private const string DefaultWhisperLanguage = "ar";
        private string _sourceSpeechText = "";
        private string _sourceSpeechLang = "";
        private string _translationSpeechText = "";
        private string _translationSpeechLang = "";

        private bool _busy;
        private bool _allowClose;
        private string _lastTranslation = "";
        private TranslationResult _currentResult;
        private int _requestId;
        private WindowState _restoreState = WindowState.Normal;

        public MainWindow(Config config, TranslationService translator, TashkeelClient tashkeel,
            GrammarService grammar, Action<TranslationResult> onResult, Action onTranslateDocument)
        {
            _config = config;
            _translator = translator;
            _tashkeel = tashkeel;
            _grammar = grammar;
            _onResult = onResult;
            _onTranslateDocument = onTranslateDocument;

            Title = "Qalam \u2014 Translation";
            Width = 760;
            Height = 650;
            MinWidth = 640;
            MinHeight = 500;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Ui.Window;
            FontFamily = new FontFamily("Segoe UI");
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            try { Icon = LoadWindowIcon(); }
            catch { }
            StateChanged += delegate
            {
                // Remember the last normal or maximized state so a tray restore
                // does not turn a maximized window into a normal one.
                if (WindowState != WindowState.Minimized) _restoreState = WindowState;
            };

            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                // The microphone should never stay hot behind a hidden window.
                if (_dictation != null) _dictation.Stop();
                if (_whisper != null) _whisper.Dispose();
                if (_allowClose) return;
                e.Cancel = true;
                Hide();
            };

            Border shell = new Border();
            shell.Padding = new Thickness(28, 24, 28, 26);
            StackPanel stack = new StackPanel();
            shell.Child = stack;

            Grid header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border mark = new Border();
            mark.Width = 46;
            mark.Height = 46;
            mark.CornerRadius = new CornerRadius(13);
            mark.Background = Ui.Mark;
            mark.BorderBrush = Ui.Gold;
            mark.BorderThickness = new Thickness(1);
            TextBlock qaaf = Ui.Label("\u0642", 25, Ui.Gold, FontWeights.SemiBold);
            qaaf.HorizontalAlignment = HorizontalAlignment.Center;
            qaaf.VerticalAlignment = VerticalAlignment.Center;
            mark.Child = qaaf;
            Grid.SetColumn(mark, 0);
            header.Children.Add(mark);

            StackPanel titleStack = new StackPanel();
            titleStack.Margin = new Thickness(14, 0, 0, 0);
            titleStack.VerticalAlignment = VerticalAlignment.Center;
            TextBlock title = Ui.Label("Qalam", 25, Ui.Bright, FontWeights.SemiBold);
            titleStack.Children.Add(title);
            TextBlock subtitle = Ui.Label("Translation, Context, Arabic Tashkeel, Chinese Characters & PinYin", 10.5, Ui.Muted, FontWeights.Normal);
            subtitle.TextWrapping = TextWrapping.Wrap;
            subtitle.Margin = new Thickness(0, 2, 8, 0);
            titleStack.Children.Add(subtitle);
            Grid.SetColumn(titleStack, 1);
            header.Children.Add(titleStack);

            _providerButton = Ui.SmallOutlineButton("Auto", delegate { OpenProviderMenu(); });
            _providerButton.FontSize = 11.5;
            _providerButton.Padding = new Thickness(0);
            _providerButton.VerticalAlignment = VerticalAlignment.Center;
            _providerButton.MinWidth = 108;
            _providerButton.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(_providerButton, 2);
            header.Children.Add(_providerButton);

            // Reverso-style swap: reverse the pair and the two texts. Qalam
            // detects the source, so the old source becomes the explicit
            // target after the swap.
            _swapButton = Ui.IconButton("\u21c4", delegate { SwapLanguages(); });
            _swapButton.FontSize = 15;
            _swapButton.Width = 28;
            _swapButton.Height = 28;
            _swapButton.Margin = new Thickness(0, 0, 8, 0);
            _swapButton.VerticalAlignment = VerticalAlignment.Center;
            _swapButton.ToolTip = "Swap languages";
            Grid.SetColumn(_swapButton, 3);
            header.Children.Add(_swapButton);

            _targetButton = Ui.SmallOutlineButton("Arabic", delegate { OpenTargetMenu(); });
            _targetButton.FontSize = 11.5;
            _targetButton.Padding = new Thickness(0);
            _targetButton.VerticalAlignment = VerticalAlignment.Center;
            _targetButton.MinWidth = 146;
            Grid.SetColumn(_targetButton, 4);
            header.Children.Add(_targetButton);

            _themeButton = Ui.SmallOutlineButton("System  \u25be", delegate { OpenThemeMenu(); });
            _themeButton.FontSize = 11.5;
            _themeButton.Padding = new Thickness(0);
            _themeButton.VerticalAlignment = VerticalAlignment.Center;
            _themeButton.MinWidth = 88;
            _themeButton.Margin = new Thickness(8, 0, 0, 0);
            _themeButton.ToolTip = "Theme: System follows the Windows app theme";
            Grid.SetColumn(_themeButton, 5);
            header.Children.Add(_themeButton);

            _targetMenu = BuildTargetMenu();
            _providerMenu = BuildProviderMenu();
            _themeMenu = BuildThemeMenu();
            stack.Children.Add(header);

            TextBlock inputLabel = Ui.Label("TEXT", 9.5, Ui.Gold, FontWeights.SemiBold);
            inputLabel.Margin = new Thickness(0, 24, 0, 7);
            stack.Children.Add(inputLabel);

            Border inputBorder = new Border();
            inputBorder.Background = Ui.Input;
            inputBorder.BorderBrush = Ui.InputBorder;
            inputBorder.BorderThickness = new Thickness(1);
            inputBorder.CornerRadius = new CornerRadius(11);
            inputBorder.Padding = new Thickness(1);

            Grid inputHost = new Grid();
            _input = new TextBox();
            _input.AcceptsReturn = true;
            _input.TextWrapping = TextWrapping.Wrap;
            _input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _input.VerticalContentAlignment = VerticalAlignment.Top;
            _input.Background = Brushes.Transparent;
            _input.Foreground = Ui.Bright;
            _input.CaretBrush = Ui.Gold;
            _input.SelectionBrush = Ui.Selection;
            _input.BorderThickness = new Thickness(0);
            _input.FontSize = 15;
            _input.FontFamily = new FontFamily("Segoe UI");
            _input.Padding = new Thickness(14, 12, 14, 12);
            _input.MinHeight = 150;
            _input.MaxHeight = 260;
            _input.TextChanged += delegate
            {
                UpdatePlaceholder();
                HideInlineTransliteration();
                UpdateSourceLineVisibility();
                if (_wordingCard != null) _wordingCard.Visibility = Visibility.Collapsed;
                if (string.IsNullOrWhiteSpace(_input.Text)) ResetResult();
            };
            _input.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    e.Handled = true;
                    Translate();
                }
            };
            inputHost.Children.Add(_input);

            _placeholder = Ui.Label("Type or paste text to translate\u2026", 15, Ui.Faint, FontWeights.Normal);
            _placeholder.IsHitTestVisible = false;
            _placeholder.Margin = new Thickness(15, 14, 15, 0);
            _placeholder.VerticalAlignment = VerticalAlignment.Top;
            inputHost.Children.Add(_placeholder);
            inputBorder.Child = inputHost;
            stack.Children.Add(inputBorder);

            // A pasted Arabic line is vocalized in place, so the romanization
            // sits under the text box instead of in a second card.
            _inlineTransliteration = new StackPanel();
            _inlineTransliteration.Margin = new Thickness(2, 8, 2, 0);
            _inlineTransliteration.Visibility = Visibility.Collapsed;

            Grid inlineHeader = new Grid();
            inlineHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inlineHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock inlineLabel = Ui.Label("TRANSLITERATION", 9.5, Ui.Gold, FontWeights.SemiBold);
            inlineLabel.ToolTip = "The tashkeel is applied to the text above. Restore original removes it.";
            inlineLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(inlineLabel, 0);
            inlineHeader.Children.Add(inlineLabel);

            _restoreOriginalButton = Ui.SmallOutlineButton("Restore original",
                delegate { RestoreOriginalText(); });
            _restoreOriginalButton.Margin = new Thickness(8, 0, 0, 0);
            _restoreOriginalButton.VerticalAlignment = VerticalAlignment.Center;
            _restoreOriginalButton.Visibility = Visibility.Collapsed;
            Grid.SetColumn(_restoreOriginalButton, 1);
            inlineHeader.Children.Add(_restoreOriginalButton);

            _inlineTransliteration.Children.Add(inlineHeader);

            _inputRoman = Ui.Label("", 13, Ui.Muted, FontWeights.Normal);
            _inputRoman.TextWrapping = TextWrapping.Wrap;
            _inputRoman.LineHeight = 20;
            _inputRoman.FlowDirection = FlowDirection.LeftToRight;
            _inputRoman.TextAlignment = TextAlignment.Left;
            _inputRoman.Margin = new Thickness(0, 4, 0, 0);
            _inlineTransliteration.Children.Add(_inputRoman);
            stack.Children.Add(_inlineTransliteration);

            // Dictation is deliberately its own row: the action row is already
            // full, and a recognizer name is longer than any of its buttons.
            Grid dictation = new Grid();
            dictation.Margin = new Thickness(0, 8, 0, 0);
            dictation.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dictation.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dictation.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dictation.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _dictateButton = Ui.SmallOutlineButton("Dictate", delegate { ToggleDictation(); });
            _dictateButton.MinWidth = 74;
            // WPF hides tooltips on disabled controls by default, but the busy
            // state is disabled and its tooltip is the only explanation for
            // the wait. Reserve the widest label's width too, or the picker
            // beside the button slides every time the label changes.
            ToolTipService.SetShowOnDisabled(_dictateButton, true);
            _dictateButton.Width = WidestDictateWidth(_dictateButton.FontSize, _dictateButton.FontWeight);
            _dictateButton.ToolTip = "Insert dictated text at the caret";
            Grid.SetColumn(_dictateButton, 0);
            dictation.Children.Add(_dictateButton);

            _dictatePicker = Ui.SmallOutlineButton("Recognizer  \u25be", delegate { OpenDictateMenu(); });
            _dictatePicker.FontSize = 10.5;
            _dictatePicker.Foreground = Ui.Muted;
            _dictatePicker.Margin = new Thickness(8, 0, 0, 0);
            _dictatePicker.ToolTip = "Only the speech recognizers already installed on this PC are listed";
            Grid.SetColumn(_dictatePicker, 1);
            dictation.Children.Add(_dictatePicker);

            _whisperLanguageButton = Ui.SmallOutlineButton("Arabic  \u25be", delegate { OpenWhisperLanguageMenu(); });
            _whisperLanguageButton.FontSize = 10.5;
            _whisperLanguageButton.Foreground = Ui.Muted;
            _whisperLanguageButton.Margin = new Thickness(8, 0, 0, 0);
            _whisperLanguageButton.Visibility = Visibility.Collapsed;
            _whisperLanguageButton.ToolTip = "Whisper language \u2014 Arabic or Urdu (Persian is blocked)";
            Grid.SetColumn(_whisperLanguageButton, 2);
            dictation.Children.Add(_whisperLanguageButton);

            _dictateHint = Ui.Label("Recognized on this PC \u00b7 text is inserted, never sent", 10, Ui.Faint, FontWeights.Normal);
            _dictateHint.VerticalAlignment = VerticalAlignment.Center;
            _dictateHint.HorizontalAlignment = HorizontalAlignment.Right;
            _dictateHint.TextTrimming = TextTrimming.CharacterEllipsis;
            _dictateHint.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(_dictateHint, 3);
            dictation.Children.Add(_dictateHint);
            stack.Children.Add(dictation);

            _dictateMenu = BuildDictationMenu();
            _whisperLanguageMenu = BuildWhisperLanguageMenu();
            UpdateDictationButtons();

            Grid actions = new Grid();
            actions.Margin = new Thickness(0, 12, 0, 0);
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _translateButton = Ui.PrimaryButton("Translate", delegate { Translate(); });
            _translateButton.FontSize = 12.5;
            _translateButton.MinWidth = 108;
            Grid.SetColumn(_translateButton, 0);
            actions.Children.Add(_translateButton);

            Button document = Ui.SmallOutlineButton("Translate document\u2026", delegate
            {
                if (_onTranslateDocument != null) _onTranslateDocument();
            });
            document.Margin = new Thickness(9, 0, 0, 0);
            Grid.SetColumn(document, 1);
            actions.Children.Add(document);

            Button clear = Ui.SmallOutlineButton("Clear", delegate
            {
                bool hadText = !string.IsNullOrEmpty(_input.Text);
                _input.Clear();
                if (!hadText) ResetResult();
                _input.Focus();
            });
            clear.Margin = new Thickness(9, 0, 0, 0);
            Grid.SetColumn(clear, 2);
            actions.Children.Add(clear);

            Button characters = Ui.SmallOutlineButton("Characters", delegate
            {
                string text = _input.Text;
                if (!ChineseText.ContainsHan(text) && _currentResult != null &&
                    ChineseText.ContainsHan(_currentResult.Translation)) text = _currentResult.Translation;
                CharacterWindow.ShowFor(text, delegate { Activate(); });
            });
            characters.Margin = new Thickness(9, 0, 0, 0);
            Grid.SetColumn(characters, 3);
            actions.Children.Add(characters);

            _wordingButton = Ui.SmallOutlineButton("Improve", delegate { ImproveWording(); });
            _wordingButton.Margin = new Thickness(9, 0, 0, 0);
            _wordingButton.MinWidth = 82;
            _wordingButton.ToolTip = "Suggest more natural wording with the local Ollama model";
            Grid.SetColumn(_wordingButton, 4);
            actions.Children.Add(_wordingButton);

            _status = Ui.Label("", 11, Ui.Muted, FontWeights.Normal);
            _status.HorizontalAlignment = HorizontalAlignment.Right;
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            _status.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(_status, 5);
            actions.Children.Add(_status);
            stack.Children.Add(actions);

            _wordingCard = new Border();
            _wordingCard.Background = Ui.Panel;
            _wordingCard.BorderBrush = Ui.Line;
            _wordingCard.BorderThickness = new Thickness(1);
            _wordingCard.CornerRadius = new CornerRadius(12);
            _wordingCard.Padding = new Thickness(18, 14, 18, 16);
            _wordingCard.Margin = new Thickness(0, 14, 0, 0);
            _wordingCard.Visibility = Visibility.Collapsed;

            StackPanel wordingStack = new StackPanel();
            Grid wordingHeader = new Grid();
            wordingHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            wordingHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock wordingLabel = Ui.Label("BETTER WORDING", 9.5, Ui.Gold, FontWeights.SemiBold);
            wordingLabel.VerticalAlignment = VerticalAlignment.Center;
            wordingHeader.Children.Add(wordingLabel);
            Button useWording = Ui.SmallOutlineButton("Use wording", delegate { UseWording(); });
            Grid.SetColumn(useWording, 1);
            wordingHeader.Children.Add(useWording);
            wordingStack.Children.Add(wordingHeader);
            _wordingText = Ui.Label("", 14, Ui.Bright, FontWeights.Normal);
            _wordingText.TextWrapping = TextWrapping.Wrap;
            _wordingText.LineHeight = 22;
            _wordingText.Margin = new Thickness(0, 10, 0, 0);
            wordingStack.Children.Add(_wordingText);
            _wordingCard.Child = wordingStack;
            stack.Children.Add(_wordingCard);

            _resultCard = new Border();
            _resultCard.Background = Ui.Panel;
            _resultCard.BorderBrush = Ui.Line;
            _resultCard.BorderThickness = new Thickness(1);
            _resultCard.CornerRadius = new CornerRadius(12);
            _resultCard.Padding = new Thickness(18, 15, 18, 18);
            _resultCard.Margin = new Thickness(0, 20, 0, 0);
            _resultCard.Visibility = Visibility.Collapsed;

            StackPanel resultStack = new StackPanel();
            Grid resultHeader = new Grid();
            resultHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            resultHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            resultHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            resultHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            resultHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel resultHeading = new StackPanel();
            resultHeading.Orientation = Orientation.Horizontal;

            TextBlock resultLabel = Ui.Label("TRANSLATION", 9.5, Ui.Gold, FontWeights.SemiBold);
            resultLabel.VerticalAlignment = VerticalAlignment.Center;
            resultHeading.Children.Add(resultLabel);

            _contextBadge = new Border();
            _contextBadge.Background = Ui.GoldWash;
            _contextBadge.CornerRadius = new CornerRadius(4);
            _contextBadge.Padding = new Thickness(6, 2, 6, 2);
            _contextBadge.Margin = new Thickness(8, 0, 0, 0);
            _contextBadge.VerticalAlignment = VerticalAlignment.Center;
            _contextBadge.Visibility = Visibility.Collapsed;

            _contextTip = new TextBlock();
            _contextTip.Text = "The paragraph around the selection was sent as context.";
            _contextTip.TextWrapping = TextWrapping.Wrap;
            _contextTip.MaxWidth = 360;
            _contextBadge.ToolTip = _contextTip;

            _contextNote = Ui.Label("PARAGRAPH CONTEXT", 9.0, Ui.Gold, FontWeights.SemiBold);
            _contextBadge.Child = _contextNote;
            resultHeading.Children.Add(_contextBadge);
            resultHeader.Children.Add(resultHeading);

            _langPair = Ui.Label("", 10.5, Ui.Muted, FontWeights.SemiBold);
            _langPair.VerticalAlignment = VerticalAlignment.Center;
            _langPair.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(_langPair, 1);
            resultHeader.Children.Add(_langPair);

            _starButton = Ui.SmallOutlineButton("\u2606 Star", delegate { ToggleStarForCurrent("Lookup"); });
            _starButton.Margin = new Thickness(0, 0, 6, 0);
            _starButton.ToolTip = "Save this phrase to Saved Phrases";
            _starButton.IsEnabled = false;
            Grid.SetColumn(_starButton, 2);
            resultHeader.Children.Add(_starButton);

            Button study = Ui.SmallOutlineButton("Study", delegate { StudyCurrent(); });
            study.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(study, 3);
            resultHeader.Children.Add(study);

            _copyButton = Ui.SmallOutlineButton("Copy", delegate { CopyTranslation(); });
            Grid.SetColumn(_copyButton, 4);
            resultHeader.Children.Add(_copyButton);
            resultStack.Children.Add(resultHeader);

            Grid translationRow = new Grid();
            translationRow.Margin = new Thickness(0, 14, 0, 0);
            translationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            translationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _translation = Ui.Label("", 22, Ui.Bright, FontWeights.Normal);
            _translation.TextWrapping = TextWrapping.Wrap;
            _translation.LineHeight = 32;
            _translation.ToolTip = "Click any word to play from there";
            _translation.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(_translation, 0);
            translationRow.Children.Add(_translation);

            _translationListenButton = Ui.SmallOutlineButton("Listen", delegate { });
            new ListenControl(_translationListenButton, delegate { return _translationSpeechText; }, delegate { return _translationSpeechLang; });
            _translationListenButton.Margin = new Thickness(8, 0, 0, 0);
            _translationListenButton.VerticalAlignment = VerticalAlignment.Top;
            _translationListenButton.IsEnabled = false;
            Grid.SetColumn(_translationListenButton, 1);
            translationRow.Children.Add(_translationListenButton);

            resultStack.Children.Add(translationRow);

            _sourceRow = new Grid();
            _sourceRow.Margin = new Thickness(0, 13, 0, 0);
            _sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _sourceText = Ui.Label("", 11, Ui.Faint, FontWeights.Normal);
            _sourceText.TextWrapping = TextWrapping.Wrap;
            _sourceText.MaxHeight = 54;
            _sourceText.ClipToBounds = true;
            _sourceText.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(_sourceText, 0);
            _sourceRow.Children.Add(_sourceText);

            _sourceListenButton = Ui.SmallOutlineButton("Listen", delegate { });
            new ListenControl(_sourceListenButton, delegate { return _sourceSpeechText; }, delegate { return _sourceSpeechLang; });
            _sourceListenButton.Margin = new Thickness(8, 0, 0, 0);
            _sourceListenButton.VerticalAlignment = VerticalAlignment.Top;
            _sourceListenButton.IsEnabled = false;
            Grid.SetColumn(_sourceListenButton, 1);
            _sourceRow.Children.Add(_sourceListenButton);

            resultStack.Children.Add(_sourceRow);

            _resultCard.Child = resultStack;
            stack.Children.Add(_resultCard);

            _tashkeelCard = new Border();
            _tashkeelCard.Background = Ui.GoldWash;
            _tashkeelCard.CornerRadius = new CornerRadius(12);
            _tashkeelCard.Padding = new Thickness(18, 14, 18, 17);
            _tashkeelCard.Margin = new Thickness(0, 12, 0, 0);
            _tashkeelCard.Visibility = Visibility.Collapsed;

            StackPanel tashkeelStack = new StackPanel();
            Grid tashkeelHeader = new Grid();
            tashkeelHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tashkeelHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tashkeelHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _tashkeelTitle = Ui.Label("TASHKEEL", 9.5, Ui.Gold, FontWeights.SemiBold);
            _tashkeelTitle.VerticalAlignment = VerticalAlignment.Center;
            tashkeelHeader.Children.Add(_tashkeelTitle);

            Button listenTashkeel = Ui.SmallOutlineButton("Listen", delegate { });
            new ListenControl(listenTashkeel, delegate { return string.IsNullOrEmpty(_transcriptionSpeech) ? _tashkeelText.Text : _transcriptionSpeech; }, delegate { return _transcriptionSpeechLang; });
            listenTashkeel.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(listenTashkeel, 1);
            tashkeelHeader.Children.Add(listenTashkeel);

            Button copyTashkeel = Ui.SmallOutlineButton("Copy", delegate { CopyTashkeel(); });
            Grid.SetColumn(copyTashkeel, 2);
            tashkeelHeader.Children.Add(copyTashkeel);
            tashkeelStack.Children.Add(tashkeelHeader);

            _tashkeelText = Ui.Label("", 20, Ui.TashText, FontWeights.Normal);
            _tashkeelText.TextWrapping = TextWrapping.Wrap;
            _tashkeelText.LineHeight = 34;
            _tashkeelText.FlowDirection = FlowDirection.RightToLeft;
            _tashkeelText.TextAlignment = TextAlignment.Right;
            _tashkeelText.Margin = new Thickness(0, 8, 0, 0);
            tashkeelStack.Children.Add(_tashkeelText);

            // The worker returns a romanization for the same line; it sits
            // under the vocalized Arabic so both stay readable together.
            _tashkeelRoman = Ui.Label("", 13, Ui.Muted, FontWeights.Normal);
            _tashkeelRoman.TextWrapping = TextWrapping.Wrap;
            _tashkeelRoman.LineHeight = 20;
            _tashkeelRoman.FlowDirection = FlowDirection.LeftToRight;
            _tashkeelRoman.TextAlignment = TextAlignment.Left;
            _tashkeelRoman.Margin = new Thickness(0, 8, 0, 0);
            _tashkeelRoman.Visibility = Visibility.Collapsed;
            tashkeelStack.Children.Add(_tashkeelRoman);

            _tashkeelCard.Child = tashkeelStack;
            stack.Children.Add(_tashkeelCard);

            _grammarCard = new Border();
            _grammarCard.Background = Ui.Panel;
            _grammarCard.BorderBrush = Ui.Line;
            _grammarCard.BorderThickness = new Thickness(1);
            _grammarCard.CornerRadius = new CornerRadius(12);
            _grammarCard.Padding = new Thickness(18, 14, 18, 16);
            _grammarCard.Margin = new Thickness(0, 12, 0, 0);
            _grammarCard.Visibility = Visibility.Collapsed;

            StackPanel grammarStack = new StackPanel();
            Grid grammarHeader = new Grid();
            grammarHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grammarHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _grammarTitle = Ui.Label("GRAMMAR", 9.5, Ui.Gold, FontWeights.SemiBold);
            _grammarTitle.VerticalAlignment = VerticalAlignment.Center;
            grammarHeader.Children.Add(_grammarTitle);
            _grammarStar = Ui.SmallOutlineButton("\u2606", delegate { ToggleStarForCurrent("Grammar entry"); });
            _grammarStar.FontSize = 10.5;
            _grammarStar.Margin = new Thickness(8, 0, 0, 0);
            _grammarStar.ToolTip = "Save this word to Saved Phrases";
            Grid.SetColumn(_grammarStar, 1);
            grammarHeader.Children.Add(_grammarStar);
            grammarStack.Children.Add(grammarHeader);
            _grammarText = Ui.Label("", 12, Ui.Bright, FontWeights.Normal);
            _grammarText.TextWrapping = TextWrapping.Wrap;
            _grammarText.LineHeight = 20;
            _grammarText.Margin = new Thickness(0, 7, 0, 0);
            grammarStack.Children.Add(_grammarText);
            TextBlock grammarCredit = Ui.Label("Grammar: Wiktionary via Kaikki  \u00b7  CC BY-SA", 8.5, Ui.Faint, FontWeights.Normal);
            grammarCredit.Margin = new Thickness(0, 7, 0, 0);
            grammarStack.Children.Add(grammarCredit);
            _grammarCard.Child = grammarStack;
            stack.Children.Add(_grammarCard);

            _lexiconCard = new Border();
            _lexiconCard.Background = Ui.Panel;
            _lexiconCard.BorderBrush = Ui.Line;
            _lexiconCard.BorderThickness = new Thickness(1);
            _lexiconCard.CornerRadius = new CornerRadius(12);
            _lexiconCard.Padding = new Thickness(18, 14, 18, 16);
            _lexiconCard.Margin = new Thickness(0, 12, 0, 0);
            _lexiconCard.Visibility = Visibility.Collapsed;

            StackPanel lexiconStack = new StackPanel();
            Grid lexiconHeader = new Grid();
            lexiconHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            lexiconHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _lexiconTitle = Ui.Label("SENSES", 9.5, Ui.Gold, FontWeights.SemiBold);
            _lexiconTitle.VerticalAlignment = VerticalAlignment.Center;
            lexiconHeader.Children.Add(_lexiconTitle);
            _lexiconStar = Ui.SmallOutlineButton("\u2606", delegate { ToggleStarForCurrent("Lexicon entry"); });
            _lexiconStar.FontSize = 10.5;
            _lexiconStar.Margin = new Thickness(8, 0, 0, 0);
            _lexiconStar.ToolTip = "Save this word to Saved Phrases";
            Grid.SetColumn(_lexiconStar, 1);
            lexiconHeader.Children.Add(_lexiconStar);
            lexiconStack.Children.Add(lexiconHeader);
            _lexiconText = Ui.Label("", 12, Ui.Bright, FontWeights.Normal);
            _lexiconText.TextWrapping = TextWrapping.Wrap;
            _lexiconText.LineHeight = 20;
            _lexiconText.Margin = new Thickness(0, 7, 0, 0);
            lexiconStack.Children.Add(_lexiconText);
            _lexiconCredit = Ui.Label("Senses: Lane's Lexicon  \u00b7  CC-CEDICT", 8.5, Ui.Faint, FontWeights.Normal);
            _lexiconCredit.Margin = new Thickness(0, 7, 0, 0);
            lexiconStack.Children.Add(_lexiconCredit);
            _lexiconCard.Child = lexiconStack;
            stack.Children.Add(_lexiconCard);

            TextBlock hint = Ui.Label(
                "Highlight, then Ctrl + C + C anywhere  \u00b7  Ctrl + Enter to Translate",
                10, Ui.Faint, FontWeights.Normal);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 22, 0, 0);
            stack.Children.Add(hint);

            StackPanel actionRow = new StackPanel();
            actionRow.Orientation = Orientation.Horizontal;
            actionRow.HorizontalAlignment = HorizontalAlignment.Left;
            actionRow.Margin = new Thickness(0, 10, 0, 0);

            Button savedPhrases = Ui.SmallOutlineButton("Saved phrases", delegate
            {
                SavedPhrasesWindow.ShowWindow();
            });
            savedPhrases.Margin = new Thickness(0, 0, 8, 0);
            savedPhrases.ToolTip = "Open Saved Phrases, local examples, and review";
            actionRow.Children.Add(savedPhrases);

            Button report = Ui.SmallOutlineButton("Report a bug", delegate
            {
                BugReportWindow.ShowReport(_config);
            });
            report.Margin = new Thickness(0, 0, 8, 0);
            actionRow.Children.Add(report);

            Button checkUpdates = Ui.SmallOutlineButton("Check for updates", delegate
            {
                UpdateService.CheckAndDownload(_config, true);
            });
            actionRow.Children.Add(checkUpdates);

            stack.Children.Add(actionRow);

            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            scroll.Content = shell;
            Content = scroll;

            UpdatePlaceholder();
            UpdateTargetButton();
            UpdateProviderButton();
            UpdateThemeButton();
            PhraseStore.Changed += OnPhrasesChanged;
            Loaded += delegate { FocusInput(); };
        }

        private void OnPhrasesChanged(object sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(delegate { OnPhrasesChanged(sender, e); }));
                return;
            }
            UpdateStarButtons();
        }

        private void ToggleStarForCurrent(string origin)
        {
            if (_currentResult == null || string.IsNullOrEmpty(_currentResult.SourceText) ||
                string.IsNullOrEmpty(_currentResult.Translation)) return;
            SavedPhrase phrase;
            bool nowStarred = PhraseStore.Toggle(_currentResult.SourceText, _currentResult.Translation,
                _currentResult.Detected, _currentResult.Target, origin, out phrase);
            _status.Text = nowStarred ? "Saved to phrases." : "Removed from saved phrases.";
            _status.Foreground = Ui.Muted;
            UpdateStarButtons();
        }

        private void UpdateStarButtons()
        {
            bool hasPair = _currentResult != null &&
                !string.IsNullOrEmpty(_currentResult.SourceText) &&
                !string.IsNullOrEmpty(_currentResult.Translation);
            bool saved = hasPair && PhraseStore.IsSaved(_currentResult.SourceText);
            if (_starButton != null)
            {
                _starButton.Content = saved ? "\u2605 Saved" : "\u2606 Star";
                _starButton.IsEnabled = hasPair;
                _starButton.ToolTip = saved ? "Remove this phrase from Saved Phrases" : "Save this phrase to Saved Phrases";
            }
            if (_grammarStar != null)
            {
                _grammarStar.Content = saved ? "\u2605" : "\u2606";
                _grammarStar.IsEnabled = hasPair;
                _grammarStar.ToolTip = saved ? "Remove this word from Saved Phrases" : "Save this word to Saved Phrases";
            }
            if (_lexiconStar != null)
            {
                _lexiconStar.Content = saved ? "\u2605" : "\u2606";
                _lexiconStar.IsEnabled = hasPair;
                _lexiconStar.ToolTip = saved ? "Remove this word from Saved Phrases" : "Save this word to Saved Phrases";
            }
        }

        public void ShowFromTray()
        {
            if (WindowState == WindowState.Minimized) WindowState = _restoreState;
            if (!IsVisible) Show();
            if (_restoreState == WindowState.Maximized && WindowState != WindowState.Maximized)
                WindowState = WindowState.Maximized;
            bool activated = Activate();
            if (!activated)
            {
                // Only fall back to the z-order bump when activation failed, so
                // a normal restore does not flash the window above other apps.
                try
                {
                    Topmost = true;
                    Topmost = false;
                    Activate();
                }
                catch { }
            }
            FocusInput();
        }

        public void TranslateText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            try
            {
                // A new selection has no paragraph to carry; do not reuse the
                // context from whatever the window showed before.
                _currentResult = null;
                _input.Text = text;
                UpdatePlaceholder();
                FocusInput();
                Translate();
            }
            catch (Exception ex)
            {
                Logger.Write("main translate text: " + ex.Message);
            }
        }

        public void ShowFromPopup(TranslationResult result, TranscriptionNote note)
        {
            if (result == null) return;
            try
            {
                // Opening an existing result must not trigger a second network
                // translation or add another history entry. It also cancels any
                // request that the main window already had in flight.
                _requestId++;
                _busy = false;
                if (_translateButton != null) _translateButton.IsEnabled = true;
                _input.Text = result.SourceText ?? "";
                UpdatePlaceholder();
                _currentResult = result;
                _lastTranslation = result.Translation ?? "";
                if (_tashkeelCard != null) _tashkeelCard.Visibility = Visibility.Collapsed;
                ClearTashkeel();
                if (_grammarCard != null) _grammarCard.Visibility = Visibility.Collapsed;
                if (_lexiconCard != null) _lexiconCard.Visibility = Visibility.Collapsed;
                if (_wordingCard != null) _wordingCard.Visibility = Visibility.Collapsed;
                ShowResult(result);
                ShowLexicon(result.SourceText, result.Detected, result.Translation);
                // The pop-up already asked the worker; reuse its vocalized text
                // and romanization instead of making the same trip again.
                if (note != null && !string.IsNullOrEmpty(note.Text))
                    ShowTashkeelCard(note.Kind, note.Role, note.Text, note.Speech,
                        note.SpeechLang, note.Transliteration);
                else
                    RefreshTranscription(result);
                _status.Text = "Opened from the compact pop-up.";
                _status.Foreground = Ui.Muted;
                Activate();
            }
            catch (Exception ex)
            {
                Logger.Write("main show popup result: " + ex.Message);
            }
        }

        public void RefreshTarget()
        {
            UpdateTargetButton();
            UpdateProviderButton();
        }

        public void AllowClose()
        {
            _allowClose = true;
            try { _requestId++; }
            catch { }
        }

        private void FocusInput()
        {
            if (_input == null) return;
            _input.Focus();
            _input.CaretIndex = _input.Text.Length;
        }

        private void UpdatePlaceholder()
        {
            if (_placeholder == null) return;
            _placeholder.Visibility = string.IsNullOrEmpty(_input.Text)
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private List<RecognizerInfo> DictationChoices()
        {
            if (_dictationChoices == null) _dictationChoices = DictationEngine.Installed();
            return _dictationChoices;
        }

        private RecognizerInfo SelectedRecognizer()
        {
            if (_dictationRecognizer != null) return _dictationRecognizer;
            List<RecognizerInfo> choices = DictationChoices();
            if (choices.Count == 0) return null;

            // An explicit pick from a previous session outranks the language
            // heuristic; without this the choice resets on every launch.
            string saved = _config == null ? "" : (_config.DictationRecognizer ?? "");
            if (saved.Length > 0)
            {
                foreach (RecognizerInfo info in choices)
                {
                    if (string.Equals(info.Culture.Name, saved, StringComparison.OrdinalIgnoreCase))
                    {
                        _dictationRecognizer = info;
                        return info;
                    }
                }
                // No longer installed: fall through and re-pick silently.
            }

            // Prefer the language dictation will actually use, so the picker
            // opens on a sensible recognizer instead of always the first one
            // installed.
            string target = DictationLanguage();
            if (target.Length > 0)
            {
                foreach (RecognizerInfo info in choices)
                {
                    string code = info.Culture.TwoLetterISOLanguageName;
                    if (string.Equals(info.Culture.Name, target, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(code, target, StringComparison.OrdinalIgnoreCase) ||
                        target.StartsWith(code + "-", StringComparison.OrdinalIgnoreCase))
                    {
                        _dictationRecognizer = info;
                        return info;
                    }
                }
            }

            System.Globalization.CultureInfo ui = System.Globalization.CultureInfo.CurrentUICulture;
            foreach (RecognizerInfo info in choices)
            {
                if (string.Equals(info.Culture.Name, ui.Name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(info.Culture.TwoLetterISOLanguageName, ui.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase))
                {
                    _dictationRecognizer = info;
                    return info;
                }
            }

            foreach (RecognizerInfo info in choices)
            {
                if (string.Equals(info.Culture.TwoLetterISOLanguageName, "en", StringComparison.OrdinalIgnoreCase))
                {
                    _dictationRecognizer = info;
                    return info;
                }
            }

            _dictationRecognizer = choices[0];
            return _dictationRecognizer;
        }

        private ContextMenu BuildDictationMenu()
        {
            ContextMenu menu = new ContextMenu();
            menu.Background = Ui.Menu;
            menu.Foreground = Ui.Bright;
            menu.BorderBrush = Ui.InputBorder;

            // The bundled engine leads: it is the only one that covers Arabic,
            // Persian and Urdu, so it should not sit under Windows recognizers
            // that cannot speak them.
            bool bundled = WhisperDictation.Installed();
            MenuItem local = new MenuItem();
            local.Header = bundled
                ? "Whisper \u00b7 local model"
                : "Whisper \u00b7 download engine and model";
            local.Tag = WhisperChoice;
            local.Click += delegate
            {
                SetWhisperRecognizer();
                if (!WhisperDictation.Installed()) StartWhisperDownload();
            };
            menu.Items.Add(local);
            menu.Items.Add(new Separator());

            List<RecognizerInfo> choices = DictationChoices();
            if (choices.Count == 0)
            {
                MenuItem none = new MenuItem();
                none.Header = "No Windows recognizers installed";
                none.IsEnabled = false;
                menu.Items.Add(none);
            }
            else
            {
                foreach (RecognizerInfo choice in choices)
                {
                    RecognizerInfo captured = choice;
                    MenuItem item = new MenuItem();
                    item.Header = DictationEngine.Describe(choice);
                    item.Tag = choice;
                    item.Click += delegate { SetDictationRecognizer(captured); };
                    menu.Items.Add(item);
                }
            }

            menu.Opened += delegate
            {
                // Both can change after the menu was built, so refresh them
                // each time it opens.
                local.Header = WhisperDictation.Installed()
                    ? "Whisper \u00b7 local model"
                    : "Whisper \u00b7 download engine and model";
                local.IsEnabled = !_whisperDownloading;

                bool whisper = WhisperChosen();
                RecognizerInfo selected = SelectedRecognizer();
                foreach (object entry in menu.Items)
                {
                    MenuItem item = entry as MenuItem;
                    if (item == null) continue;
                    string tagged = item.Tag as string;
                    if (tagged != null)
                    {
                        item.IsChecked = whisper;
                        continue;
                    }
                    RecognizerInfo info = item.Tag as RecognizerInfo;
                    item.IsChecked = !whisper && info != null && selected != null &&
                        string.Equals(info.Culture.Name, selected.Culture.Name, StringComparison.OrdinalIgnoreCase);
                }
            };
            return menu;
        }

        private void OpenDictateMenu()
        {
            if (_dictateMenu == null) return;
            _dictateMenu.PlacementTarget = _dictatePicker;
            _dictateMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            _dictateMenu.IsOpen = true;
        }

        private ContextMenu BuildWhisperLanguageMenu()
        {
            ContextMenu menu = new ContextMenu();
            menu.Background = Ui.Menu;
            menu.Foreground = Ui.Bright;
            menu.BorderBrush = Ui.InputBorder;

            foreach (string code in WhisperLanguages)
            {
                string captured = code;
                MenuItem item = new MenuItem();
                item.Header = LanguageCatalog.NameOf(code);
                item.Tag = code;
                item.IsCheckable = true;
                item.Click += delegate { SetWhisperLanguage(captured); };
                menu.Items.Add(item);
            }

            menu.Opened += delegate
            {
                string selected = WhisperLanguage();
                foreach (object entry in menu.Items)
                {
                    MenuItem item = entry as MenuItem;
                    if (item == null) continue;
                    item.IsChecked = string.Equals(item.Tag as string, selected,
                        StringComparison.OrdinalIgnoreCase);
                }
            };
            return menu;
        }

        private void OpenWhisperLanguageMenu()
        {
            if (_whisperLanguageMenu == null) return;
            _whisperLanguageMenu.PlacementTarget = _whisperLanguageButton;
            _whisperLanguageMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            _whisperLanguageMenu.IsOpen = true;
        }

        private void SetWhisperLanguage(string code)
        {
            string language = DefaultWhisperLanguage;
            foreach (string offered in WhisperLanguages)
            {
                if (string.Equals(code, offered, StringComparison.OrdinalIgnoreCase))
                    language = offered;
            }

            if (_config != null &&
                !string.Equals(_config.WhisperLanguage, language, StringComparison.OrdinalIgnoreCase))
            {
                _config.WhisperLanguage = language;
                _config.Save();
            }
            UpdateDictationButtons();
        }

        private void SetDictationRecognizer(RecognizerInfo info)
        {
            if (info == null) return;
            // The picker is disabled while listening: the previous engine may
            // still be releasing the capture device, so stop first, then switch.
            _dictationRecognizer = info;
            if (_config != null)
            {
                _config.DictationRecognizer = info.Culture.Name;
                _config.Save();
            }
            UpdateDictationButtons();
        }

        // The language the mic listens in.
        //
        // Explicit target: that language, unchanged.
        //
        // Auto only knows Arabic and English ("Auto \u21c4 Arabic/English"), so
        // it follows the language the box is already written in, because
        // dictation composes the source side and the target is the other side.
        // This mirrors ResolveTarget: it targets English when the text holds
        // Arabic, so the mic listens in Arabic there and in English otherwise.
        // An empty box falls to Arabic, matching ResolveTarget's own empty
        // branch and the default Target. Evaluated once per press, so the
        // language cannot change under a running recording.
        private string DictationLanguage()
        {
            if (_config == null) return "ar";
            if (!_config.AutoTarget)
                return string.IsNullOrEmpty(_config.Target) ? "ar" : _config.Target;

            string text = _input == null ? "" : (_input.Text ?? "");
            if (text.Trim().Length == 0) return "ar";
            return ArabicText.ContainsArabic(text) ? "ar" : "en";
        }

        // The bundled model has an explicit language of its own. Once the user
        // picks Arabic or Urdu, the target and the text's script cannot change
        // it. Before any pick, a Persian target still shows the old guard; the
        // measured Persian accuracy is why the picker does not offer it.
        private string WhisperLanguage()
        {
            string code = _config == null ? "" : (_config.WhisperLanguage ?? "");
            code = code.Trim();
            foreach (string language in WhisperLanguages)
            {
                if (string.Equals(code, language, StringComparison.OrdinalIgnoreCase))
                    return language;
            }
            if (BlockedWhisperLanguage(code)) return "fa";
            if (code.Length == 0 && BlockedWhisperLanguage(DictationLanguage())) return "fa";
            return DefaultWhisperLanguage;
        }

        // The bundled small model is kept for Arabic and Urdu. Persian measured
        // 58.9% word error on the FLEURS clips, against 20.8% for Arabic and
        // 34.4% for Urdu, so it is blocked instead of merely labelled: a press
        // would insert wrong-language text and cost the recording.
        private const string PersianBlockedHint =
            "Persian is blocked: 58.9% word error on test clips";

        private static bool BlockedWhisperLanguage(string code)
        {
            string tag = (code ?? "").Trim().ToLowerInvariant();
            return tag == "fa" || tag.StartsWith("fa-", StringComparison.Ordinal);
        }

        private bool WhisperChosen()
        {
            return _config != null &&
                string.Equals(_config.DictationRecognizer, WhisperChoice, StringComparison.OrdinalIgnoreCase);
        }

        private void SetWhisperRecognizer()
        {
            if (_config != null)
            {
                _config.DictationRecognizer = WhisperChoice;
                _config.Save();
            }
            UpdateDictationButtons();
        }

        private void ToggleDictation()
        {
            if (WhisperChosen())
            {
                ToggleWhisper();
                return;
            }

            if (_dictation == null)
            {
                _dictation = new DictationEngine();
                _dictation.TextReady += InsertDictatedText;
                _dictation.Problem += DictationProblem;
            }

            if (_dictation.Running)
            {
                _dictation.Stop();
                _status.Text = "Dictation stopped.";
                _status.Foreground = Ui.Muted;
                UpdateDictationButtons();
                return;
            }

            RecognizerInfo info = SelectedRecognizer();
            if (info == null)
            {
                _status.Text = "No speech recognizer is installed on this PC.";
                _status.Foreground = Ui.WarnBrush;
                UpdateDictationButtons();
                return;
            }

            // Otherwise the recognizer hears Qalam's own playback and types it back.
            try { SpeechService.Stop(); }
            catch { }

            _dictation.Start(info);
            if (_dictation.Running)
            {
                _status.Text = "Listening in " + DictationEngine.Describe(info) + " \u2014 speak, then press Stop.";
                _status.Foreground = Ui.WarnBrush;
                _input.Focus();
            }
            UpdateDictationButtons();
        }

        private void DictationProblem(string message)
        {
            Logger.Write("dictation: " + message);
            _status.Text = "Dictation stopped: " + message;
            _status.Foreground = Ui.ErrorBrush;
            UpdateDictationButtons();
        }

        private void ToggleWhisper()
        {
            string language = WhisperLanguage();
            if (BlockedWhisperLanguage(language))
            {
                _status.Text = "Persian is blocked for the local model: 58.9% word error on test clips.";
                _status.Foreground = Ui.WarnBrush;
                UpdateDictationButtons();
                return;
            }

            if (!WhisperDictation.Installed())
            {
                // First press on a clean machine: fetch the engine and model.
                // Nothing is recorded until the files are actually present.
                StartWhisperDownload();
                return;
            }

            if (_whisper == null)
            {
                _whisper = new WhisperDictation();
                _whisper.TextReady += WhisperText;
                _whisper.Problem += DictationProblem;
                _whisper.Finished += WhisperFinished;
            }

            if (_whisper.Running)
            {
                // Already transcribing: the capture is closed, so there is
                // nothing left to stop. The button is disabled for this.
                if (!_whisper.Recording) return;

                // Stopping is asynchronous: the transcript can take a while.
                _whisper.Stop();
                _status.Text = "Transcribing\u2026";
                _status.Foreground = Ui.Muted;
                UpdateDictationButtons();
                return;
            }

            // Otherwise the microphone hears Qalam's own playback.
            try { SpeechService.Stop(); }
            catch { }

            _whisper.Start(language);
            if (_whisper.Running)
            {
                _status.Text = "Listening in " + LanguageCatalog.NameOf(language)
                    + " \u2014 speak, then press Stop.";
                _status.Foreground = Ui.WarnBrush;
                _input.Focus();
            }
            UpdateDictationButtons();
        }

        // One-time setup for the local engine: about 198 MB, off the UI thread,
        // reported in the status line. Safe to call twice; the second call only
        // observes the first.
        private void StartWhisperDownload()
        {
            if (_whisperDownloading) return;
            if (WhisperDictation.Installed()) return;

            _whisperDownloading = true;
            _status.Text = "Downloading the Whisper engine and model\u2026";
            _status.Foreground = Ui.WarnBrush;
            UpdateDictationButtons();

            WhisperSetup.Begin(
                delegate(string text)
                {
                    _status.Text = text;
                    _status.Foreground = Ui.WarnBrush;
                },
                delegate(bool ok, string message)
                {
                    _whisperDownloading = false;
                    _status.Text = message;
                    _status.Foreground = ok ? Ui.Muted : Ui.ErrorBrush;
                    UpdateDictationButtons();
                });
        }

        // Insert first, then describe it: Finished fires after Problem on a
        // failed run, so the success message must not live there.
        private void WhisperText(string text)
        {
            InsertDictatedText(text);
            _status.Text = "Dictated.";
            _status.Foreground = Ui.Muted;
        }

        private void WhisperFinished()
        {
            UpdateDictationButtons();
        }

        // Width of the outline button carrying its longest label, in DIPs. The
        // template pads 9 px either side and draws a 1 px border; the remainder
        // is slack for font rounding, so "Transcribing\u2026" cannot clip or
        // resize the button it sits in.
        private static double WidestDictateWidth(double fontSize, FontWeight weight)
        {
            TextBlock probe = new TextBlock();
            probe.Text = "Transcribing\u2026";
            probe.FontFamily = new FontFamily("Segoe UI");
            probe.FontSize = fontSize;
            probe.FontWeight = weight;
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Ceiling(probe.DesiredSize.Width) + 24;
        }

        private void UpdateDictationButtons()
        {
            if (_dictateButton == null) return;

            // A download owns the row until it finishes: dictation cannot start
            // without the files, so the button must not look ready.
            if (_whisperDownloading)
            {
                _dictateButton.Content = "Downloading\u2026";
                _dictateButton.Foreground = Ui.Muted;
                _dictateButton.IsEnabled = false;
                _dictateButton.Cursor = Cursors.Arrow;
                _dictateButton.ToolTip = "Fetching the local engine and model";
                if (_dictatePicker != null)
                {
                    _dictatePicker.Content = "Whisper  \u25be";
                    _dictatePicker.IsEnabled = false;
                }
                if (_whisperLanguageButton != null)
                {
                    _whisperLanguageButton.Visibility = Visibility.Visible;
                    _whisperLanguageButton.Content = LanguageCatalog.NameOf(WhisperLanguage()) + "  \u25be";
                    _whisperLanguageButton.IsEnabled = false;
                }
                if (_dictateHint != null)
                {
                    _dictateHint.Visibility = Visibility.Visible;
                    _dictateHint.Foreground = Ui.Faint;
                    _dictateHint.Text = "One-time download \u00b7 text is inserted, never sent";
                }
                return;
            }

            bool whisper = WhisperChosen();
            bool bundled = whisper && WhisperDictation.Installed();
            RecognizerInfo info = whisper ? null : SelectedRecognizer();
            bool running = whisper
                ? (_whisper != null && _whisper.Running)
                : (_dictation != null && _dictation.Running);

            // The local model keeps Running true while whisper-cli works, but
            // by then the microphone is closed and a press cannot stop it. So
            // that wait is a busy state, not a Stop button that does nothing.
            bool recording = whisper
                ? (_whisper != null && _whisper.Recording)
                : (_dictation != null && _dictation.Running);
            bool transcribing = running && !recording;

            // The bundled model listens in its own language. The target and the
            // text's script describe translation, not what the microphone hears.
            // Resolved once per press, so it cannot change under a recording.
            string language = WhisperLanguage();
            bool blocked = whisper && !running && BlockedWhisperLanguage(language);
            string name = whisper
                ? (bundled
                    ? (blocked
                        ? "Whisper \u00b7 " + LanguageCatalog.NameOf(language) + " (blocked)"
                        : "Whisper")
                    : "Whisper (needs download)")
                : (info == null ? "No recognizers" : DictationEngine.Describe(info));

            _dictateButton.Content = transcribing
                ? "Transcribing\u2026"
                : (recording ? "Stop" : "Dictate");
            _dictateButton.Foreground = transcribing || blocked
                ? Ui.Muted
                : (recording ? Ui.ErrorBrush : Ui.Gold);
            _dictateButton.IsEnabled = !transcribing && !blocked;
            _dictateButton.Cursor = transcribing || blocked ? Cursors.Arrow : Cursors.Hand;
            if (transcribing)
                _dictateButton.ToolTip = "The local model is still working through the recording";
            else if (blocked)
                _dictateButton.ToolTip = PersianBlockedHint;
            else if (recording)
                _dictateButton.ToolTip = "Stop dictation";
            else if (whisper)
                _dictateButton.ToolTip = bundled
                    ? "Dictate with the local model \u2014 text is inserted at the caret"
                    : "Download the local engine and model, about 198 MB";
            else
                _dictateButton.ToolTip = info == null
                    ? "No Windows speech recognizer is installed"
                    : "Dictate with " + DictationEngine.Describe(info)
                      + " \u2014 text is inserted at the caret";

            if (_dictatePicker != null)
            {
                _dictatePicker.Content = name + "  \u25be";
                _dictatePicker.IsEnabled = !running && (whisper || info != null);
            }
            if (_whisperLanguageButton != null)
            {
                _whisperLanguageButton.Visibility = whisper ? Visibility.Visible : Visibility.Collapsed;
                _whisperLanguageButton.Content = LanguageCatalog.NameOf(language) + "  \u25be";
                _whisperLanguageButton.IsEnabled = !running;
            }
            if (_dictateHint != null)
            {
                _dictateHint.Visibility = whisper || info != null ? Visibility.Visible : Visibility.Collapsed;
                _dictateHint.Foreground = blocked ? Ui.WarnBrush : Ui.Faint;
                _dictateHint.Text = blocked
                    ? PersianBlockedHint
                    : (whisper
                        ? "Batch dictation \u00b7 about 15\u201320 seconds per press"
                        : "Recognized on this PC \u00b7 text is inserted, never sent");
            }
        }

        private void InsertDictatedText(string text)
        {
            if (_input == null || string.IsNullOrEmpty(text)) return;

            string existing = _input.Text ?? "";
            int start = _input.SelectionStart;
            int length = _input.SelectionLength;
            if (start < 0 || start > existing.Length) start = existing.Length;
            if (length < 0 || start + length > existing.Length) length = existing.Length - start;

            string before = existing.Substring(0, start);

            // Utterances arrive one at a time, so join them the way a person
            // would: a space between words and phrases, none after punctuation.
            string insert = text;
            if (before.Length > 0 && !char.IsWhiteSpace(before[before.Length - 1]) &&
                insert.Length > 0 && !char.IsPunctuation(insert[0]))
                insert = " " + insert;

            // Assigning Text rebuilds the box and wipes its undo stack, so a bad
            // transcription could not be taken back. Replacing the selection is
            // an ordinary edit: one Ctrl+Z removes it, and the caret ends up
            // after the inserted text.
            _input.Select(start, length);
            _input.SelectedText = insert;
            _input.CaretIndex = start + insert.Length;
            _input.Focus();
            UpdatePlaceholder();
        }

        private ContextMenu BuildTargetMenu()
        {
            ContextMenu menu = new ContextMenu();
            menu.Background = Ui.Menu;
            menu.Foreground = Ui.Bright;
            menu.BorderBrush = Ui.InputBorder;

            MenuItem auto = new MenuItem();
            auto.Header = "Auto (Arabic \u21c4 English)";
            auto.Tag = "";
            auto.Click += delegate { SetTarget(""); };
            menu.Items.Add(auto);
            menu.Items.Add(new Separator());

            for (int i = 0; i < LanguageCatalog.Count; i++)
            {
                string code = LanguageCatalog.Code(i);
                string name = LanguageCatalog.Name(i);
                MenuItem item = new MenuItem();
                item.Header = name + "  (" + code + ")";
                item.Tag = code;
                item.Click += delegate { SetTarget(code); };
                menu.Items.Add(item);
            }

            menu.Opened += delegate
            {
                foreach (object entry in menu.Items)
                {
                    MenuItem item = entry as MenuItem;
                    if (item == null || item.Tag == null) continue;
                    string code = (string)item.Tag;
                    item.IsChecked = code.Length == 0
                        ? _config.AutoTarget
                        : (!_config.AutoTarget && string.Equals(_config.Target, code, StringComparison.OrdinalIgnoreCase));
                }
            };
            return menu;
        }

        private void OpenTargetMenu()
        {
            _targetMenu.PlacementTarget = _targetButton;
            _targetMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            _targetMenu.IsOpen = true;
        }

        private ContextMenu BuildProviderMenu()
        {
            ContextMenu menu = new ContextMenu();
            menu.Background = Ui.Menu;
            menu.Foreground = Ui.Bright;
            menu.BorderBrush = Ui.InputBorder;

            string[,] modes = new string[,]
            {
                { "auto", "Auto (local slang + online)" },
                { "online", "Online only" },
                { "offline", "Offline only (Ollama)" }
            };
            for (int i = 0; i < modes.GetLength(0); i++)
            {
                string mode = modes[i, 0];
                MenuItem item = new MenuItem();
                item.Header = modes[i, 1];
                item.Tag = mode;
                item.Click += delegate { SetTranslationMode(mode); };
                menu.Items.Add(item);
            }
            menu.Opened += delegate
            {
                foreach (object entry in menu.Items)
                {
                    MenuItem item = entry as MenuItem;
                    if (item == null) continue;
                    item.IsChecked = string.Equals((string)item.Tag, _config.TranslationMode,
                        StringComparison.OrdinalIgnoreCase);
                }
            };
            return menu;
        }

        private void OpenProviderMenu()
        {
            _providerMenu.PlacementTarget = _providerButton;
            _providerMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            _providerMenu.IsOpen = true;
        }

        private ContextMenu BuildThemeMenu()
        {
            ContextMenu menu = new ContextMenu();
            menu.Background = Ui.Menu;
            menu.Foreground = Ui.Bright;
            menu.BorderBrush = Ui.InputBorder;

            string[,] themes = new string[,]
            {
                { "system", "System (follow Windows)" },
                { "light", "Light" },
                { "sepia", "Sepia" },
                { "dark", "Dark" }
            };
            for (int i = 0; i < themes.GetLength(0); i++)
            {
                string mode = themes[i, 0];
                MenuItem item = new MenuItem();
                item.Header = themes[i, 1];
                item.Tag = mode;
                item.Click += delegate { SetTheme(mode); };
                menu.Items.Add(item);
            }
            menu.Opened += delegate
            {
                foreach (object entry in menu.Items)
                {
                    MenuItem item = entry as MenuItem;
                    if (item == null) continue;
                    item.IsChecked = string.Equals((string)item.Tag, _config.Theme,
                        StringComparison.OrdinalIgnoreCase);
                }
            };
            return menu;
        }

        private void OpenThemeMenu()
        {
            _themeMenu.PlacementTarget = _themeButton;
            _themeMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            _themeMenu.IsOpen = true;
        }

        private void SetTheme(string mode)
        {
            _config.Theme = ThemeManager.Normalize(mode);
            _config.Save();
            ThemeManager.Apply(_config.Theme);
            UpdateThemeButton();
            _status.Text = "Theme set to " + ThemeManager.DisplayName(_config.Theme) + ".";
            _status.Foreground = Ui.Muted;
        }

        private void UpdateThemeButton()
        {
            if (_themeButton == null) return;
            _themeButton.Content = ThemeManager.DisplayName(_config.Theme) + "  \u25be";
            _themeButton.ToolTip = string.Equals(_config.Theme, ThemeManager.SystemTheme, StringComparison.OrdinalIgnoreCase)
                ? "Theme: System follows the Windows app theme"
                : "Theme: " + ThemeManager.DisplayName(_config.Theme);
        }

        private void SetTranslationMode(string mode)
        {
            _config.TranslationMode = TranslationService.NormalizeMode(mode);
            _config.Save();
            _translator.ConfigureProvider(_config.LocalModelEnabled, _config.LocalModelEndpoint,
                _config.LocalModelName, _config.TranslationMode);
            UpdateProviderButton();
            _status.Text = _config.TranslationMode == "offline"
                ? "Offline mode: translations stay on this device."
                : (_config.TranslationMode == "online" ? "Online mode selected." : "Auto mode selected.");
            _status.Foreground = Ui.Muted;
        }

        private void UpdateProviderButton()
        {
            string label = _config.TranslationMode == "offline" ? "Offline"
                : (_config.TranslationMode == "online" ? "Online" : "Auto");
            _providerButton.Content = label + "  \u25be";
        }

        private void SetTarget(string code)
        {
            _config.AutoTarget = string.IsNullOrEmpty(code);
            if (!string.IsNullOrEmpty(code)) _config.Target = code;
            _config.Save();
            UpdateTargetButton();
            // The dictation row names the language the mic will use, so it has
            // to follow a target change, including into Persian.
            UpdateDictationButtons();
        }

        private void SwapLanguages()
        {
            if (_busy) return;

            TranslationResult current = _currentResult;
            string translated = current == null ? "" : (current.Translation ?? "").Trim();
            string source = current == null ? "" : (current.Detected ?? "").Trim();
            string target = current == null ? "" : (current.Target ?? "").Trim();
            if (translated.Length == 0 || source.Length == 0 || target.Length == 0)
            {
                _status.Text = "Translate a passage first, then swap languages.";
                _status.Foreground = Ui.WarnBrush;
                return;
            }
            if (current.TashkeelOnly || !string.IsNullOrEmpty(current.Error))
            {
                _status.Text = "Swap is available after a translation.";
                _status.Foreground = Ui.WarnBrush;
                return;
            }
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            {
                _status.Text = "The passage is already in the target language.";
                _status.Foreground = Ui.WarnBrush;
                return;
            }

            string original = current.SourceText ?? "";

            // The old source becomes the new target. Auto mode only knows
            // Arabic and English, so it cannot express the reversed pair.
            _config.AutoTarget = false;
            _config.Target = source;
            _config.Save();
            UpdateTargetButton();
            UpdateDictationButtons();

            _input.Text = translated;
            UpdatePlaceholder();
            _input.Focus();

            // Move both texts immediately, exactly as the two boxes would
            // swap. The real reversed translation replaces this result when
            // the network call lands.
            TranslationResult swapped = new TranslationResult();
            swapped.SourceText = translated;
            swapped.Translation = original;
            swapped.Detected = target;
            swapped.Target = source;
            swapped.AutoTarget = false;
            swapped.MaxChars = _config.MaxChars;
            _currentResult = swapped;
            _lastTranslation = original;
            ShowResult(swapped);
            _status.Text = "Swapped to " + target.ToUpperInvariant() + " \u2192 " + source.ToUpperInvariant() + ".";
            _status.Foreground = Ui.Muted;

            Translate();
        }

        private void UpdateTargetButton()
        {
            string label;
            if (_config.AutoTarget) label = "Auto  \u21c4  Arabic/English";
            else label = LanguageName(_config.Target);
            _targetButton.Content = label + "  \u25be";
        }

        private string ResolveTarget(string text)
        {
            if (_config.AutoTarget)
                return ArabicText.ContainsArabic(text) ? "en" : "ar";
            return string.IsNullOrEmpty(_config.Target) ? "ar" : _config.Target;
        }

        private async void ImproveWording()
        {
            if (_busy) return;
            string text = _input.Text == null ? "" : _input.Text.Trim();
            if (text.Length == 0)
            {
                _status.Text = "Type or paste text first.";
                _status.Foreground = Ui.WarnBrush;
                _input.Focus();
                return;
            }

            _wordingButton.IsEnabled = false;
            _status.Text = "Looking for more natural wording\\u2026";
            _status.Foreground = Ui.WarnBrush;
            try
            {
                string language = Colloquial.DetectLanguage(text);
                if (string.IsNullOrEmpty(language))
                    language = ArabicText.ContainsArabic(text) ? "ar" : "en";
                string context = _currentResult != null &&
                    string.Equals(_currentResult.SourceText, text, StringComparison.Ordinal)
                    ? _currentResult.Translation : "";
                TranslationOutcome outcome = await _translator.SuggestWordingAsync(text, language, context);
                if (outcome == null || string.IsNullOrEmpty(outcome.Text))
                {
                    _status.Text = "No wording suggestion available. Start Ollama and install a local model, or use Translate.";
                    _status.Foreground = Ui.WarnBrush;
                    return;
                }
                _wordingText.Text = outcome.Text;
                _wordingCard.Visibility = Visibility.Visible;
                _status.Text = "Suggested more natural wording.";
                _status.Foreground = Ui.Muted;
            }
            catch (Exception ex)
            {
                Logger.Write("improve wording: " + ex.Message);
                _status.Text = "Wording suggestion failed.";
                _status.Foreground = Ui.ErrorBrush;
            }
            finally
            {
                _wordingButton.IsEnabled = true;
            }
        }

        private void UseWording()
        {
            if (string.IsNullOrEmpty(_wordingText.Text)) return;
            _input.Text = _wordingText.Text;
            _wordingCard.Visibility = Visibility.Collapsed;
            FocusInput();
        }

        private async void Translate()
        {
            if (_busy) return;
            string text = _input.Text == null ? "" : _input.Text.Trim();
            if (text.Length == 0)
            {
                _status.Text = "Type or paste text first.";
                _status.Foreground = Ui.WarnBrush;
                _input.Focus();
                return;
            }

            bool truncated = false;
            if (text.Length > _config.MaxChars)
            {
                text = text.Substring(0, _config.MaxChars);
                truncated = true;
            }

            int request = ++_requestId;
            _busy = true;
            _translateButton.IsEnabled = false;
            _status.Text = "Translating\u2026";
            _status.Foreground = Ui.WarnBrush;
            _tashkeelCard.Visibility = Visibility.Collapsed;
            ClearTashkeel();
            _grammarCard.Visibility = Visibility.Collapsed;
            if (_lexiconCard != null) _lexiconCard.Visibility = Visibility.Collapsed;
            string target = ResolveTarget(text);
            _langPair.Text = (ArabicText.ContainsArabic(text) ? "AR" : "\u2026") + "  \u2192  " + target.ToUpperInvariant();
            bool offlineMode = string.Equals(_config.TranslationMode, "offline", StringComparison.OrdinalIgnoreCase);

            // View in App opens with the popup's paragraph in the result. Keep
            // using it while the input still matches the text it came from.
            string context = _currentResult != null &&
                string.Equals(_currentResult.SourceText, text, StringComparison.Ordinal)
                ? (_currentResult.Context ?? "") : "";

            try
            {
                TranslationOutcome outcome = await _translator.TranslateAsync(text, target, context);
                if (request != _requestId) return;

                TranslationResult result = new TranslationResult();
                result.SourceText = text;
                result.Translation = outcome == null ? "" : outcome.Text;
                result.Detected = outcome == null ? null : outcome.Detected;
                result.Engine = outcome == null ? null : outcome.Engine;
                result.Target = target;
                result.AutoTarget = _config.AutoTarget;
                result.MaxChars = _config.MaxChars;
                result.Truncated = truncated;
                result.Context = context;
                _currentResult = result;
                _lastTranslation = result.Translation ?? "";
                if (_onResult != null) _onResult(result);

                ShowResult(result);
                ShowLexicon(text, result.Detected, result.Translation);
                if (!string.IsNullOrEmpty(result.Translation))
                {
                    HistoryStore.Add(ToHistoryEntry(result));
                    _status.Text = truncated ? "Translated (first " + _config.MaxChars + " characters)" :
                        (result.Engine == "phrasebook" ? "Translated \u00b7 colloquial meaning" :
                        (result.Engine == "local" ? "Translated \u00b7 slang register preserved on this device" :
                        (result.Engine == "local-context" ? "Translated \u00b7 context resolved on this device" :
                        (result.Engine == "offline" ? "Translated \u00b7 offline on this device" : "Translated"))));
                    _status.Foreground = Ui.Muted;
                    Task<GrammarInfo> grammarTask = IsSingleWord(text) && !string.IsNullOrEmpty(result.Detected)
                        ? _grammar.LookupAsync(text, result.Detected, !offlineMode) : null;
                    await ShowTranscriptionAsync(text, result, request);
                    if (grammarTask != null)
                    {
                        GrammarInfo grammar = await grammarTask;
                        if (request == _requestId)
                        {
                            if (grammar != null) ShowGrammar(grammar);
                            else if (offlineMode) ShowCachedGrammar(text, request);
                        }
                    }
                    else if (offlineMode)
                    {
                        ShowCachedGrammar(text, request);
                    }
                }
                else
                {
                    _status.Text = "The service returned no translation.";
                    _status.Foreground = Ui.WarnBrush;
                    ShowCachedGrammar(text, request);
                }
            }
            catch (Exception ex)
            {
                if (request != _requestId) return;
                Logger.Write("main translate: " + ex.Message);
                _status.Text = FriendlyError(ex);
                _status.Foreground = Ui.ErrorBrush;
                ShowCachedGrammar(text, request);
            }
            finally
            {
                if (request == _requestId)
                {
                    _busy = false;
                    _translateButton.IsEnabled = true;
                }
            }
        }

        private void ResetResult()
        {
            // Cancel any translation, grammar, or transcription still in flight
            // so a late response cannot put the old output back on screen.
            _requestId++;
            _busy = false;
            if (_translateButton != null) _translateButton.IsEnabled = true;

            _currentResult = null;
            _lastTranslation = "";
            _sourceSpeechText = "";
            _sourceSpeechLang = "";
            _translationSpeechText = "";
            _translationSpeechLang = "";
            _transcriptionKind = "";
            _transcriptionSpeech = "";
            _transcriptionSpeechLang = "";

            if (_translation != null) _translation.Text = "";
            if (_sourceText != null) _sourceText.Text = "";
            if (_langPair != null) _langPair.Text = "";
            ClearTashkeel();
            if (_grammarText != null) _grammarText.Text = "";
            if (_lexiconText != null) _lexiconText.Text = "";
            if (_lexiconCredit != null) _lexiconCredit.Text = "";
            if (_wordingText != null) _wordingText.Text = "";
            if (_copyButton != null) _copyButton.IsEnabled = false;
            if (_sourceListenButton != null) _sourceListenButton.IsEnabled = false;
            if (_translationListenButton != null) _translationListenButton.IsEnabled = false;

            if (_resultCard != null) _resultCard.Visibility = Visibility.Collapsed;
            if (_tashkeelCard != null) _tashkeelCard.Visibility = Visibility.Collapsed;
            if (_grammarCard != null) _grammarCard.Visibility = Visibility.Collapsed;
            if (_lexiconCard != null) _lexiconCard.Visibility = Visibility.Collapsed;
            if (_wordingCard != null) _wordingCard.Visibility = Visibility.Collapsed;
            if (_status != null)
            {
                _status.Text = "";
                _status.Foreground = Ui.Muted;
            }
            UpdateStarButtons();
            ListenControl.ResetAll();
        }

        private void ShowResult(TranslationResult result)
        {
            ListenControl.ResetAll();
            if (_tashkeelCard != null) _tashkeelCard.Visibility = Visibility.Collapsed;
            ClearTashkeel();
            _resultCard.Visibility = Visibility.Visible;
            _contextBadge.Visibility = string.IsNullOrEmpty(result.Context)
                ? Visibility.Collapsed : Visibility.Visible;
            _contextTip.Text = string.IsNullOrEmpty(result.Context)
                ? "The paragraph around the selection was sent as context."
                : "The paragraph around the selection was sent as context:\n\n" + result.Context.Trim();
            if (_lexiconCard != null) _lexiconCard.Visibility = Visibility.Collapsed;
            _sourceText.Text = result.SourceText ?? "";
            UpdateSourceLineVisibility();
            _langPair.Text = (string.IsNullOrEmpty(result.Detected) ? "?" : result.Detected.ToUpperInvariant())
                + "  →  " + (result.Target == null ? "?" : result.Target.ToUpperInvariant());
            bool rtl = IsRtl(result.Target);
            _translation.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            _translation.TextAlignment = rtl ? TextAlignment.Right : TextAlignment.Left;
            _translation.FontFamily = rtl ? new FontFamily("Segoe UI") : new FontFamily("Segoe UI");
            _copyButton.IsEnabled = !string.IsNullOrEmpty(result.Translation);

            _sourceSpeechText = result.SourceText ?? "";
            _sourceSpeechLang = SpeechLanguage.Resolve(_sourceSpeechText, result.Detected);
            if (_sourceListenButton != null) _sourceListenButton.IsEnabled = !string.IsNullOrEmpty(_sourceSpeechText) && !string.IsNullOrEmpty(_sourceSpeechLang);

            _translationSpeechText = result.Translation ?? "";
            _translationSpeechLang = SpeechLanguage.Resolve(_translationSpeechText, result.Target);
            SpokenText.Render(_translation, _translationSpeechText, _translationSpeechLang);
            if (_translationListenButton != null) _translationListenButton.IsEnabled = !string.IsNullOrEmpty(_translationSpeechText) && !string.IsNullOrEmpty(_translationSpeechLang);
            UpdateStarButtons();
            SpeechService.Prewarm(_translationSpeechText, _translationSpeechLang);
        }
        private void ShowCachedGrammar(string text, int request)
        {
            if (!IsSingleWord(text)) return;
            GrammarInfo cached = _grammar.LookupCached(text);
            if (cached != null && request == _requestId) ShowGrammar(cached);
        }

        private void ShowGrammar(GrammarInfo info)
        {
            if (info == null || !info.HasContent)
            {
                _grammarCard.Visibility = Visibility.Collapsed;
                return;
            }
            string title = "GRAMMAR  \u00b7  " + info.Language.ToUpperInvariant();
            if (!string.IsNullOrEmpty(info.PartOfSpeech)) title += "  \u00b7  " + info.PartOfSpeech.ToUpperInvariant();
            if (info.FromCache) title += "  \u00b7  CACHED";
            _grammarTitle.Text = title;
            // The card mixes English labels with Arabic forms; keep it LTR so the
            // bullets and label order stay stable.
            _grammarText.Text = GrammarText.Summary(info);
            _grammarText.FlowDirection = FlowDirection.LeftToRight;
            _grammarText.TextAlignment = TextAlignment.Left;
            _grammarCard.Visibility = Visibility.Visible;
        }

        private void ShowLexicon(string text, string detected, string context)
        {
            if (_lexiconCard == null) return;
            if (!IsSingleWord(text))
            {
                _lexiconCard.Visibility = Visibility.Collapsed;
                return;
            }

            LexiconInfo info = LexiconService.Shared.Lookup(text, detected, context);
            if (info == null || !info.HasContent)
            {
                _lexiconCard.Visibility = Visibility.Collapsed;
                return;
            }

            _lexiconTitle.Text = LexiconText.Title(info);
            _lexiconText.Text = LexiconText.Summary(info);
            _lexiconText.FlowDirection = FlowDirection.LeftToRight;
            _lexiconText.TextAlignment = TextAlignment.Left;
            string credit = "Sources: " + info.Sources;
            if (!string.IsNullOrEmpty(info.Context))
                credit = "Ranked for \u201c" + info.Context + "\u201d  \u00b7  " + credit;
            _lexiconCredit.Text = credit;
            _lexiconCard.Visibility = Visibility.Visible;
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

        private async void RefreshTranscription(TranslationResult result)
        {
            try { await ShowTranscriptionAsync(result.SourceText ?? "", result, _requestId); }
            catch (Exception ex) { Logger.Write("main transcription: " + ex.Message); }
        }

        private async Task ShowTranscriptionAsync(string source, TranslationResult result, int request)
        {
            string transcription = null;
            string kind = null;
            string role = null;
            string speech = null;
            string speechLang = null;
            if (ArabicText.ContainsArabic(source) &&
                (string.Equals(result.Detected, "ar", StringComparison.OrdinalIgnoreCase) || result.Detected == null))
            {
                transcription = source;
                kind = "TASHKEEL";
                role = "SOURCE";
                speech = source;
                speechLang = "ar";
            }
            else if (!string.IsNullOrEmpty(result.Translation) && ArabicText.ContainsArabic(result.Translation))
            {
                transcription = result.Translation;
                kind = "TASHKEEL";
                role = "TRANSLATION";
                speech = result.Translation;
                speechLang = "ar";
            }
            else if (ChineseText.ContainsHan(source) &&
                     (ChineseText.IsChineseLanguage(result.Detected) || result.Detected == null))
            {
                transcription = source;
                kind = "PINYIN";
                role = "SOURCE";
                speech = source;
                speechLang = "zh-CN";
            }
            else if (!string.IsNullOrEmpty(result.Translation) && ChineseText.ContainsHan(result.Translation))
            {
                transcription = result.Translation;
                kind = "PINYIN";
                role = "TRANSLATION";
                speech = result.Translation;
                speechLang = "zh-CN";
            }

            if (string.IsNullOrEmpty(transcription))
            {
                _tashkeelCard.Visibility = Visibility.Collapsed;
                ClearTashkeel();
                return;
            }

            try
            {
                string shown = kind == "PINYIN"
                    ? await Task.Run(() => _tashkeel.Pinyin(transcription))
                    : await Task.Run(() => _tashkeel.Diacritize(transcription));
                if (request != _requestId) return;
                if (string.IsNullOrEmpty(shown))
                {
                    _tashkeelCard.Visibility = Visibility.Collapsed;
                    ClearTashkeel();
                    return;
                }

                // Same worker output the pop-up shows; no separate romanizer.
                string romanized = null;
                if (kind == "TASHKEEL")
                {
                    try { romanized = await Task.Run(() => _tashkeel.Transliterate(transcription)); }
                    catch (Exception ex) { Logger.Write("main transliteration: " + ex.Message); }
                    if (request != _requestId) return;
                }

                ShowTashkeelCard(kind, role, shown, speech, speechLang, romanized);
            }
            catch (Exception ex)
            {
                Logger.Write("main transcription: " + ex.Message);
                if (request == _requestId)
                {
                    _tashkeelCard.Visibility = Visibility.Collapsed;
                    ClearTashkeel();
                }
            }
        }

        // Shared by a fresh analysis and by View in App, which hands over what
        // the pop-up already rendered.
        private void ShowTashkeelCard(string kind, string role, string shown,
                                      string speech, string speechLang, string romanized)
        {
            string cardKind = string.IsNullOrEmpty(kind) ? "TASHKEEL" : kind;
            bool rightToLeft = cardKind == "TASHKEEL";
            _transcriptionKind = cardKind;
            _transcriptionSpeech = speech ?? "";
            _transcriptionSpeechLang = string.IsNullOrEmpty(speechLang) ? "ar" : speechLang;

            // The source line is already in the text box, so write the tashkeel
            // there. A card would only repeat the same sentence.
            bool inPlace = rightToLeft &&
                string.Equals(role, "SOURCE", StringComparison.OrdinalIgnoreCase) &&
                _input != null && !string.IsNullOrEmpty(shown) &&
                string.Equals((_input.Text ?? "").Trim(), (speech ?? "").Trim(), StringComparison.Ordinal);
            if (inPlace)
            {
                string original = _input.Text ?? "";
                if (!string.Equals(original, shown, StringComparison.Ordinal))
                {
                    // Replace the selection, not Text: this keeps Ctrl + Z.
                    _input.SelectAll();
                    _input.SelectedText = shown;
                    _input.CaretIndex = _input.Text.Length;
                }
                ClearTashkeel();
                _tashkeelCard.Visibility = Visibility.Collapsed;
                // Keep the unvocalized text so the row's button can put it
                // back without depending on the undo stack.
                _originalInputText = string.Equals(original, shown, StringComparison.Ordinal)
                    ? "" : original;
                _sourceText.Text = shown;
                UpdateSourceLineVisibility();
                _sourceSpeechText = shown;
                if (string.IsNullOrEmpty(_sourceSpeechLang)) _sourceSpeechLang = "ar";
                ShowInlineTransliteration(romanized);
                return;
            }

            HideInlineTransliteration();
            _tashkeelTitle.Text = string.IsNullOrEmpty(role)
                ? cardKind
                : cardKind + "  \u00b7  " + role.ToUpperInvariant();
            _tashkeelText.Text = shown;
            _tashkeelText.FontSize = rightToLeft ? 20 : 17;
            _tashkeelText.LineHeight = rightToLeft ? 34 : 28;
            _tashkeelText.FlowDirection = rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            _tashkeelText.TextAlignment = rightToLeft ? TextAlignment.Right : TextAlignment.Left;
            _tashkeelRoman.Text = romanized ?? "";
            _tashkeelRoman.Visibility = string.IsNullOrEmpty(romanized)
                ? Visibility.Collapsed : Visibility.Visible;
            _tashkeelCard.Visibility = Visibility.Visible;
        }

        private void ClearTashkeel()
        {
            if (_tashkeelText != null) _tashkeelText.Text = "";
            if (_tashkeelRoman != null)
            {
                _tashkeelRoman.Text = "";
                _tashkeelRoman.Visibility = Visibility.Collapsed;
            }
            HideInlineTransliteration();
        }

        private void ShowInlineTransliteration(string romanized)
        {
            if (_inlineTransliteration == null) return;
            _inputRoman.Text = romanized ?? "";
            _inlineTransliteration.Visibility =
                !string.IsNullOrEmpty(romanized) || !string.IsNullOrEmpty(_originalInputText)
                ? Visibility.Visible : Visibility.Collapsed;
            UpdateRestoreVisibility();
        }

        private void HideInlineTransliteration()
        {
            _originalInputText = "";
            if (_restoreOriginalButton != null)
                _restoreOriginalButton.Visibility = Visibility.Collapsed;
            if (_inlineTransliteration == null) return;
            _inputRoman.Text = "";
            _inlineTransliteration.Visibility = Visibility.Collapsed;
        }

        private void UpdateRestoreVisibility()
        {
            if (_restoreOriginalButton == null) return;
            bool canRestore = _input != null && !string.IsNullOrEmpty(_originalInputText) &&
                !string.Equals(_input.Text ?? "", _originalInputText, StringComparison.Ordinal);
            _restoreOriginalButton.Visibility = canRestore
                ? Visibility.Visible : Visibility.Collapsed;
        }

        // Put back the text from before the in-place tashkeel. Like the
        // vocalization itself, this keeps the undo stack intact.
        private void RestoreOriginalText()
        {
            if (_input == null || string.IsNullOrEmpty(_originalInputText)) return;
            string original = _originalInputText;
            string roman = _inputRoman == null ? "" : _inputRoman.Text;
            _originalInputText = "";
            if (!string.Equals(_input.Text ?? "", original, StringComparison.Ordinal))
            {
                _input.SelectAll();
                _input.SelectedText = original;
                _input.CaretIndex = _input.Text.Length;
            }
            // The text change hides the row; keep the romanization and drop
            // only the restore control.
            ShowInlineTransliteration(roman);
        }

        // The result card shows the source only when the text box does not
        // already hold it. The same sentence must not appear twice.
        private void UpdateSourceLineVisibility()
        {
            if (_sourceText == null || _input == null) return;
            string source = (_sourceText.Text ?? "").Trim();
            string typed = (_input.Text ?? "").Trim();
            // A long translation sends only its first MaxChars to the service,
            // so the source can be a prefix of the text box. That is still the
            // same text the user can see above, cut at the limit.
            bool shownAbove = string.Equals(source, typed, StringComparison.Ordinal) ||
                (typed.Length > source.Length && typed.StartsWith(source, StringComparison.Ordinal));
            // The source text and its Listen button share one row, so hide the
            // row as a whole. A match must not leave a lone button behind.
            Visibility visibility = source.Length > 0 && !shownAbove
                ? Visibility.Visible : Visibility.Collapsed;
            _sourceText.Visibility = visibility;
            if (_sourceRow != null) _sourceRow.Visibility = visibility;
        }

        private void StudyCurrent()
        {
            if (_currentResult == null) return;
            int added = StudyStore.Add(ToHistoryEntry(_currentResult));
            _status.Text = added > 0 ? "Added to study." : "Already in study.";
            _status.Foreground = Ui.Muted;
            StudyWindow.ShowWindow();
        }

        private void CopyTranslation()
        {
            try
            {
                if (!string.IsNullOrEmpty(_lastTranslation)) Clipboard.SetText(_lastTranslation);
                _status.Text = "Copied translation.";
                _status.Foreground = Ui.Muted;
            }
            catch (Exception ex)
            {
                Logger.Write("main copy: " + ex.Message);
                _status.Text = "Clipboard is busy; try again.";
                _status.Foreground = Ui.WarnBrush;
            }
        }

        private void CopyTashkeel()
        {
            try
            {
                if (!string.IsNullOrEmpty(_tashkeelText.Text)) Clipboard.SetText(_tashkeelText.Text);
                _status.Text = _transcriptionKind == "PINYIN" ? "Copied Pinyin." : "Copied Tashkeel.";
                _status.Foreground = Ui.Muted;
            }
            catch (Exception ex)
            {
                Logger.Write("main tashkeel copy: " + ex.Message);
                _status.Text = "Clipboard is busy; try again.";
                _status.Foreground = Ui.WarnBrush;
            }
        }

        private async void SpeakTashkeel()
        {
            if (string.IsNullOrEmpty(_tashkeelText.Text)) return;
            try
            {
                _status.Text = "Loading audio\u2026";
                _status.Foreground = Ui.Muted;
                string speech = string.IsNullOrEmpty(_transcriptionSpeech) ? _tashkeelText.Text : _transcriptionSpeech;
                await SpeechService.SpeakAsync(speech, _transcriptionSpeechLang);
                _status.Text = "";
            }
            catch (Exception ex)
            {
                Logger.Write("main tts: " + ex.Message);
                _status.Text = "Audio unavailable.";
                _status.Foreground = Ui.WarnBrush;
            }
        }

        private static HistoryEntry ToHistoryEntry(TranslationResult result)
        {
            HistoryEntry entry = new HistoryEntry();
            entry.Source = result.SourceText;
            entry.Translation = result.Translation;
            entry.Detected = result.Detected;
            entry.Target = result.Target;
            entry.Time = DateTime.Now;
            return entry;
        }

        private static bool IsRtl(string code)
        {
            return string.Equals(code, "ar", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(code, "fa", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(code, "ur", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(code, "he", StringComparison.OrdinalIgnoreCase);
        }

        private static string LanguageName(string code)
        {
            return string.IsNullOrEmpty(code) ? "Arabic" : LanguageCatalog.NameOf(code);
        }

        private static string FriendlyError(Exception ex)
        {
            if (ex == null) return "Translation failed.";
            string message = ex.Message == null ? "" : ex.Message.Trim();
            if (message.Length > 180) message = message.Substring(0, 177) + "\u2026";
            return message.Length == 0 ? "Translation failed." : message;
        }

        private static ImageSource LoadWindowIcon()
        {
            try
            {
                string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
                using (Drawing.Icon icon = Drawing.Icon.ExtractAssociatedIcon(exe))
                {
                    if (icon == null) return null;
                    BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                        icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    source.Freeze();
                    return source;
                }
            }
            catch
            {
                return null;
            }
        }

        private async void SpeakMain(string text, string language)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(language)) return;
            try
            {
                _status.Text = "Loading audio…";
                _status.Foreground = Ui.Muted;
                await SpeechService.SpeakAsync(text, language);
                _status.Text = "";
            }
            catch (Exception ex)
            {
                Logger.Write("main tts: " + ex.Message);
                _status.Text = "Audio unavailable.";
                _status.Foreground = Ui.WarnBrush;
            }
        }
    }
}
