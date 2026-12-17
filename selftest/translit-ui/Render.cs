// Temporary harness: loads the installed Qalam.exe, asks its own TashkeelClient
// for the audit sentence, and renders the real popup card to PNG.
using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class RenderAudit
{
    private const string Spaced =
        "وجدت عملًا مع فريديكس أيضًا سأكون مساعدًا في الشحن خلال الشتاء";
    private const string Pasted =
        "وجدت عملًا مع فريديكس أيضًاسأكون مساعدًا في الشحن خلال الشتاء";
    private const string Expected =
        "Wajadat 'amalan ma'a fraydaykas ay\u1E0Dan sa'akoonu musaa'idan " +
        "feesh-Sha\u1E25ni khilaal ash-Shitaa'";

    [STAThread]
    private static int Main(string[] args)
    {
        string installed = args[0];
        string output = args[1];
        Directory.CreateDirectory(output);

        Assembly asm = Assembly.LoadFrom(installed);
        Application app = new Application();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string python = Path.Combine(local, "Qalam", "tashkeel", ".venv", "Scripts", "python.exe");
        string script = Path.Combine(local, "Qalam", "tashkeel", "tashkeel_server.py");

        Type clientType = asm.GetType("Qalam.TashkeelClient", true);
        object client = Activator.CreateInstance(clientType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, new object[] { python, script }, null);
        MethodInfo diacritize = clientType.GetMethod("Diacritize", new[] { typeof(string) });
        MethodInfo transliterate = clientType.GetMethod("Transliterate", new[] { typeof(string) });

        Type resultType = asm.GetType("Qalam.TranslationResult", true);
        Type popupType = asm.GetType("Qalam.PopupWindow", true);
        FieldInfo line = popupType.GetField("_transliteration",
            BindingFlags.Instance | BindingFlags.NonPublic);
        MethodInfo prepare = popupType.GetMethod("PrepareForRender");
        MethodInfo showTashkeel = popupType.GetMethod("ShowTashkeel",
            new[] { typeof(string), typeof(string), typeof(string) });

        int failures = 0;
        StringBuilder report = new StringBuilder();
        using (TextWriter log = new StreamWriter(Path.Combine(output, "render.log"), false,
                   new UTF8Encoding(false)))
        {
            foreach (string[] pair in new[]
            {
                new[] { "spaced", Spaced },
                new[] { "missing-space", Pasted },
            })
            {
                string vocalized = (string)diacritize.Invoke(client, new object[] { pair[1] });
                string roman = (string)transliterate.Invoke(client, new object[] { pair[1] });

                object result = Activator.CreateInstance(resultType, true);
                Set(resultType, result, "SourceText", pair[1]);
                Set(resultType, result, "Translation",
                    "I found work with Freelancers as an assistant in shipping during the winter.");
                Set(resultType, result, "Detected", "ar");
                Set(resultType, result, "Target", "en");
                Set(resultType, result, "MaxChars", 600);

                Window popup = (Window)Activator.CreateInstance(popupType, true);
                prepare.Invoke(popup, new object[] { result, vocalized, "source" });
                showTashkeel.Invoke(popup, new object[] { vocalized, "SOURCE", roman });

                TextBlock block = (TextBlock)line.GetValue(popup);
                string png = Path.Combine(output, "audit-" + pair[0] + ".png");
                Render(popup, png, 528);

                log.WriteLine("case=" + pair[0]);
                log.WriteLine("source=" + pair[1]);
                log.WriteLine("vocalized=" + vocalized);
                log.WriteLine("transliteration=" + roman);
                log.WriteLine("ui_text=" + block.Text);
                log.WriteLine("ui_visibility=" + block.Visibility);
                log.WriteLine("png=" + png);

                if (block.Text != roman || block.Visibility != Visibility.Visible)
                    failures++;
                if (roman != Expected)
                    failures++;
                if (vocalized.IndexOf('\u064E') < 0)
                    failures++;
                report.AppendLine(pair[0] + ": " + roman);
            }

            RenderMainWindow(asm, client, Path.Combine(output, "main-audit.png"), log, ref failures);
        }

        ((IDisposable)client).Dispose();
        app.Shutdown();
        report.AppendLine(failures == 0 ? "RESULT: PASS" : "RESULT: FAILED " + failures);
        Console.WriteLine(report.ToString());
        return failures == 0 ? 0 : 1;
    }

    private static void Set(Type type, object target, string name, object value)
    {
        BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        FieldInfo field = type.GetField(name, flags);
        if (field != null) { field.SetValue(target, value); return; }
        type.GetProperty(name, flags).SetValue(target, value, null);
    }

    // Drives the real View-in-App entry point: the pop-up's result is handed to
    // MainWindow.ShowFromPopup, which now repopulates the Tashkeel card through
    // the worker, and the card is rendered once that work lands.
    private static void RenderMainWindow(Assembly asm, object client, string png,
                                         TextWriter log, ref int failures)
    {
        Type configType = asm.GetType("Qalam.Config", true);
        object config = configType.GetMethod("Load", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Invoke(null, null);
        object translator = Activator.CreateInstance(asm.GetType("Qalam.TranslationService", true), true);
        object grammar = Activator.CreateInstance(asm.GetType("Qalam.GrammarService", true), true);
        Type resultType = asm.GetType("Qalam.TranslationResult", true);
        Type mainType = asm.GetType("Qalam.MainWindow", true);

        // Without the palette the window's text brushes do not match its
        // background; the app applies this on startup.
        object theme = configType.GetProperty("Theme").GetValue(config, null);
        asm.GetType("Qalam.ThemeManager", true)
            .GetMethod("Apply", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Invoke(null, new object[] { theme });

        object result = Activator.CreateInstance(resultType, true);
        Set(resultType, result, "SourceText", Spaced);
        Set(resultType, result, "Translation",
            "I found work with Freelancers as an assistant in shipping during the winter.");
        Set(resultType, result, "Detected", "ar");
        Set(resultType, result, "Target", "en");
        Set(resultType, result, "MaxChars", 600);

        // The pop-up hands its worker output over; build the same note here so
        // the render exercises the real View-in-App path.
        string spoken = (string)client.GetType()
            .GetMethod("Diacritize", new[] { typeof(string) })
            .Invoke(client, new object[] { Spaced });
        string romanized = (string)client.GetType()
            .GetMethod("Transliterate", new[] { typeof(string) })
            .Invoke(client, new object[] { Spaced });
        Type noteType = asm.GetType("Qalam.TranscriptionNote", true);
        object note = Activator.CreateInstance(noteType, true);
        Set(noteType, note, "Kind", "TASHKEEL");
        Set(noteType, note, "Role", "source");
        Set(noteType, note, "Text", spoken);
        Set(noteType, note, "Transliteration", romanized);
        Set(noteType, note, "Speech", Spaced);
        Set(noteType, note, "SpeechLang", "ar");

        Window main = (Window)Activator.CreateInstance(mainType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, new object[] { config, translator, client, grammar, null, null }, null);

        mainType.GetMethod("ShowFromPopup").Invoke(main, new object[] { result, note });

        Border card = (Border)mainType.GetField("_tashkeelCard",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(main);
        TextBlock roman = (TextBlock)mainType.GetField("_tashkeelRoman",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(main);
        StackPanel inline = (StackPanel)mainType.GetField("_inlineTransliteration",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(main);
        TextBlock inputRoman = (TextBlock)mainType.GetField("_inputRoman",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(main);
        TextBox input = (TextBox)mainType.GetField("_input",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(main);
        TextBlock sourceLine = (TextBlock)mainType.GetField("_sourceText",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(main);
        Grid sourceRow = (Grid)mainType.GetField("_sourceRow",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(main);
        Button restore = (Button)mainType.GetField("_restoreOriginalButton",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(main);

        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && inline.Visibility != Visibility.Visible)
        {
            DoEvents();
            Thread.Sleep(25);
        }
        DoEvents();

        log.WriteLine("main_card=" + card.Visibility);
        log.WriteLine("main_input=" + input.Text);
        log.WriteLine("main_transliteration=" + inputRoman.Text);
        log.WriteLine("main_transliteration_visibility=" + inline.Visibility);
        log.WriteLine("main_card_transliteration_visibility=" + roman.Visibility);
        log.WriteLine("main_transliteration_text=" + inputRoman.Text);
        log.WriteLine("main_source_text=" + sourceLine.Text);
        log.WriteLine("main_source_text_visibility=" + sourceLine.Visibility);
        log.WriteLine("main_source_row_visibility=" + sourceRow.Visibility);
        log.WriteLine("main_restore_visibility=" + restore.Visibility);
        log.WriteLine("main_png=" + png);
        if (card.Visibility != Visibility.Collapsed || input.Text != spoken ||
            inline.Visibility != Visibility.Visible || inputRoman.Text != Expected ||
            roman.Visibility != Visibility.Collapsed ||
            sourceLine.Visibility != Visibility.Collapsed ||
            sourceRow.Visibility != Visibility.Collapsed ||
            restore.Visibility != Visibility.Visible)
            failures++;

        Render(main, png, 760);

        // The control must put the unvocalized sentence back without Ctrl + Z.
        restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        DoEvents();
        log.WriteLine("main_restored_text=" + input.Text);
        log.WriteLine("main_restore_after=" + restore.Visibility);
        log.WriteLine("main_restored_transliteration_visibility=" + inline.Visibility);
        if (input.Text != Spaced || restore.Visibility != Visibility.Collapsed ||
            inline.Visibility != Visibility.Visible)
            failures++;

        // A long input is truncated before translation, so the result source is
        // only a prefix of the box; the duplicate row must still hide.
        input.Text = Spaced + " extra";
        sourceLine.Text = Spaced;
        mainType.GetMethod("UpdateSourceLineVisibility",
            BindingFlags.Instance | BindingFlags.NonPublic).Invoke(main, null);
        DoEvents();
        log.WriteLine("main_truncated_source_row=" + sourceRow.Visibility);
        if (sourceRow.Visibility != Visibility.Collapsed)
            failures++;

        // A worker source that does not match the TEXT box must fall back to
        // the separate Tashkeel card instead of writing into the input.
        const string otherSource = "أريد أن أتعلم اللغة العربية";
        object otherResult = Activator.CreateInstance(resultType, true);
        Set(resultType, otherResult, "SourceText", Spaced);
        Set(resultType, otherResult, "Translation",
            "I also found work with Freelancers as an assistant in shipping during the winter.");
        Set(resultType, otherResult, "Detected", "ar");
        Set(resultType, otherResult, "Target", "en");
        Set(resultType, otherResult, "MaxChars", 600);

        string otherSpoken = (string)client.GetType()
            .GetMethod("Diacritize", new[] { typeof(string) })
            .Invoke(client, new object[] { otherSource });
        string otherRoman = (string)client.GetType()
            .GetMethod("Transliterate", new[] { typeof(string) })
            .Invoke(client, new object[] { otherSource });
        object otherNote = Activator.CreateInstance(noteType, true);
        Set(noteType, otherNote, "Kind", "TASHKEEL");
        Set(noteType, otherNote, "Role", "source");
        Set(noteType, otherNote, "Text", otherSpoken);
        Set(noteType, otherNote, "Transliteration", otherRoman);
        Set(noteType, otherNote, "Speech", otherSource);
        Set(noteType, otherNote, "SpeechLang", "ar");

        Window fallback = (Window)Activator.CreateInstance(mainType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, new object[] { config, translator, client, grammar, null, null }, null);
        mainType.GetMethod("ShowFromPopup").Invoke(fallback, new object[] { otherResult, otherNote });
        DoEvents();

        BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        Border fallbackCard = (Border)mainType.GetField("_tashkeelCard", hidden).GetValue(fallback);
        TextBlock fallbackText = (TextBlock)mainType.GetField("_tashkeelText", hidden).GetValue(fallback);
        TextBlock fallbackRoman = (TextBlock)mainType.GetField("_tashkeelRoman", hidden).GetValue(fallback);
        StackPanel fallbackInline = (StackPanel)mainType.GetField("_inlineTransliteration", hidden).GetValue(fallback);
        TextBox fallbackInput = (TextBox)mainType.GetField("_input", hidden).GetValue(fallback);
        Grid fallbackSourceRow = (Grid)mainType.GetField("_sourceRow", hidden).GetValue(fallback);

        string fallbackPng = Path.Combine(Path.GetDirectoryName(png), "main-card-fallback.png");
        Render(fallback, fallbackPng, 760);

        log.WriteLine("fallback_source=" + otherSource);
        log.WriteLine("fallback_card=" + fallbackCard.Visibility);
        log.WriteLine("fallback_text=" + fallbackText.Text);
        log.WriteLine("fallback_roman=" + fallbackRoman.Text);
        log.WriteLine("fallback_roman_visibility=" + fallbackRoman.Visibility);
        log.WriteLine("fallback_inline=" + fallbackInline.Visibility);
        log.WriteLine("fallback_source_row=" + fallbackSourceRow.Visibility);
        log.WriteLine("fallback_input=" + fallbackInput.Text);
        log.WriteLine("fallback_png=" + fallbackPng);
        if (fallbackCard.Visibility != Visibility.Visible ||
            fallbackText.Text != otherSpoken ||
            fallbackRoman.Text != otherRoman ||
            fallbackRoman.Visibility != Visibility.Visible ||
            fallbackInline.Visibility != Visibility.Collapsed ||
            fallbackSourceRow.Visibility != Visibility.Collapsed ||
            fallbackInput.Text != Spaced)
            failures++;
    }

    private static void DoEvents()
    {
        DispatcherFrame frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
            new DispatcherOperationCallback(delegate(object state)
            {
                ((DispatcherFrame)state).Continue = false;
                return null;
            }), frame);
        Dispatcher.PushFrame(frame);
    }

    private static void Render(Window window, string path, double width)
    {
        FrameworkElement root = (FrameworkElement)window.Content;
        // Only the content visual is rendered, so put the window's own
        // background behind it instead of leaving the PNG transparent.
        Control content = root as Control;
        if (content != null && content.Background == null)
            content.Background = window.Background;
        root.Measure(new Size(width, double.PositiveInfinity));
        double height = root.DesiredSize.Height;
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();

        RenderTargetBitmap bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(width * 2), (int)Math.Ceiling(height * 2.0),
            192, 192, PixelFormats.Pbgra32);
        bitmap.Render(root);

        PngBitmapEncoder encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (FileStream stream = File.Create(path))
            encoder.Save(stream);
    }
}
