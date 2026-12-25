// Saved phrases and phrasebook review. The list lives beside history.json and
// study.json in the Qalam user data folder, so it survives updates. Phrase text
// is kept exactly as it was starred; a separate normalised key is used only for
// duplicate checks, search, and matching study cards.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace Qalam
{
    internal sealed class SavedPhrase
    {
        public string Id { get; set; }
        public string Source { get; set; }
        public string Translation { get; set; }
        public string Detected { get; set; }
        public string Target { get; set; }
        public string Origin { get; set; }
        public string Note { get; set; }
        public List<string> Tags { get; set; }
        public string Folder { get; set; }
        public DateTime Added { get; set; }
        public DateTime Updated { get; set; }
        public DateTime Due { get; set; }
        public DateTime Reviewed { get; set; }
        public int IntervalDays { get; set; }
        public int Repetitions { get; set; }
        public int Lapses { get; set; }
        public double Ease { get; set; }
    }

    internal sealed class PhraseImportResult
    {
        public int Added;
        public int Updated;
        public int Skipped;
        public string Error;
        public string Format;
    }

    internal sealed class PhraseReviewItem
    {
        public SavedPhrase Phrase;
        public StudyCard Card;

        public bool FromSaved { get { return Phrase != null; } }
        public string Source { get { return Phrase != null ? Phrase.Source : Card.Source; } }
        public string Translation { get { return Phrase != null ? Phrase.Translation : Card.Translation; } }
        public string Detected { get { return Phrase != null ? Phrase.Detected : Card.Detected; } }
        public string Target { get { return Phrase != null ? Phrase.Target : Card.Target; } }
    }

    internal static class PhraseText
    {
        // Duplicate checks ignore Arabic diacritics and tatweel, fold the common
        // alef/yeh/teh-marbuta variants, ignore case, and ignore punctuation and
        // spacing. The stored Source string is never changed by this.
        public static string NormalizeKey(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string text = WebUtility.HtmlDecode(value);
            text = ArabicText.StripDiacritics(text);

            StringBuilder folded = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                char ch = c;
                if (ch == '\u0622' || ch == '\u0623' || ch == '\u0625' || ch == '\u0671') ch = '\u0627';
                else if (ch == '\u0629') ch = '\u0647';
                else if (ch == '\u0649' || ch == '\u06CC' || ch == '\u0626') ch = '\u064A';
                else if (ch == '\u0624') ch = '\u0648';
                else if (ch == '\u06A9') ch = '\u0643';
                else if (ch == '\u06C0' || ch == '\u06D5') ch = '\u0647';
                folded.Append(ch);
            }

            string normalized = folded.ToString();
            bool nonAscii = false;
            foreach (char c in normalized)
            {
                if (c > 0x7F) { nonAscii = true; break; }
            }
            if (nonAscii)
            {
                try { normalized = normalized.Normalize(NormalizationForm.FormD); }
                catch { }
            }

            StringBuilder builder = new StringBuilder(normalized.Length);
            bool pendingSpace = false;
            foreach (char c in normalized)
            {
                if (c >= 0x0300)
                {
                    UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c);
                    if (category == UnicodeCategory.NonSpacingMark ||
                        category == UnicodeCategory.SpacingCombiningMark ||
                        category == UnicodeCategory.EnclosingMark)
                        continue;
                }
                if (char.IsLetterOrDigit(c))
                {
                    if (pendingSpace && builder.Length > 0) builder.Append(' ');
                    builder.Append(char.ToLowerInvariant(c));
                    pendingSpace = false;
                }
                else
                {
                    pendingSpace = true;
                }
            }
            return builder.ToString().Trim();
        }

        public static bool Matches(SavedPhrase phrase, string query)
        {
            if (phrase == null) return false;
            if (string.IsNullOrWhiteSpace(query)) return true;
            string raw = query.Trim().ToLowerInvariant();
            string key = NormalizeKey(query);
            if (ContainsFolded(phrase.Source, raw, key)) return true;
            if (ContainsFolded(phrase.Translation, raw, key)) return true;
            if (ContainsFolded(phrase.Origin, raw, key)) return true;
            if (ContainsFolded(phrase.Folder, raw, key)) return true;
            if (ContainsFolded(phrase.Note, raw, key)) return true;
            if (phrase.Tags != null)
            {
                foreach (string tag in phrase.Tags)
                    if (ContainsFolded(tag, raw, key)) return true;
            }
            return false;
        }

        private static bool ContainsFolded(string value, string rawQuery, string keyQuery)
        {
            if (string.IsNullOrEmpty(value)) return false;
            if (value.IndexOf(rawQuery, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (string.IsNullOrEmpty(keyQuery)) return false;
            string key = NormalizeKey(value);
            return key.IndexOf(keyQuery, StringComparison.Ordinal) >= 0;
        }

        public static bool IsArabic(string value)
        {
            return ArabicText.ContainsArabic(value);
        }

        public static string LanguagePair(string detected, string target)
        {
            string from = string.IsNullOrEmpty(detected) ? "?" : detected.ToUpperInvariant();
            string to = string.IsNullOrEmpty(target) ? "?" : target.ToUpperInvariant();
            return from + "  \u2192  " + to;
        }

        public static string DateLabel(DateTime value)
        {
            if (value == default(DateTime)) return "";
            return value.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
        }
    }

    internal static class PhraseStore
    {
        // The Premium tier of Reverso stores up to 6000 favourites. The same
        // ceiling keeps phrases.json bounded and predictable.
        public const int MaxPhrases = 6000;
        private const int MaxTags = 20;

        private static readonly object Gate = new object();
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static event EventHandler Changed;

        public static string FilePath { get { return Path.Combine(Paths.StoreDir, "phrases.json"); } }

        public static List<SavedPhrase> Load()
        {
            lock (Gate) { return LoadUnlocked(); }
        }

        public static List<SavedPhrase> All()
        {
            List<SavedPhrase> phrases = Load();
            phrases.Sort(delegate(SavedPhrase a, SavedPhrase b)
            {
                int compare = b.Added.CompareTo(a.Added);
                if (compare != 0) return compare;
                return string.Compare(a.Source, b.Source, StringComparison.Ordinal);
            });
            return phrases;
        }

        public static bool IsSaved(string source)
        {
            string key = PhraseText.NormalizeKey(source);
            if (key.Length == 0) return false;
            lock (Gate)
            {
                return FindUnlocked(LoadUnlocked(), source) != null;
            }
        }

        public static SavedPhrase FindBySource(string source)
        {
            string key = PhraseText.NormalizeKey(source);
            if (key.Length == 0) return null;
            lock (Gate)
            {
                return FindUnlocked(LoadUnlocked(), source);
            }
        }

        public static SavedPhrase Add(string source, string translation, string detected, string target, string origin, out bool added)
        {
            added = false;
            string cleanSource = CleanSource(source);
            if (cleanSource.Length == 0) return null;
            lock (Gate)
            {
                List<SavedPhrase> phrases = LoadUnlocked();
                SavedPhrase phrase = AddUnlocked(phrases, cleanSource, translation, detected, target, origin, out added);
                if (phrase != null) Notify();
                return phrase;
            }
        }

        public static bool Toggle(string source, string translation, string detected, string target, string origin, out SavedPhrase phrase)
        {
            phrase = null;
            string cleanSource = CleanSource(source);
            if (cleanSource.Length == 0) return false;
            lock (Gate)
            {
                List<SavedPhrase> phrases = LoadUnlocked();
                SavedPhrase existing = FindUnlocked(phrases, cleanSource);
                if (existing != null)
                {
                    phrases.Remove(existing);
                    SaveUnlocked(phrases);
                    phrase = existing;
                    Notify();
                    return false;
                }
                bool added = false;
                phrase = AddUnlocked(phrases, cleanSource, translation, detected, target, origin, out added);
                Notify();
                return phrase != null;
            }
        }

        public static bool Remove(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            lock (Gate)
            {
                List<SavedPhrase> phrases = LoadUnlocked();
                int index = phrases.FindIndex(delegate(SavedPhrase p) { return string.Equals(p.Id, id, StringComparison.Ordinal); });
                if (index < 0) return false;
                phrases.RemoveAt(index);
                SaveUnlocked(phrases);
                Notify();
                return true;
            }
        }

        public static bool RemoveBySource(string source)
        {
            string key = PhraseText.NormalizeKey(source);
            if (key.Length == 0) return false;
            lock (Gate)
            {
                List<SavedPhrase> phrases = LoadUnlocked();
                SavedPhrase existing = FindUnlocked(phrases, source);
                if (existing == null) return false;
                phrases.Remove(existing);
                SaveUnlocked(phrases);
                Notify();
                return true;
            }
        }

        // Removes every saved phrase that appears in Review (those with a meaning).
        // Phrases without a meaning are not review cards and stay in the list.
        public static int RemoveReviewPhrases()
        {
            lock (Gate)
            {
                List<SavedPhrase> phrases = LoadUnlocked();
                int removed = phrases.RemoveAll(delegate(SavedPhrase p)
                {
                    return p != null && !string.IsNullOrEmpty(p.Translation);
                });
                if (removed == 0) return 0;
                SaveUnlocked(phrases);
                Notify();
                return removed;
            }
        }

        public static bool Update(string id, string source, string translation, List<string> tags, string folder, string note)
        {
            if (string.IsNullOrEmpty(id)) return false;
            string cleanSource = CleanSource(source);
            if (cleanSource.Length == 0) return false;
            lock (Gate)
            {
                List<SavedPhrase> phrases = LoadUnlocked();
                SavedPhrase stored = null;
                foreach (SavedPhrase candidate in phrases)
                {
                    if (string.Equals(candidate.Id, id, StringComparison.Ordinal))
                    {
                        stored = candidate;
                        break;
                    }
                }
                if (stored == null) return false;
                SavedPhrase clash = FindUnlocked(phrases, cleanSource);
                if (clash != null && !string.Equals(clash.Id, stored.Id, StringComparison.Ordinal))
                    return false;
                stored.Source = cleanSource;
                stored.Translation = CleanText(translation);
                stored.Tags = CleanTags(tags);
                stored.Folder = CleanText(folder);
                stored.Note = CleanText(note);
                stored.Updated = DateTime.Now;
                SaveUnlocked(phrases);
                Notify();
                return true;
            }
        }

        public static List<string> AllTags()
        {
            List<SavedPhrase> phrases = Load();
            List<string> tags = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SavedPhrase phrase in phrases)
            {
                if (phrase.Tags == null) continue;
                foreach (string tag in phrase.Tags)
                {
                    if (string.IsNullOrWhiteSpace(tag)) continue;
                    if (seen.Add(tag.Trim())) tags.Add(tag.Trim());
                }
            }
            tags.Sort(StringComparer.CurrentCultureIgnoreCase);
            return tags;
        }

        public static List<string> AllFolders()
        {
            List<SavedPhrase> phrases = Load();
            List<string> folders = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SavedPhrase phrase in phrases)
            {
                if (string.IsNullOrWhiteSpace(phrase.Folder)) continue;
                if (seen.Add(phrase.Folder.Trim())) folders.Add(phrase.Folder.Trim());
            }
            folders.Sort(StringComparer.CurrentCultureIgnoreCase);
            return folders;
        }

        public static StudyStats Stats()
        {
            List<SavedPhrase> phrases = Load();
            DateTime now = DateTime.Now;
            StudyStats stats = new StudyStats();
            stats.Total = phrases.Count;
            foreach (SavedPhrase phrase in phrases)
            {
                if (string.IsNullOrEmpty(phrase.Translation)) continue;
                DateTime due = phrase.Due == default(DateTime) ? now : phrase.Due;
                if (due <= now) stats.Due++;
                if (phrase.Repetitions == 0) stats.NewCards++;
                if (phrase.Reviewed != default(DateTime) && phrase.Reviewed.Date == now.Date) stats.ReviewedToday++;
                if (due > now && (!stats.NextDue.HasValue || due < stats.NextDue.Value))
                    stats.NextDue = due;
            }
            return stats;
        }

        // Grading uses the same SM-2-style scheduler as Study.cs. When the same
        // phrase is also in study.json, that card is graded too so both decks
        // stay in step.
        public static void Grade(SavedPhrase phrase, StudyGrade grade)
        {
            if (phrase == null) return;
            lock (Gate)
            {
                List<SavedPhrase> phrases = LoadUnlocked();
                SavedPhrase stored = null;
                foreach (SavedPhrase candidate in phrases)
                {
                    if (string.Equals(candidate.Id, phrase.Id, StringComparison.Ordinal) ||
                        string.Equals(PhraseText.NormalizeKey(candidate.Source), PhraseText.NormalizeKey(phrase.Source), StringComparison.Ordinal))
                    {
                        stored = candidate;
                        break;
                    }
                }
                if (stored == null) return;

                DateTime now = DateTime.Now;
                StudyCard studyMatch = null;
                foreach (StudyCard card in StudyStore.All())
                {
                    if (string.Equals(card.Source, stored.Source, StringComparison.Ordinal) &&
                        string.Equals(card.Target, stored.Target, StringComparison.Ordinal))
                    {
                        studyMatch = card;
                        break;
                    }
                }

                StudyCard updated = null;
                if (studyMatch != null)
                    updated = StudyStore.Grade(studyMatch, grade);
                if (updated != null)
                {
                    stored.Due = updated.Due;
                    stored.Reviewed = updated.Reviewed;
                    stored.IntervalDays = updated.IntervalDays;
                    stored.Repetitions = updated.Repetitions;
                    stored.Lapses = updated.Lapses;
                    stored.Ease = updated.Ease;
                }
                else
                {
                    StudyCard card = new StudyCard();
                    card.Source = stored.Source;
                    card.Translation = stored.Translation;
                    card.Detected = stored.Detected;
                    card.Target = stored.Target;
                    card.Added = stored.Added;
                    card.Due = stored.Due == default(DateTime) ? now : stored.Due;
                    card.Reviewed = stored.Reviewed;
                    card.IntervalDays = stored.IntervalDays;
                    card.Repetitions = stored.Repetitions;
                    card.Lapses = stored.Lapses;
                    card.Ease = stored.Ease <= 0 ? 2.5 : stored.Ease;
                    StudyScheduler.Apply(card, grade, now);
                    stored.Due = card.Due;
                    stored.Reviewed = card.Reviewed;
                    stored.IntervalDays = card.IntervalDays;
                    stored.Repetitions = card.Repetitions;
                    stored.Lapses = card.Lapses;
                    stored.Ease = card.Ease;
                }
                stored.Updated = now;
                SaveUnlocked(phrases);
                Notify();
            }
        }

        public static string ExportJson()
        {
            lock (Gate)
            {
                return Json.Serialize(LoadUnlocked());
            }
        }

        public static string ExportCsv()
        {
            lock (Gate)
            {
                List<SavedPhrase> phrases = LoadUnlocked();
                StringBuilder builder = new StringBuilder();
                builder.AppendLine("Source,Translation,Detected,Target,Origin,Tags,Folder,Note,Added,Updated");
                foreach (SavedPhrase phrase in phrases)
                {
                    builder.Append(CsvField(phrase.Source)).Append(',');
                    builder.Append(CsvField(phrase.Translation)).Append(',');
                    builder.Append(CsvField(phrase.Detected)).Append(',');
                    builder.Append(CsvField(phrase.Target)).Append(',');
                    builder.Append(CsvField(phrase.Origin)).Append(',');
                    builder.Append(CsvField(string.Join("; ", CleanTags(phrase.Tags).ToArray()))).Append(',');
                    builder.Append(CsvField(phrase.Folder)).Append(',');
                    builder.Append(CsvField(phrase.Note)).Append(',');
                    builder.Append(CsvField(phrase.Added.ToString("o", CultureInfo.InvariantCulture))).Append(',');
                    builder.Append(CsvField(phrase.Updated.ToString("o", CultureInfo.InvariantCulture)));
                    builder.AppendLine();
                }
                return builder.ToString();
            }
        }

        public static bool ExportFile(string path, bool csv)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                string text = csv ? ExportCsv() : ExportJson();
                File.WriteAllText(path, text, csv ? new UTF8Encoding(true) : new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex)
            {
                Logger.Write("phrases export: " + ex.Message);
                return false;
            }
        }

        public static PhraseImportResult ImportFile(string path)
        {
            PhraseImportResult result = new PhraseImportResult();
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    result.Error = "File not found.";
                    return result;
                }
                string text = File.ReadAllText(path, Encoding.UTF8);
                string extension = (Path.GetExtension(path) ?? "").ToLowerInvariant();
                string trimmed = (text ?? "").TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                string format = extension == ".csv" ? "csv"
                    : (extension == ".json" ? "json"
                    : ((trimmed.StartsWith("[", StringComparison.Ordinal) || trimmed.StartsWith("{", StringComparison.Ordinal)) ? "json" : "csv"));
                return ImportText(text, format);
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                return result;
            }
        }

        public static PhraseImportResult ImportText(string text, string format)
        {
            PhraseImportResult result = new PhraseImportResult();
            string kind = string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase) ? "csv" : "json";
            result.Format = kind;
            List<SavedPhrase> incoming = kind == "csv" ? ParseCsv(text, result) : ParseJson(text, result);
            if (incoming == null)
            {
                if (string.IsNullOrEmpty(result.Error)) result.Error = "Could not read the file.";
                return result;
            }

            lock (Gate)
            {
                List<SavedPhrase> phrases = LoadUnlocked();
                foreach (SavedPhrase item in incoming)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.Source))
                    {
                        result.Skipped++;
                        continue;
                    }
                    item.Source = CleanSource(item.Source);
                    if (item.Source.Length == 0)
                    {
                        result.Skipped++;
                        continue;
                    }

                    SavedPhrase existing = FindUnlocked(phrases, item.Source);
                    if (existing != null)
                    {
                        bool changed = false;
                        if (string.IsNullOrEmpty(existing.Translation) && !string.IsNullOrEmpty(item.Translation))
                        { existing.Translation = item.Translation; changed = true; }
                        if (string.IsNullOrEmpty(existing.Detected) && !string.IsNullOrEmpty(item.Detected))
                        { existing.Detected = item.Detected; changed = true; }
                        if (string.IsNullOrEmpty(existing.Target) && !string.IsNullOrEmpty(item.Target))
                        { existing.Target = item.Target; changed = true; }
                        if (string.IsNullOrEmpty(existing.Origin) && !string.IsNullOrEmpty(item.Origin))
                        { existing.Origin = item.Origin; changed = true; }
                        if (string.IsNullOrEmpty(existing.Folder) && !string.IsNullOrEmpty(item.Folder))
                        { existing.Folder = item.Folder; changed = true; }
                        if (string.IsNullOrEmpty(existing.Note) && !string.IsNullOrEmpty(item.Note))
                        { existing.Note = item.Note; changed = true; }
                        if (MergeTags(existing, item.Tags)) changed = true;
                        if (changed)
                        {
                            existing.Updated = DateTime.Now;
                            result.Updated++;
                        }
                        else
                        {
                            result.Skipped++;
                        }
                        continue;
                    }

                    if (phrases.Count >= MaxPhrases)
                    {
                        result.Skipped++;
                        continue;
                    }

                    item.Id = Guid.NewGuid().ToString("N");
                    item.Translation = CleanText(item.Translation);
                    item.Detected = CleanText(item.Detected);
                    item.Target = CleanText(item.Target);
                    item.Origin = CleanText(item.Origin);
                    item.Folder = CleanText(item.Folder);
                    item.Note = CleanText(item.Note);
                    item.Tags = CleanTags(item.Tags);
                    DateTime now = DateTime.Now;
                    if (item.Added == default(DateTime)) item.Added = now;
                    item.Updated = now;
                    if (item.Ease <= 0) item.Ease = 2.5;
                    if (item.Due == default(DateTime)) item.Due = now;
                    phrases.Insert(0, item);
                    result.Added++;
                }
                if (result.Added > 0 || result.Updated > 0)
                {
                    SaveUnlocked(phrases);
                    Notify();
                }
            }
            return result;
        }

        public static void Clear()
        {
            lock (Gate)
            {
                try { if (File.Exists(FilePath)) File.Delete(FilePath); }
                catch (Exception ex) { Logger.Write("phrases clear: " + ex.Message); }
                Notify();
            }
        }

        // Example sentences in context come only from data already on this PC:
        // the local concordance packs and the built-in phrasebook. Grammar is
        // read from the local grammar cache by the caller.
        public static List<ExamplePair> LocalExamples(SavedPhrase phrase, int max)
        {
            List<ExamplePair> results = new List<ExamplePair>();
            if (phrase == null || max <= 0) return results;
            string source = ConcordanceText.Lang(phrase.Detected);
            string target = ConcordanceText.Lang(phrase.Target);
            if (source == null)
                source = ArabicText.ContainsArabic(phrase.Source) ? "ar"
                    : (ChineseText.ContainsHan(phrase.Source) ? "zh" : "en");
            if (target == null)
                target = ArabicText.ContainsArabic(phrase.Translation) ? "ar"
                    : (ChineseText.ContainsHan(phrase.Translation) ? "zh" : "en");
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
                target = source == "ar" ? "en" : "ar";

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (ExamplePair extra in Colloquial.ExamplesFor(phrase.Source, source, target, Math.Min(2, max)))
                {
                    AddExample(results, seen, extra, max);
                    if (results.Count >= max) return results;
                }
            }
            catch (Exception ex)
            {
                Logger.Write("phrases phrasebook examples: " + ex.Message);
            }

            try
            {
                foreach (ExamplePair pair in ConcordanceStore.Shared.Search(phrase.Source, source, target, max, null))
                {
                    AddExample(results, seen, pair, max);
                    if (results.Count >= max) return results;
                }
            }
            catch (Exception ex)
            {
                Logger.Write("phrases concordance examples: " + ex.Message);
            }

            // If the saved meaning is in the other language, try the reverse
            // direction too and show the pair in the saved phrase's order.
            if (!string.IsNullOrEmpty(phrase.Translation) && results.Count < max)
            {
                try
                {
                    foreach (ExamplePair pair in ConcordanceStore.Shared.Search(phrase.Translation, target, source, max, null))
                    {
                        ExamplePair flipped = new ExamplePair();
                        flipped.Source = pair.Target;
                        flipped.Target = pair.Source;
                        flipped.Term = phrase.Source;
                        flipped.FromConcordance = true;
                        flipped.Origin = pair.Origin;
                        flipped.License = pair.License;
                        flipped.Register = pair.Register;
                        AddExample(results, seen, flipped, max);
                        if (results.Count >= max) break;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Write("phrases reverse examples: " + ex.Message);
                }
            }
            return results;
        }

        private static void AddExample(List<ExamplePair> results, HashSet<string> seen, ExamplePair pair, int max)
        {
            if (pair == null || string.IsNullOrWhiteSpace(pair.Source) || results.Count >= max) return;
            string key = PhraseText.NormalizeKey(pair.Source);
            if (key.Length == 0 || !seen.Add(key)) return;
            results.Add(pair);
        }

        private static string CleanSource(string value)
        {
            if (value == null) return "";
            return value.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        }

        private static string CleanText(string value)
        {
            if (value == null) return "";
            return value.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        }

        private static List<string> CleanTags(List<string> tags)
        {
            List<string> clean = new List<string>();
            if (tags == null) return clean;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in tags)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string tag = raw.Trim();
                if (tag.Length > 40) tag = tag.Substring(0, 40).Trim();
                if (tag.Length == 0) continue;
                if (!seen.Add(tag)) continue;
                clean.Add(tag);
                if (clean.Count >= MaxTags) break;
            }
            return clean;
        }

        private static bool MergeTags(SavedPhrase existing, List<string> incoming)
        {
            if (incoming == null || incoming.Count == 0) return false;
            if (existing.Tags == null) existing.Tags = new List<string>();
            bool changed = false;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string tag in existing.Tags)
                if (!string.IsNullOrWhiteSpace(tag)) seen.Add(tag.Trim());
            foreach (string raw in incoming)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string tag = raw.Trim();
                if (existing.Tags.Count >= MaxTags) break;
                if (seen.Add(tag))
                {
                    existing.Tags.Add(tag);
                    changed = true;
                }
            }
            return changed;
        }

        private static SavedPhrase FindUnlocked(List<SavedPhrase> phrases, string source)
        {
            string key = PhraseText.NormalizeKey(source);
            if (key.Length == 0) return null;
            foreach (SavedPhrase candidate in phrases)
            {
                if (candidate == null) continue;
                if (string.Equals(PhraseText.NormalizeKey(candidate.Source), key, StringComparison.Ordinal))
                    return candidate;
            }
            return null;
        }

        private static SavedPhrase AddUnlocked(List<SavedPhrase> phrases, string source, string translation, string detected, string target, string origin, out bool added)
        {
            added = false;
            SavedPhrase existing = FindUnlocked(phrases, source);
            if (existing != null)
            {
                bool changed = false;
                string cleanTranslation = CleanText(translation);
                if (string.IsNullOrEmpty(existing.Translation) && cleanTranslation.Length > 0)
                {
                    existing.Translation = cleanTranslation;
                    changed = true;
                }
                string cleanDetected = CleanText(detected);
                if (string.IsNullOrEmpty(existing.Detected) && cleanDetected.Length > 0)
                {
                    existing.Detected = cleanDetected;
                    changed = true;
                }
                string cleanTarget = CleanText(target);
                if (string.IsNullOrEmpty(existing.Target) && cleanTarget.Length > 0)
                {
                    existing.Target = cleanTarget;
                    changed = true;
                }
                string cleanOrigin = CleanText(origin);
                if (string.IsNullOrEmpty(existing.Origin) && cleanOrigin.Length > 0)
                {
                    existing.Origin = cleanOrigin;
                    changed = true;
                }
                if (changed)
                {
                    existing.Updated = DateTime.Now;
                    SaveUnlocked(phrases);
                }
                return existing;
            }
            if (phrases.Count >= MaxPhrases) return null;

            DateTime now = DateTime.Now;
            SavedPhrase phrase = new SavedPhrase();
            phrase.Id = Guid.NewGuid().ToString("N");
            phrase.Source = source;
            phrase.Translation = CleanText(translation);
            phrase.Detected = CleanText(detected);
            phrase.Target = CleanText(target);
            phrase.Origin = CleanText(origin);
            phrase.Note = "";
            phrase.Tags = new List<string>();
            phrase.Folder = "";
            phrase.Added = now;
            phrase.Updated = now;
            phrase.Due = now;
            phrase.Ease = 2.5;
            phrases.Insert(0, phrase);
            SaveUnlocked(phrases);
            added = true;
            return phrase;
        }

        private static List<SavedPhrase> LoadUnlocked()
        {
            try
            {
                if (!File.Exists(FilePath)) return new List<SavedPhrase>();
                string json = File.ReadAllText(FilePath, Encoding.UTF8);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = 16 * 1024 * 1024;
                List<SavedPhrase> phrases = serializer.Deserialize<List<SavedPhrase>>(json);
                if (phrases == null) return new List<SavedPhrase>();
                DateTime now = DateTime.Now;
                foreach (SavedPhrase phrase in phrases)
                {
                    if (phrase == null) continue;
                    phrase.Source = phrase.Source ?? "";
                    phrase.Translation = phrase.Translation ?? "";
                    phrase.Detected = phrase.Detected ?? "";
                    phrase.Target = phrase.Target ?? "";
                    phrase.Origin = phrase.Origin ?? "";
                    phrase.Note = phrase.Note ?? "";
                    phrase.Folder = phrase.Folder ?? "";
                    phrase.Tags = CleanTags(phrase.Tags);
                    phrase.Added = ToLocalTime(phrase.Added);
                    phrase.Updated = ToLocalTime(phrase.Updated);
                    phrase.Due = ToLocalTime(phrase.Due);
                    phrase.Reviewed = ToLocalTime(phrase.Reviewed);
                    if (string.IsNullOrEmpty(phrase.Id)) phrase.Id = Guid.NewGuid().ToString("N");
                    if (phrase.Added == default(DateTime)) phrase.Added = now;
                    if (phrase.Updated == default(DateTime)) phrase.Updated = phrase.Added;
                    if (phrase.Due == default(DateTime)) phrase.Due = now;
                    if (phrase.Ease <= 0) phrase.Ease = 2.5;
                }
                phrases.RemoveAll(delegate(SavedPhrase p) { return p == null || string.IsNullOrWhiteSpace(p.Source); });
                return phrases;
            }
            catch (Exception ex)
            {
                Logger.Write("phrases load: " + ex.Message);
                return new List<SavedPhrase>();
            }
        }

        private static void SaveUnlocked(List<SavedPhrase> phrases)
        {
            try
            {
                Directory.CreateDirectory(Paths.StoreDir);
                File.WriteAllText(FilePath, Json.Serialize(phrases), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Logger.Write("phrases save: " + ex.Message);
            }
        }

        private static void Notify()
        {
            EventHandler handler = Changed;
            if (handler == null) return;
            try { handler(null, EventArgs.Empty); }
            catch (Exception ex) { Logger.Write("phrases changed: " + ex.Message); }
        }

        private static string CsvField(string value)
        {
            string text = value ?? "";
            if (text.IndexOfAny(new char[] { ',', '"', '\r', '\n' }) < 0) return text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        private static List<SavedPhrase> ParseJson(string text, PhraseImportResult result)
        {
            try
            {
                string clean = (text ?? "").TrimStart('\uFEFF').Trim();
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = 16 * 1024 * 1024;
                List<SavedPhrase> list = null;
                if (clean.StartsWith("[", StringComparison.Ordinal))
                {
                    list = serializer.Deserialize<List<SavedPhrase>>(clean);
                }
                else if (clean.StartsWith("{", StringComparison.Ordinal))
                {
                    object parsed = serializer.DeserializeObject(clean);
                    Dictionary<string, object> map = parsed as Dictionary<string, object>;
                    if (map != null)
                    {
                        object inner;
                        if (map.TryGetValue("phrases", out inner) ||
                            map.TryGetValue("Phrases", out inner) ||
                            map.TryGetValue("items", out inner))
                        {
                            if (inner != null)
                                list = serializer.Deserialize<List<SavedPhrase>>(serializer.Serialize(inner));
                        }
                    }
                    if (list == null)
                    {
                        SavedPhrase single = serializer.Deserialize<SavedPhrase>(clean);
                        if (single != null) { list = new List<SavedPhrase>(); list.Add(single); }
                    }
                }
                else
                {
                    result.Error = "The file is not JSON.";
                    return null;
                }
                if (list == null) list = new List<SavedPhrase>();
                foreach (SavedPhrase phrase in list)
                {
                    if (phrase == null) continue;
                    phrase.Added = ToLocalTime(phrase.Added);
                    phrase.Updated = ToLocalTime(phrase.Updated);
                    phrase.Due = ToLocalTime(phrase.Due);
                    phrase.Reviewed = ToLocalTime(phrase.Reviewed);
                }
                return list;
            }
            catch (Exception ex)
            {
                result.Error = "Could not read JSON: " + ex.Message;
                return null;
            }
        }

        // JavaScriptSerializer writes dates as UTC and reads them back with
        // Kind=Utc. Scheduling compares against DateTime.Now, so convert to
        // local time or every card looks hours away from due.
        private static DateTime ToLocalTime(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc) return value.ToLocalTime();
            return value;
        }

        private static List<SavedPhrase> ParseCsv(string text, PhraseImportResult result)
        {
            List<List<string>> rows = ParseCsvRows((text ?? "").TrimStart('\uFEFF'));
            if (rows.Count == 0)
            {
                result.Error = "The CSV file is empty.";
                return null;
            }

            string[] defaultHeaders = new string[] { "source", "translation", "detected", "target", "origin", "tags", "folder", "note", "added", "updated" };
            string[] headers = defaultHeaders;
            int start = 0;
            if (LooksLikeHeader(rows[0]))
            {
                headers = NormalizeHeaders(rows[0]);
                start = 1;
            }

            List<SavedPhrase> list = new List<SavedPhrase>();
            for (int r = start; r < rows.Count; r++)
            {
                List<string> row = rows[r];
                if (row == null || row.Count == 0) continue;
                bool allEmpty = true;
                foreach (string cell in row)
                {
                    if (!string.IsNullOrEmpty(cell)) { allEmpty = false; break; }
                }
                if (allEmpty) continue;

                SavedPhrase phrase = new SavedPhrase();
                for (int c = 0; c < headers.Length; c++)
                {
                    string value = c < row.Count ? (row[c] ?? "") : "";
                    string header = headers[c];
                    if (header == "source" || header == "phrase" || header == "text") phrase.Source = value;
                    else if (header == "translation" || header == "meaning") phrase.Translation = value;
                    else if (header == "detected" || header == "from" || header == "source_language") phrase.Detected = value;
                    else if (header == "target" || header == "to" || header == "target_language") phrase.Target = value;
                    else if (header == "origin" || header == "source_label" || header == "where") phrase.Origin = value;
                    else if (header == "tags") phrase.Tags = SplitTags(value);
                    else if (header == "folder") phrase.Folder = value;
                    else if (header == "note" || header == "notes") phrase.Note = value;
                    else if (header == "added" || header == "date") phrase.Added = ParseDate(value);
                    else if (header == "updated") phrase.Updated = ParseDate(value);
                    else if (header == "due") phrase.Due = ParseDate(value);
                    else if (header == "interval_days" || header == "intervaldays") phrase.IntervalDays = ParseInt(value);
                    else if (header == "repetitions") phrase.Repetitions = ParseInt(value);
                    else if (header == "lapses") phrase.Lapses = ParseInt(value);
                    else if (header == "ease") phrase.Ease = ParseDouble(value);
                }
                if (string.IsNullOrWhiteSpace(phrase.Source))
                {
                    result.Skipped++;
                    continue;
                }
                list.Add(phrase);
            }
            return list;
        }

        private static List<List<string>> ParseCsvRows(string text)
        {
            List<List<string>> rows = new List<List<string>>();
            if (string.IsNullOrEmpty(text)) return rows;
            List<string> row = new List<string>();
            StringBuilder field = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else inQuotes = false;
                    }
                    else field.Append(c);
                    continue;
                }
                if (c == '"' && field.Length == 0)
                {
                    inQuotes = true;
                }
                else if (c == ',')
                {
                    row.Add(field.ToString());
                    field.Length = 0;
                }
                else if (c == '\r' || c == '\n')
                {
                    row.Add(field.ToString());
                    field.Length = 0;
                    rows.Add(row);
                    row = new List<string>();
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                }
                else
                {
                    field.Append(c);
                }
            }
            if (field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                rows.Add(row);
            }
            return rows;
        }

        private static bool LooksLikeHeader(List<string> row)
        {
            if (row == null) return false;
            foreach (string cell in row)
            {
                string header = (cell ?? "").Trim().ToLowerInvariant().Replace(" ", "_");
                if (header == "source" || header == "phrase" || header == "translation" || header == "tags")
                    return true;
            }
            return false;
        }

        private static string[] NormalizeHeaders(List<string> row)
        {
            string[] headers = new string[row.Count];
            for (int i = 0; i < row.Count; i++)
                headers[i] = (row[i] ?? "").Trim().ToLowerInvariant().Replace(" ", "_");
            return headers;
        }

        private static List<string> SplitTags(string value)
        {
            List<string> tags = new List<string>();
            if (string.IsNullOrWhiteSpace(value)) return tags;
            string[] parts = value.Split(new char[] { ';', '|', ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                string tag = part.Trim();
                if (tag.Length > 0) tags.Add(tag);
            }
            return tags;
        }

        private static DateTime ParseDate(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return default(DateTime);
            DateTime parsed;
            if (DateTime.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed))
                return parsed;
            if (DateTime.TryParse(value.Trim(), CultureInfo.CurrentCulture, DateTimeStyles.None, out parsed))
                return parsed;
            return default(DateTime);
        }

        private static int ParseInt(string value)
        {
            int parsed;
            return int.TryParse((value ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? parsed : 0;
        }

        private static double ParseDouble(string value)
        {
            double parsed;
            return double.TryParse((value ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ? parsed : 0;
        }
    }

    internal static class PhraseReview
    {
        // Saved phrases come first; any study.json card not already represented
        // by a saved phrase joins the same queue so existing study data is used.
        public static List<PhraseReviewItem> Queue(bool includeNotDue)
        {
            List<PhraseReviewItem> items = new List<PhraseReviewItem>();
            DateTime now = DateTime.Now;
            List<SavedPhrase> phrases = PhraseStore.All();
            HashSet<string> savedKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (SavedPhrase phrase in phrases)
            {
                if (phrase == null || string.IsNullOrEmpty(phrase.Translation)) continue;
                string key = PhraseText.NormalizeKey(phrase.Source);
                if (key.Length > 0) savedKeys.Add(key);
                DateTime due = phrase.Due == default(DateTime) ? now : phrase.Due;
                if (!includeNotDue && due > now) continue;
                PhraseReviewItem item = new PhraseReviewItem();
                item.Phrase = phrase;
                items.Add(item);
            }

            foreach (StudyCard card in StudyStore.All())
            {
                if (card == null || string.IsNullOrEmpty(card.Source) || string.IsNullOrEmpty(card.Translation)) continue;
                string key = PhraseText.NormalizeKey(card.Source);
                if (key.Length > 0 && savedKeys.Contains(key)) continue;
                DateTime due = card.Due == default(DateTime) ? now : card.Due;
                if (!includeNotDue && due > now) continue;
                PhraseReviewItem item = new PhraseReviewItem();
                item.Card = card;
                items.Add(item);
            }

            items.Sort(delegate(PhraseReviewItem a, PhraseReviewItem b)
            {
                DateTime da = a.Phrase != null ? a.Phrase.Due : a.Card.Due;
                DateTime db = b.Phrase != null ? b.Phrase.Due : b.Card.Due;
                return da.CompareTo(db);
            });
            return items;
        }
    }

    internal static class PhraseSelfTest
    {
        private static readonly string ArabicSample = "\u0645\u064E\u0631\u0652\u062D\u064E\u0628\u064B\u0627";
        private static readonly string ArabicPlain = "\u0645\u0631\u062D\u0628\u0627";

        public static int Run(string[] args)
        {
            string output = Arg(args, "--out");
            if (string.IsNullOrEmpty(output)) output = Path.Combine(Paths.AppDir, "phrasetest.txt");
            StringBuilder log = new StringBuilder();
            int code = 0;
            string originalSync = Paths.SyncFolder;
            string temp = Path.Combine(Path.GetTempPath(), "qalam-phrases-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(temp);
                Paths.SyncFolder = temp;

                Check(log, ref code, "normalize_arabic_diacritics",
                    string.Equals(PhraseText.NormalizeKey(ArabicSample), PhraseText.NormalizeKey(ArabicPlain), StringComparison.Ordinal));
                Check(log, ref code, "normalize_alef_variants",
                    string.Equals(PhraseText.NormalizeKey("\u0623\u064E\u0647\u0644\u0627\u064B"), PhraseText.NormalizeKey("\u0627\u0647\u0644\u0627"), StringComparison.Ordinal));
                Check(log, ref code, "normalize_punctuation_case",
                    string.Equals(PhraseText.NormalizeKey("Hello, world!"), PhraseText.NormalizeKey("  hello   world "), StringComparison.Ordinal));

                bool added = false;
                SavedPhrase first = PhraseStore.Add(ArabicSample, "Hello", "ar", "en", "Lookup", out added);
                log.AppendLine("add_first=" + (first != null) + " added=" + added);
                if (first == null || !added) code = 1;

                bool added2 = false;
                SavedPhrase dup = PhraseStore.Add(ArabicPlain, "Hello", "ar", "en", "Example", out added2);
                List<SavedPhrase> loaded = PhraseStore.Load();
                log.AppendLine("dedupe_added=" + added2 + " count=" + loaded.Count + " original=" + (loaded.Count > 0 ? loaded[0].Source : ""));
                if (added2 || loaded.Count != 1 || dup == null || loaded[0].Source != ArabicSample) code = 1;
                Check(log, ref code, "original_text_preserved", loaded.Count == 1 && loaded[0].Source == ArabicSample);

                // Star / unstar toggle.
                SavedPhrase toggled;
                bool nowStarred = PhraseStore.Toggle("No mames, g\u00fcey.", "No way, dude.", "es", "en", "Lookup", out toggled);
                Check(log, ref code, "toggle_star", nowStarred && PhraseStore.IsSaved("no mames, guey") && PhraseStore.Load().Count == 2);
                bool stillStarred = PhraseStore.Toggle("No mames, g\u00fcey!", "No way, dude.", "es", "en", "Example", out toggled);
                Check(log, ref code, "toggle_unstar_dedupe", !stillStarred && !PhraseStore.IsSaved("No mames, g\u00fcey.") && PhraseStore.Load().Count == 1);

                // Edit fields, tags, folder, note.
                string id = loaded[0].Id;
                List<string> tags = new List<string>();
                tags.Add("greeting");
                tags.Add("basics");
                bool updated = PhraseStore.Update(id, ArabicSample, "Hello there", tags, "Greetings", "Said when meeting someone");
                SavedPhrase edited = PhraseStore.Load()[0];
                log.AppendLine("edit=" + updated + " translation=" + edited.Translation + " tags=" + edited.Tags.Count + " folder=" + edited.Folder);
                if (!updated || edited.Translation != "Hello there" || edited.Tags.Count != 2 || edited.Folder != "Greetings" || edited.Source != ArabicSample) code = 1;
                Check(log, ref code, "search_arabic_diacritics", PhraseText.Matches(edited, "\u0645\u0631\u062D\u0628\u0627") && !PhraseText.Matches(edited, "goodbye"));

                SavedPhrase editClash = PhraseStore.Add("Hello, world!", "World greeting", "en", "ar", "Lookup", out added);
                bool clashUpdate = PhraseStore.Update(PhraseStore.FindBySource(ArabicSample).Id, "hello world", "Clash", null, "", "");
                log.AppendLine("edit_clash_refused=" + (!clashUpdate));
                if (editClash == null || clashUpdate) code = 1;

                // JSON export / import round trip and dedupe.
                string json = PhraseStore.ExportJson();
                PhraseStore.Clear();
                Check(log, ref code, "cleared", PhraseStore.Load().Count == 0);
                PhraseImportResult jsonImport = PhraseStore.ImportText(json, "json");
                log.AppendLine("json_import added=" + jsonImport.Added + " updated=" + jsonImport.Updated + " skipped=" + jsonImport.Skipped + " error=" + jsonImport.Error);
                if (jsonImport.Added != 2 || jsonImport.Updated != 0) code = 1;
                PhraseImportResult jsonAgain = PhraseStore.ImportText(json, "json");
                log.AppendLine("json_import_again added=" + jsonAgain.Added + " skipped=" + jsonAgain.Skipped);
                if (jsonAgain.Added != 0) code = 1;

                // CSV export / import round trip with Arabic, comma, quote, and newline.
                List<string> csvTags = new List<string>();
                csvTags.Add("travel");
                SavedPhrase csvPhrase = PhraseStore.Add("\u0643\u064A\u0641 \u062D\u0627\u0644\u0643\u061F", "How are you, \"friend\"?", "ar", "en", "Lookup", out added);
                PhraseStore.Update(csvPhrase.Id, csvPhrase.Source, csvPhrase.Translation, csvTags, "Travel", "Line one\nLine two");
                string csv = PhraseStore.ExportCsv();
                Check(log, ref code, "csv_bom_written", PhraseStore.ExportFile(Path.Combine(temp, "export.csv"), true));
                Check(log, ref code, "json_file_written", PhraseStore.ExportFile(Path.Combine(temp, "export.json"), false));
                PhraseStore.Clear();
                PhraseImportResult csvImport = PhraseStore.ImportFile(Path.Combine(temp, "export.csv"));
                SavedPhrase reimported = PhraseStore.FindBySource("\u0643\u064A\u0641 \u062D\u0627\u0644\u0643\u061F");
                log.AppendLine("csv_import added=" + csvImport.Added + " skipped=" + csvImport.Skipped + " error=" + csvImport.Error + " translation=" + (reimported == null ? "" : reimported.Translation));
                if (csvImport.Added != 3 || reimported == null || reimported.Translation != "How are you, \"friend\"?" ||
                    reimported.Tags.Count != 1 || reimported.Note.IndexOf('\n') < 0) code = 1;

                PhraseImportResult jsonFileImport = PhraseStore.ImportFile(Path.Combine(temp, "export.json"));
                log.AppendLine("json_file_import added=" + jsonFileImport.Added + " skipped=" + jsonFileImport.Skipped);
                if (jsonFileImport.Added != 0) code = 1;

                // Spaced review uses the existing StudyScheduler and study.json.
                SavedPhrase review = PhraseStore.FindBySource(ArabicSample);
                PhraseStore.Grade(review, StudyGrade.Good);
                SavedPhrase afterGood = PhraseStore.FindBySource(ArabicSample);
                log.AppendLine("grade_good interval=" + afterGood.IntervalDays + " reps=" + afterGood.Repetitions + " due=" + afterGood.Due.ToString("s"));
                Check(log, ref code, "review_schedule_persisted", afterGood.IntervalDays == 1 && afterGood.Repetitions == 1 && afterGood.Due > DateTime.Now.AddHours(-1));
                PhraseStore.Grade(afterGood, StudyGrade.Good);
                SavedPhrase afterGood2 = PhraseStore.FindBySource(ArabicSample);
                Check(log, ref code, "review_second_interval", afterGood2.IntervalDays == 3 && afterGood2.Repetitions == 2);

                HistoryEntry studyEntry = new HistoryEntry();
                studyEntry.Source = "No mames, g\u00fcey.";
                studyEntry.Translation = "No way, dude.";
                studyEntry.Detected = "es";
                studyEntry.Target = "en";
                StudyStore.Add(studyEntry);
                bool addedPhrase = false;
                PhraseStore.Add(studyEntry.Source, studyEntry.Translation, "es", "en", "Study deck", out addedPhrase);
                PhraseStore.Grade(PhraseStore.FindBySource(studyEntry.Source), StudyGrade.Easy);
                StudyCard mirrored = null;
                foreach (StudyCard card in StudyStore.All())
                    if (card.Source == studyEntry.Source) { mirrored = card; break; }
                log.AppendLine("study_mirror_interval=" + (mirrored == null ? -1 : mirrored.IntervalDays));
                Check(log, ref code, "study_card_mirrored", mirrored != null && mirrored.IntervalDays >= 3);

                PhraseStore.Add("No way, dude!", "No way, dude.", "en", "es", "Example", out addedPhrase);
                PhraseStore.Add("Otro ejemplo distinto.", "Another different example.", "es", "en", "Example", out addedPhrase);
                List<PhraseReviewItem> queue = PhraseReview.Queue(false);
                log.AppendLine("review_queue=" + queue.Count);
                Check(log, ref code, "review_queue_has_saved", queue.Count >= 1);

                string png = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output)) ?? ".", "saved-phrases.png");
                try
                {
                    SavedPhrasesWindow window = new SavedPhrasesWindow();
                    window.PrepareForRender();
                    window.RenderToPng(png);
                    log.AppendLine("rendered=" + png);
                    string reviewPng = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output)) ?? ".", "saved-phrases-review.png");
                    window.PrepareReviewForRender();
                    window.RenderToPng(reviewPng);
                    log.AppendLine("rendered_review=" + reviewPng);
                }
                catch (Exception ex)
                {
                    code = 1;
                    log.AppendLine("window_FAIL=" + ex);
                }

                // Delete from Review: saved phrase and linked study card stay gone after reload.
                bool addedReviewTest = false;
                SavedPhrase linkedDelete = PhraseStore.Add("Linked review phrase.", "Linked meaning.", "en", "ar", "Test", out addedReviewTest);
                HistoryEntry linkedEntry = new HistoryEntry();
                linkedEntry.Source = linkedDelete.Source;
                linkedEntry.Translation = linkedDelete.Translation;
                linkedEntry.Detected = linkedDelete.Detected;
                linkedEntry.Target = linkedDelete.Target;
                StudyStore.Add(linkedEntry);
                PhraseStore.Remove(linkedDelete.Id);
                StudyStore.RemoveBySource(linkedDelete.Source);
                string diskPhrases = File.ReadAllText(PhraseStore.FilePath, Encoding.UTF8);
                bool linkedGone = diskPhrases.IndexOf("Linked review phrase.", StringComparison.Ordinal) < 0;
                foreach (StudyCard card in StudyStore.Load())
                    if (string.Equals(card.Source, linkedDelete.Source, StringComparison.Ordinal)) linkedGone = false;
                Check(log, ref code, "saved_phrase_delete_persisted",
                    linkedGone && PhraseStore.FindBySource(linkedDelete.Source) == null);

                // Delete a study deck card and confirm study.json no longer has it.
                HistoryEntry studyDeleteEntry = new HistoryEntry();
                studyDeleteEntry.Source = "Standalone study card.";
                studyDeleteEntry.Translation = "Standalone meaning.";
                studyDeleteEntry.Detected = "en";
                studyDeleteEntry.Target = "ar";
                StudyStore.Add(studyDeleteEntry);
                bool studyRemoved = StudyStore.Remove(studyDeleteEntry.Source, studyDeleteEntry.Target);
                bool studyGone = true;
                foreach (StudyCard card in StudyStore.Load())
                    if (string.Equals(card.Source, studyDeleteEntry.Source, StringComparison.Ordinal)) studyGone = false;
                Check(log, ref code, "study_card_delete_persisted", studyRemoved && studyGone);

                // Review window: single delete and delete all save to disk.
                PhraseStore.Add("Review panel single delete.", "Meaning one.", "en", "ar", "Test", out addedReviewTest);
                PhraseStore.Add("Review panel keep.", "Meaning two.", "en", "ar", "Test", out addedReviewTest);
                PhraseStore.Add("Review panel no meaning.", "", "en", "ar", "Test", out addedReviewTest);
                StudyStore.Clear();
                HistoryEntry reviewCardEntry = new HistoryEntry();
                reviewCardEntry.Source = "Review panel study card.";
                reviewCardEntry.Translation = "Study card meaning.";
                reviewCardEntry.Detected = "en";
                reviewCardEntry.Target = "ar";
                StudyStore.Add(reviewCardEntry);

                SavedPhrasesWindow reviewWindow = new SavedPhrasesWindow();
                reviewWindow.PrepareReviewForRender();
                string firstReviewSource = reviewWindow.CurrentReviewSource;
                reviewWindow.DeleteReviewCurrentForTest();
                bool deletedInQueue = true;
                foreach (PhraseReviewItem item in PhraseReview.Queue(true))
                    if (string.Equals(item.Source, firstReviewSource, StringComparison.Ordinal)) deletedInQueue = false;
                bool deletedInSaved = PhraseStore.FindBySource(firstReviewSource) == null;
                bool deletedInStudy = true;
                foreach (StudyCard card in StudyStore.Load())
                    if (string.Equals(card.Source, firstReviewSource, StringComparison.Ordinal)) deletedInStudy = false;
                log.AppendLine("review_delete_current=" + firstReviewSource);
                Check(log, ref code, "review_delete_current_persisted",
                    firstReviewSource.Length > 0 && deletedInQueue && deletedInSaved && deletedInStudy);

                int reviewBeforeClear = PhraseReview.Queue(true).Count;
                int reviewCleared = reviewWindow.DeleteAllReviewCore();
                log.AppendLine("review_delete_all before=" + reviewBeforeClear + " cleared=" + reviewCleared);
                Check(log, ref code, "review_delete_all_persisted",
                    reviewBeforeClear > 0 && reviewCleared == reviewBeforeClear &&
                    PhraseReview.Queue(true).Count == 0 &&
                    PhraseStore.FindBySource("Review panel keep.") == null &&
                    PhraseStore.FindBySource("Review panel no meaning.") != null &&
                    StudyStore.Load().Count == 0);
            }
            catch (Exception ex)
            {
                code = 1;
                log.AppendLine("FAIL=" + ex);
            }
            finally
            {
                Paths.SyncFolder = originalSync;
                try { Directory.Delete(temp, true); }
                catch { }
            }
            log.AppendLine("result=" + (code == 0 ? "PASS" : "FAIL"));
            string fullOutput = Path.GetFullPath(output);
            string parent = Path.GetDirectoryName(fullOutput);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            File.WriteAllText(fullOutput, log.ToString(), Utf8.NoBom);
            Console.WriteLine(log.ToString());
            return code;
        }

        private static void Check(StringBuilder log, ref int code, string name, bool ok)
        {
            log.AppendLine(name + "=" + (ok ? "ok" : "FAIL"));
            if (!ok) code = 1;
        }

        private static string Arg(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            }
            return null;
        }
    }
}
