// Surrounding-passage context for translation.
//
// Public engines translate a fragment on its own, so a pronoun with no
// antecedent or a term that only makes sense in its passage is decided blind.
// Callers that know the neighborhood (document translation, the mobile API) can
// pass it here. Context is trimmed to a fixed budget, kept as data in prompts,
// and used to recover the source language of fragments too short to identify.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

namespace Qalam
{
    internal static class TranslationContext
    {
        // Enough to hold a paragraph or two; longer passages cost prompt time
        // without adding references the translator can still use.
        public const int MaxChars = 1200;

        public static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            StringBuilder builder = new StringBuilder(text.Length);
            bool space = false;
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c))
                {
                    space = true;
                    continue;
                }
                if (space && builder.Length > 0) builder.Append(' ');
                space = false;
                builder.Append(c);
            }

            string value = builder.ToString();
            if (value.Length <= MaxChars) return value;

            // Keep the end of the passage: it is the text nearest the fragment
            // and carries the references a translation needs.
            value = value.Substring(value.Length - MaxChars);
            if (value.Length > 0 && char.IsLowSurrogate(value[0])) value = value.Substring(1);
            int spaceAt = value.IndexOf(' ');
            if (spaceAt > 0 && spaceAt < MaxChars / 4) value = value.Substring(spaceAt + 1);
            return value.Trim();
        }

        // A fragment such as a bare word, a numeral, or punctuation has no
        // language signal of its own. The passage around it does, so borrow
        // that instead of guessing or letting the engine auto-detect a token.
        public static string DetectSource(string text, string context, string target)
        {
            string passage = Clean(context);
            string detected = Colloquial.DetectLanguage(text);
            if (!string.IsNullOrEmpty(detected))
            {
                // Kanji alone always reads as Chinese. A Japanese passage is the
                // one case where that script guess is wrong, and using it would
                // send a Japanese word to a Chinese translation.
                if (string.Equals(detected, "zh", StringComparison.OrdinalIgnoreCase) &&
                    passage.Length > 0 && ScriptsCompatible(text, passage) &&
                    string.Equals(Colloquial.DetectLanguage(passage), "ja", StringComparison.OrdinalIgnoreCase))
                    return "ja";
                return detected;
            }

            if (passage.Length == 0) return null;
            if (!ScriptsCompatible(text, passage)) return null;

            string fromContext = Colloquial.DetectLanguage(passage);
            if (string.IsNullOrEmpty(fromContext)) return null;
            if (string.Equals(fromContext, target, StringComparison.OrdinalIgnoreCase)) return null;
            return fromContext;
        }

        // Arabic prepositions whose English counterpart is normally written out.
        // A public engine that reads a prepositional phrase as a progressive
        // verb drops it entirely: "سأكون في الشحن" becomes "I'll be shipping"
        // even when the passage shows that الشحن names the shipping department.
        private static readonly string[] ArabicPrepositions = new string[]
        {
            "في", "على", "من", "إلى", "الى", "عن", "مع", "عند", "بين", "خلال",
            "عبر", "حول", "نحو", "ضد", "تحت", "فوق", "أمام", "خلف", "لدى", "منذ"
        };

        private static readonly HashSet<string> EnglishPrepositions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "in", "on", "at", "to", "from", "with", "by", "for", "about", "of",
            "into", "onto", "over", "under", "above", "below", "between", "among",
            "during", "through", "across", "around", "toward", "towards", "against",
            "inside", "outside", "within", "without", "behind", "beside", "near",
            "off", "upon", "per", "via", "since", "after", "before", "until", "till"
        };

        // A suspicion, not a verdict: the source carries a preposition and the
        // translation expresses none. The caller asks the context-aware local
        // model and keeps its answer only when that answer restores one.
        public static bool PrepositionDropped(string source, string translation)
        {
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(translation)) return false;
            if (!HasArabicPreposition(source)) return false;
            return !HasEnglishPreposition(translation);
        }

        public static bool RestoresPreposition(string translation)
        {
            return HasEnglishPreposition(translation);
        }

        // The wrong reading of a locative phrase is a progressive verb:
        // "I'll be shipping" for "سأكون في الشحن". Without a passage this is the
        // only shape the repair is allowed to reconsider, so an ordinary short
        // answer such as "I'll be home" is never second-guessed.
        public static bool LooksProgressive(string translation)
        {
            if (string.IsNullOrWhiteSpace(translation)) return false;
            string[] words = Pattern(translation);
            for (int i = 0; i + 1 < words.Length; i++)
            {
                if (!string.Equals(words[i], "be", StringComparison.OrdinalIgnoreCase)) continue;
                if (words[i + 1].Length > 4 &&
                    words[i + 1].EndsWith("ing", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string[] Pattern(string text)
        {
            List<string> words = new List<string>();
            StringBuilder word = new StringBuilder();
            foreach (char c in text)
            {
                if (char.IsLetter(c) || c == '\'')
                {
                    word.Append(char.ToLowerInvariant(c));
                    continue;
                }
                if (word.Length == 0) continue;
                words.Add(word.ToString());
                word.Length = 0;
            }
            if (word.Length > 0) words.Add(word.ToString());
            return words.ToArray();
        }

        private static bool HasArabicPreposition(string text)
        {
            string folded = Colloquial.Fold(text);
            foreach (string word in folded.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string bare = TrimWord(word);
                foreach (string preposition in ArabicPrepositions)
                    if (string.Equals(bare, preposition, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static string TrimWord(string word)
        {
            int start = 0;
            int end = word.Length;
            while (start < end && !char.IsLetter(word[start])) start++;
            while (end > start && !char.IsLetter(word[end - 1])) end--;
            return word.Substring(start, end - start);
        }

        private static bool HasEnglishPreposition(string text)
        {
            StringBuilder word = new StringBuilder();
            foreach (char c in text)
            {
                if (char.IsLetter(c) || c == '\'')
                {
                    word.Append(char.ToLowerInvariant(c));
                    continue;
                }
                if (word.Length == 0) continue;
                if (EnglishPrepositions.Contains(word.ToString())) return true;
                word.Length = 0;
            }
            return word.Length > 0 && EnglishPrepositions.Contains(word.ToString());
        }

        private static bool ScriptsCompatible(string text, string context)
        {
            int fragment = ScriptGroup(text);
            int passage = ScriptGroup(context);
            // Numerals and punctuation carry no script, so they fit any passage.
            if (fragment <= 0 || passage <= 0) return true;
            // A kanji-only fragment can belong to a Japanese passage.
            if (fragment == 2 && passage == 3) return true;
            if (fragment == 3 && passage == 2) return true;
            return fragment == passage;
        }

        private static int ScriptGroup(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int group = 0;
            foreach (char c in text)
            {
                int current = ScriptGroup(c);
                if (current == 0) continue;
                if (group == 0) group = current;
                else if (group != current) return -1;
            }
            return group;
        }

        private static int ScriptGroup(char c)
        {
            if (!char.IsLetter(c)) return 0;
            if (c <= '\u024F') return 1;                        // Latin
            if (c >= '\u4E00' && c <= '\u9FFF') return 2;       // Han
            if (c >= '\u3040' && c <= '\u30FF') return 3;       // Kana
            if (c >= '\uAC00' && c <= '\uD7AF') return 4;       // Hangul
            if ((c >= '\u0600' && c <= '\u06FF') || (c >= '\u0750' && c <= '\u077F') ||
                (c >= '\u08A0' && c <= '\u08FF') || (c >= '\uFB50' && c <= '\uFDFF') ||
                (c >= '\uFE70' && c <= '\uFEFF')) return 5;     // Arabic
            if (c >= '\u0400' && c <= '\u04FF') return 6;       // Cyrillic
            if (c >= '\u0370' && c <= '\u03FF') return 7;       // Greek
            if (c >= '\u0590' && c <= '\u05FF') return 8;       // Hebrew
            if (c >= '\u0900' && c <= '\u097F') return 9;       // Devanagari
            if (c >= '\u0E00' && c <= '\u0E7F') return 10;      // Thai
            return 0;
        }
    }

    internal static class TranslationContextSelfTest
    {
        public static int Run(string[] args)
        {
            string output = Path.Combine(Paths.AppDir, "contexttest.txt");
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], "--out", StringComparison.OrdinalIgnoreCase))
                    output = Path.GetFullPath(args[i + 1]);

            string folder = Path.GetDirectoryName(output);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

            StringBuilder log = new StringBuilder();
            int exit = 0;

            exit |= Check(log, "clean-null", TranslationContext.Clean(null) == "");
            exit |= Check(log, "clean-space", TranslationContext.Clean("  a\n\tb   c ") == "a b c");

            StringBuilder longText = new StringBuilder();
            for (int i = 0; i < 400; i++) longText.Append("word").Append(i).Append(' ');
            string trimmed = TranslationContext.Clean(longText.ToString());
            exit |= Check(log, "trim-budget", trimmed.Length <= TranslationContext.MaxChars);
            exit |= Check(log, "trim-tail", trimmed.EndsWith("word399", StringComparison.Ordinal));

            exit |= Check(log, "detect-han",
                TranslationContext.DetectSource("\u2026\u2026", "\u4ed6\u6628\u5929\u53bb\u4e86\u5b66\u6821\u3002", "en") == "zh");
            exit |= Check(log, "detect-japanese",
                TranslationContext.DetectSource("\u5b66\u751f", "\u5b66\u751f\u306f\u672c\u3092\u8aad\u3093\u3067\u3044\u307e\u3059\u3002", "en") == "ja");
            exit |= Check(log, "detect-chinese",
                TranslationContext.DetectSource("\u5b66\u751f", "\u5b66\u751f\u5728\u56fe\u4e66\u9986\u770b\u4e66\u3002", "en") == "zh");
            exit |= Check(log, "detect-spanish",
                TranslationContext.DetectSource("gato", "El ni\u00f1o vio un gato negro en el jard\u00edn.", "en") == "es");
            exit |= Check(log, "detect-arabic",
                TranslationContext.DetectSource("\u0643\u062a\u0627\u0628", "", "en") == "ar");
            exit |= Check(log, "detect-script-guard",
                TranslationContext.DetectSource("gato", "\u4ed6\u6628\u5929\u53bb\u4e86\u5b66\u6821\u3002", "en") == null);
            exit |= Check(log, "detect-target-guard",
                TranslationContext.DetectSource("\u2026\u2026", "\u4ed6\u53bb\u4e86\u5b66\u6821\u3002", "zh") == null);

            exit |= Check(log, "preposition-dropped",
                TranslationContext.PrepositionDropped("سأكون في الشحن", "I'll be shipping"));
            exit |= Check(log, "preposition-kept",
                !TranslationContext.PrepositionDropped("سأكون في الاجتماع", "I'll be in the meeting"));
            exit |= Check(log, "preposition-idiom",
                TranslationContext.PrepositionDropped("سأكون في الانتظار", "I'll be waiting"));
            exit |= Check(log, "preposition-absent",
                !TranslationContext.PrepositionDropped("سأشحن الطلب غدًا", "I'll ship the order tomorrow"));
            exit |= Check(log, "preposition-restored",
                TranslationContext.RestoresPreposition("I will be in shipping.") &&
                !TranslationContext.RestoresPreposition("I will be waiting."));
            exit |= Check(log, "progressive-reading",
                TranslationContext.LooksProgressive("I'll be shipping") &&
                !TranslationContext.LooksProgressive("I'll be home") &&
                !TranslationContext.LooksProgressive("I will ship the order tomorrow."));

            MethodInfo general = typeof(LocalModelClient).GetMethod(
                "BuildGeneralPrompt", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo local = typeof(LocalModelClient).GetMethod(
                "BuildPrompt", BindingFlags.Static | BindingFlags.NonPublic);
            exit |= Check(log, "prompt-found", general != null && local != null);
            if (general != null && local != null)
            {
                string passage = "\u0642\u0627\u0644 \u0627\u0644\u0646\u0628\u064a: \u0625\u0646\u0645\u0627 " +
                    "\u0627\u0644\u0623\u0639\u0645\u0627\u0644 \u0628\u0627\u0644\u0646\u064a\u0627\u062a\u060c " +
                    "\u0648\u0625\u0646\u0645\u0627 \u0644\u0643\u0644 \u0627\u0645\u0631\u0626 \u0645\u0627 \u0646\u0648\u0649.";
                string withContext = Convert.ToString(general.Invoke(null,
                    new object[] { "\u0627\u0644\u0623\u0639\u0645\u0627\u0644", "ar", "en", passage }));
                string withoutContext = Convert.ToString(general.Invoke(null,
                    new object[] { "\u0627\u0644\u0623\u0639\u0645\u0627\u0644", "ar", "en", null }));
                string slang = Convert.ToString(local.Invoke(null,
                    new object[] { "\u0625\u064a\u0647 \u062f\u0647\u061f", "ar", "en", passage }));

                exit |= Check(log, "prompt-context",
                    withContext.IndexOf(passage, StringComparison.Ordinal) >= 0);
                exit |= Check(log, "prompt-rule",
                    withContext.IndexOf("Resolve pronouns", StringComparison.Ordinal) >= 0);
                exit |= Check(log, "prompt-empty",
                    withoutContext.IndexOf("Surrounding passage", StringComparison.Ordinal) < 0);
                exit |= Check(log, "prompt-slang",
                    slang.IndexOf(passage, StringComparison.Ordinal) >= 0 &&
                    slang.IndexOf("Resolve pronouns", StringComparison.Ordinal) >= 0);

                log.AppendLine("general=" + withContext);
                log.AppendLine("slang=" + slang);
            }

            log.AppendLine(exit == 0 ? "OK" : "FAIL");
            File.WriteAllText(output, log.ToString(), Utf8.NoBom);
            Console.WriteLine(log.ToString());
            return exit;
        }

        private static int Check(StringBuilder log, string name, bool ok)
        {
            log.AppendLine((ok ? "PASS " : "FAIL ") + name);
            return ok ? 0 : 1;
        }
    }

    internal sealed class ContextCompareCase
    {
        public string Id;
        public string Source;
        public string Target;
        public string Text;
        public string Context;
        public string[] Expected;
    }

    // Headless comparison of the same passage through the online and local
    // providers, with and without its surrounding passage. It is a diagnostic,
    // not a benchmark: the right-hand term column only counts a few authored
    // reference words, so the outputs are meant to be read side by side.
    internal static class TranslationContextCompare
    {
        public static int Run(string[] args)
        {
            string output = Arg(args, "--out");
            if (string.IsNullOrEmpty(output)) output = Path.Combine(Paths.AppDir, "selftest", "context");
            Directory.CreateDirectory(output);
            string endpoint = Arg(args, "--endpoint");
            if (string.IsNullOrEmpty(endpoint)) endpoint = "http://127.0.0.1:11434";
            string model = Arg(args, "--model");

            TranslationService online = new TranslationService();
            online.ConfigureProvider(true, endpoint, model, "online");
            TranslationService offline = new TranslationService();
            offline.ConfigureProvider(true, endpoint, model, "offline");
            // Auto mode is the only path that can repair an online answer with
            // the passage, so it is the row that shows the context repair.
            TranslationService automatic = new TranslationService();
            automatic.ConfigureProvider(true, endpoint, model, "auto");

            List<ContextCompareCase> cases = BuildCases();
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            StringBuilder log = new StringBuilder();
            log.AppendLine("Qalam context comparison, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            log.AppendLine("endpoint=" + endpoint);

            foreach (ContextCompareCase item in cases)
            {
                log.AppendLine();
                log.AppendLine(item.Id + " " + item.Source + "->" + item.Target);
                log.AppendLine("  text:    " + item.Text);
                log.AppendLine("  context: " + item.Context);
                Run(online, item, "online", null, rows, log);
                Run(online, item, "online", item.Context, rows, log);
                Run(offline, item, "offline", null, rows, log);
                Run(offline, item, "offline", item.Context, rows, log);
                Run(automatic, item, "auto", null, rows, log);
                Run(automatic, item, "auto", item.Context, rows, log);
            }

            File.WriteAllText(Path.Combine(output, "context-compare.json"),
                new JavaScriptSerializer().Serialize(rows), Utf8.NoBom);
            File.WriteAllText(Path.Combine(output, "context-compare.md"), BuildMarkdown(rows), Utf8.NoBom);
            Console.WriteLine(log.ToString());
            Console.WriteLine("model=" + offline.LocalModelName);
            Console.WriteLine("Wrote " + Path.Combine(output, "context-compare.md"));
            return 0;
        }

        private static void Run(TranslationService translator, ContextCompareCase item,
            string provider, string context, List<Dictionary<string, object>> rows, StringBuilder log)
        {
            Stopwatch watch = Stopwatch.StartNew();
            string text = "";
            string engine = "";
            string error = "";
            try
            {
                TranslationOutcome outcome = translator.TranslateAsync(item.Text, item.Target, context)
                    .GetAwaiter().GetResult();
                if (outcome == null) error = "no outcome";
                else
                {
                    text = outcome.Text == null ? "" : outcome.Text;
                    engine = outcome.Engine == null ? "" : outcome.Engine;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            watch.Stop();

            int hits = 0;
            foreach (string term in item.Expected)
                if (text.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) hits++;

            Dictionary<string, object> row = new Dictionary<string, object>();
            row["case"] = item.Id;
            row["sourceText"] = item.Text;
            row["contextText"] = item.Context;
            row["provider"] = provider;
            row["context"] = context == null ? "no" : "yes";
            row["text"] = text;
            row["engine"] = engine;
            row["error"] = error;
            row["ms"] = watch.ElapsedMilliseconds;
            row["expected"] = string.Join(", ", item.Expected);
            row["hits"] = hits;
            rows.Add(row);

            log.AppendLine("  " + provider + " context=" + (context == null ? "no " : "yes") +
                "  " + watch.ElapsedMilliseconds + "ms  terms=" + hits + "/" + item.Expected.Length +
                (error.Length > 0 ? "  error=" + error : ""));
            log.AppendLine("    " + text);
        }

        private static List<ContextCompareCase> BuildCases()
        {
            List<ContextCompareCase> cases = new List<ContextCompareCase>();

            ContextCompareCase prayer = new ContextCompareCase();
            prayer.Id = "prayer";
            prayer.Source = "ar";
            prayer.Target = "en";
            prayer.Text = "\u0625\u0650\u0646\u0651\u064e \u0635\u064e\u0644\u064e\u0627\u062a\u064e\u0646\u064e\u0627 " +
                "\u0647\u064e\u0630\u0650\u0647\u0650 \u0644\u064e\u0627 \u064a\u064e\u0635\u0652\u0644\u064f\u062d\u064f " +
                "\u0641\u0650\u064a\u0647\u064e\u0627 \u0634\u064e\u0649\u0652\u0621\u064c \u0645\u0650\u0646\u0652 " +
                "\u0643\u064e\u0644\u064e\u0627\u0645\u0650 \u0627\u0644\u0646\u0651\u064e\u0627\u0633\u0650 " +
                "\u0625\u0650\u0646\u0651\u064e\u0645\u064e\u0627 \u0647\u064f\u0648\u064e " +
                "\u0627\u0644\u062a\u0651\u064e\u0633\u0652\u0628\u0650\u064a\u062d\u064f " +
                "\u0648\u064e\u0627\u0644\u062a\u0651\u064e\u0643\u0652\u0628\u0650\u064a\u0631\u064f " +
                "\u0648\u064e\u062a\u0650\u0644\u064e\u0627\u0648\u064e\u0629\u064f " +
                "\u0627\u0644\u0642\u064f\u0631\u0652\u0622\u0646\u0650";
            prayer.Context = "\u0644\u064e\u0627 \u0641\u0650\u064a \u0639\u064e\u0645\u0652\u062f\u064d " +
                "\u0648\u064e\u0647\u064f\u0648\u064e \u0648\u064e\u0627\u062c\u0650\u0628\u064c " +
                "\u0644\u0650\u0645\u064e\u0627 \u062a\u064e\u0628\u0652\u0637\u064f\u0644\u064f " +
                "\u0628\u0650\u062a\u064e\u0639\u064e\u0645\u0651\u064f\u062f\u0650\u0647\u0650\u060c " +
                "\u0648\u064e\u0633\u064f\u0646\u0651\u064e\u0629\u064c \u0644\u0650\u0625\u0650\u062a\u0652\u064a\u064e\u0627\u0646\u064d " +
                "\u0628\u0650\u0642\u064e\u0648\u0652\u0644\u064d \u0645\u064e\u0634\u0652\u0631\u064f\u0648\u0639\u064d " +
                "\u0641\u0650\u064a \u063a\u064e\u064a\u0652\u0631\u0650 \u0645\u064e\u062d\u064e\u0644\u0651\u0650\u0647\u0650 " +
                "\u0633\u064e\u0647\u0652\u0648\u064b\u0627\u060c \u0648\u064e\u0644\u064e\u0627 \u062a\u064e\u0628\u0652\u0637\u064f\u0644\u064f " +
                "\u0628\u0650\u062a\u064e\u0639\u064e\u0645\u0651\u064f\u062f\u0650\u0647\u0650\u060c " +
                "\u0648\u064e\u0645\u064f\u0628\u064e\u0627\u062d\u064c \u0644\u0650\u062a\u064e\u0631\u0652\u0643\u0650 " +
                "\u0633\u064f\u0646\u0651\u064e\u0629\u064d";
            prayer.Expected = new string[] { "takbeer", "recitation" };
            cases.Add(prayer);

            ContextCompareCase shuoyuan = new ContextCompareCase();
            shuoyuan.Id = "shuoyuan";
            shuoyuan.Source = "zh";
            shuoyuan.Target = "en";
            shuoyuan.Text = "\u798d\u751f\u65bc\u6b32\u5f97\uff0c\u798f\u751f\u65bc\u81ea\u7981\u3002" +
                "\u8056\u4eba\u4ee5\u5fc3\u5c0e\u8033\u76ee\uff0c\u5c0f\u4eba\u4ee5\u8033\u76ee\u5c0e\u5fc3\u3002";
            shuoyuan.Context = "\u77e5\u547d\u8005\u4e0d\u6028\u5929\uff0c\u77e5\u5df1\u8005\u4e0d\u6028\u4eba\u3002" +
                "\u7232\u5584\u8005\u5929\u5831\u4ee5\u5fb7\u3002\u7232\u4e0d\u5584\u8005\u5929\u5831\u4ee5\u798d\u3002";
            shuoyuan.Expected = new string[] { "petty", "self-restraint" };
            cases.Add(shuoyuan);

            // Google reads the locative phrase as a progressive verb and drops
            // the preposition. The passage names the shipping department, so
            // the correct rendering is "in shipping".
            ContextCompareCase shipping = new ContextCompareCase();
            shipping.Id = "shipping-department";
            shipping.Source = "ar";
            shipping.Target = "en";
            shipping.Text = "سأكون في الشحن";
            shipping.Context = "كل الطلبات تمر عبر قسم الشحن في الشركة، ومسؤول الشحن يتابع كل طلب قبل خروجه.";
            shipping.Expected = new string[] { "in shipping" };
            cases.Add(shipping);

            return cases;
        }

        private static string BuildMarkdown(List<Dictionary<string, object>> rows)
        {
            StringBuilder md = new StringBuilder();
            md.AppendLine("# Qalam context comparison");
            md.AppendLine();
            md.AppendLine("Generated " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") +
                ". Online is Google with the MyMemory fallback; offline is the local Ollama model. " +
                "The term column counts authored reference words only, so read the outputs, not the score.");
            md.AppendLine();
            HashSet<string> written = new HashSet<string>();
            foreach (Dictionary<string, object> row in rows)
            {
                string id = Convert.ToString(row["case"]);
                if (!written.Add(id)) continue;
                md.AppendLine("## " + id);
                md.AppendLine();
                md.AppendLine("Source: " + Cell(Convert.ToString(row["sourceText"])));
                md.AppendLine();
                md.AppendLine("Context: " + Cell(Convert.ToString(row["contextText"])));
                md.AppendLine();
                md.AppendLine("| Provider | Context | Output | Terms | ms |");
                md.AppendLine("| --- | --- | --- | ---: | ---: |");
                foreach (Dictionary<string, object> other in rows)
                {
                    if (Convert.ToString(other["case"]) != id) continue;
                    string error = Convert.ToString(other["error"]);
                    string text = Convert.ToString(other["text"]);
                    if (!string.IsNullOrEmpty(error)) text = text + " (error: " + error + ")";
                    md.Append("| ").Append(Convert.ToString(other["provider"]))
                      .Append(" | ").Append(Convert.ToString(other["context"]))
                      .Append(" | ").Append(Cell(text))
                      .Append(" | ").Append(Convert.ToString(other["hits"]))
                      .Append("/").Append(Convert.ToString(other["expected"]).Split(',').Length)
                      .Append(" | ").Append(Convert.ToString(other["ms"])).AppendLine(" |");
                }
                md.AppendLine();
            }
            return md.ToString().TrimEnd('\r', '\n') + Environment.NewLine;
        }

        private static string Cell(string text)
        {
            if (text == null) return "";
            return text.Replace("|", "\\|").Replace("\r", " ").Replace("\n", "<br>");
        }

        private static string Arg(string[] args, string name)
        {
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }
    }
}
