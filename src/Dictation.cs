// Two dictation tiers behind one row of buttons.
//
// DictationEngine is the cheap tier: Windows' own installed recognizers through
// SAPI 5 (System.Speech). Nothing is downloaded, nothing leaves the machine,
// and the picker offers only what the PC already has.
//
// WhisperDictation is the wide tier: a local whisper.cpp build, which is the
// only engine that covers the languages Windows has no recognizer for. It
// records through MCI and runs whisper-cli once per utterance. Both classes
// only ever raise text; nothing here submits it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Speech.Recognition;
using System.Text;
using System.Threading;

namespace Qalam
{
    internal sealed class DictationEngine : IDisposable
    {
        private readonly SynchronizationContext _ui;
        private readonly object _gate = new object();
        private SpeechRecognitionEngine _engine;
        private int _generation;

        public DictationEngine()
        {
            _ui = SynchronizationContext.Current;
        }

        // One utterance of final text, already trimmed. Partial hypotheses are
        // deliberately ignored: they change under the user's hands.
        public event Action<string> TextReady;

        // The recognizer itself failed: no capture device, engine died, etc.
        public event Action<string> Problem;

        public bool Running
        {
            get { lock (_gate) return _engine != null; }
        }

        public static List<RecognizerInfo> Installed()
        {
            List<RecognizerInfo> list = new List<RecognizerInfo>();
            try
            {
                foreach (RecognizerInfo info in SpeechRecognitionEngine.InstalledRecognizers())
                    list.Add(info);
            }
            catch (Exception ex)
            {
                Logger.Write("dictation enumerate: " + ex.Message);
            }
            list.Sort(delegate(RecognizerInfo a, RecognizerInfo b)
            {
                return string.Compare(a.Culture.DisplayName, b.Culture.DisplayName,
                    StringComparison.CurrentCultureIgnoreCase);
            });
            return list;
        }

        public static string Describe(RecognizerInfo info)
        {
            if (info == null) return "";
            return info.Culture.DisplayName;
        }

        public void Start(RecognizerInfo info)
        {
            if (info == null) return;
            Stop();

            int generation;
            lock (_gate) generation = ++_generation;

            SpeechRecognitionEngine engine = null;
            try
            {
                engine = new SpeechRecognitionEngine(info);
                engine.LoadGrammar(new DictationGrammar());
                engine.SpeechRecognized += delegate(object sender, SpeechRecognizedEventArgs e)
                {
                    if (e.Result == null) return;
                    string text = (e.Result.Text ?? "").Trim();
                    if (text.Length == 0) return;
                    Post(delegate { if (Current(generation)) Deliver(text); });
                };
                // Silence and noise are the normal case; they are not errors.
                engine.SpeechRecognitionRejected += delegate { };
                engine.RecognizeCompleted += delegate(object sender, RecognizeCompletedEventArgs e)
                {
                    if (e.Error == null) return;
                    string message = e.Error.Message;
                    Post(delegate { Fail(generation, message); });
                };

                lock (_gate) _engine = engine;
                engine.SetInputToDefaultAudioDevice();
                engine.RecognizeAsync(RecognizeMode.Multiple);
            }
            catch (Exception ex)
            {
                Logger.Write("dictation start: " + ex.Message);
                lock (_gate)
                {
                    if (ReferenceEquals(_engine, engine)) _engine = null;
                    _generation++;
                }
                DisposeQuietly(engine);
                RaiseProblem(ex.Message);
            }
        }

        public void Stop()
        {
            SpeechRecognitionEngine engine;
            lock (_gate)
            {
                _generation++;
                engine = _engine;
                _engine = null;
            }
            Release(engine);
        }

        public void Dispose()
        {
            Stop();
        }

        private static void DisposeQuietly(SpeechRecognitionEngine engine)
        {
            if (engine == null) return;
            try { engine.Dispose(); }
            catch { }
        }

        // Lets go of a recognizer that is no longer ours: cancel so the async
        // loop stops, then dispose off the UI thread, because disposing
        // releases the capture device and can block briefly.
        private static void Release(SpeechRecognitionEngine engine)
        {
            if (engine == null) return;
            try { engine.RecognizeAsyncCancel(); }
            catch { }
            ThreadPool.QueueUserWorkItem(delegate { DisposeQuietly(engine); });
        }

        private bool Current(int generation)
        {
            lock (_gate) return _generation == generation && _engine != null;
        }

        private void Deliver(string text)
        {
            Action<string> handler = TextReady;
            if (handler != null) handler(text);
        }

        private void Fail(int generation, string message)
        {
            if (!Current(generation)) return;

            SpeechRecognitionEngine engine;
            lock (_gate)
            {
                engine = _engine;
                _engine = null;
                _generation++;
            }
            // The recognizer died while it still held the capture device, and
            // clearing _engine leaves nothing else able to release it.
            Release(engine);
            RaiseProblem(message);
        }

        private void RaiseProblem(string message)
        {
            Action<string> handler = Problem;
            if (handler != null) handler(message);
        }

        private void Post(Action action)
        {
            if (_ui == null)
            {
                action();
                return;
            }
            _ui.Post(delegate { action(); }, null);
        }
    }

    // The wide tier. whisper.cpp is called as a subprocess, so the build needs
    // no new reference and no P/Invoke surface beyond the two winmm calls used
    // to capture audio. One utterance per press: record, transcribe, insert.
    internal sealed class WhisperDictation : IDisposable
    {
        private const string Alias = "qalamdictation";
        private const int TranscribeTimeoutMs = 180000;

        // Whisper's own language tokens. A catalog code outside this list is
        // sent as "auto" instead: whisper-cli exits on an unknown language.
        private static readonly string[] Codes = new string[]
        {
            "af", "am", "ar", "as", "az", "ba", "be", "bg", "bn", "bo", "br", "bs",
            "ca", "cs", "cy", "da", "de", "el", "en", "es", "et", "eu", "fa", "fi",
            "fo", "fr", "gl", "gu", "ha", "haw", "he", "hi", "hr", "ht", "hu", "hy",
            "id", "is", "it", "ja", "jw", "ka", "kk", "km", "kn", "ko", "la", "lb",
            "ln", "lo", "lt", "lv", "mg", "mi", "mk", "ml", "mn", "mr", "ms", "mt",
            "my", "ne", "nl", "nn", "no", "oc", "pa", "pl", "ps", "pt", "ro", "ru",
            "sa", "sd", "si", "sk", "sl", "sn", "so", "sq", "sr", "su", "sv", "sw",
            "ta", "te", "tg", "th", "tk", "tl", "tr", "tt", "uk", "ur", "uz", "vi",
            "yi", "yo", "yue", "zh"
        };

        private readonly SynchronizationContext _ui;
        private readonly object _gate = new object();
        private int _generation;
        private bool _recording;
        private bool _running;
        private string _wav = "";
        private string _language = "auto";

        public WhisperDictation()
        {
            _ui = SynchronizationContext.Current;
        }

        // One utterance of final text, already trimmed.
        public event Action<string> TextReady;

        // The engine could not record or could not transcribe.
        public event Action<string> Problem;

        // The press is fully dealt with, whether it produced text or a problem.
        public event Action Finished;

        public bool Running
        {
            get { lock (_gate) return _running; }
        }

        // True only while the microphone is live. Running stays true through
        // transcription, so callers use this to tell Stop from busy: once the
        // capture is closed a press has nothing left to stop.
        public bool Recording
        {
            get { lock (_gate) return _recording; }
        }

        public static string EnginePath()
        {
            return Path.Combine(Path.Combine(Paths.DataDir, "speech"), "whisper-cli.exe");
        }

        public static string ModelPath()
        {
            return Path.Combine(Path.Combine(Paths.DataDir, "speech"), "ggml-small-q5_1.bin");
        }

        public static bool Installed()
        {
            // Also covers the DLLs beside the executable: a folder holding only
            // the CLI and the model would fail at the first press.
            return WhisperSetup.Installed();
        }

        // Catalog codes are BCP-47 ("zh-CN"); Whisper wants the base token.
        public static string Language(string catalogCode)
        {
            string code = (catalogCode ?? "").Trim();
            if (code.Length == 0) return "auto";
            int dash = code.IndexOf('-');
            if (dash > 0) code = code.Substring(0, dash);
            code = code.ToLowerInvariant();
            return Array.IndexOf(Codes, code) >= 0 ? code : "auto";
        }

        public void Start(string catalogCode)
        {
            lock (_gate) { _generation++; }
            CloseDevice();

            string wav = Path.Combine(Path.GetTempPath(), "qalam-dictation.wav");
            try { if (File.Exists(wav)) File.Delete(wav); }
            catch { }

            // 16 kHz mono is what Whisper wants, but some endpoints (the sound
            // mapper, virtual and Bluetooth devices) refuse every explicit rate
            // outright, so a refusal falls back to the device's own default and
            // whisper resamples on its side.
            string error = Record(true);
            if (error.Length != 0)
            {
                Logger.Write("dictation 16k refused: " + error);
                CloseDevice();
                error = Record(false);
            }
            if (error.Length != 0)
            {
                CloseDevice();
                Logger.Write("dictation record: " + error);
                RaiseProblem(error);
                return;
            }

            lock (_gate)
            {
                _wav = wav;
                _language = Language(catalogCode);
                _recording = true;
                _running = true;
            }
        }

        // Stops the capture and hands the file to whisper-cli off the UI thread.
        public void Stop()
        {
            int generation;
            string wav;
            string language;
            lock (_gate)
            {
                if (!_recording) return;
                _recording = false;
                generation = ++_generation;
                wav = _wav;
                language = _language;
            }

            string error = Mci("stop " + Alias);
            if (error.Length == 0) error = Mci("save " + Alias + " \"" + wav + "\"");
            CloseDevice();
            if (error.Length != 0)
            {
                Fail(generation, error);
                return;
            }

            ThreadPool.QueueUserWorkItem(delegate { Transcribe(generation, wav, language); });
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _generation++;
                _recording = false;
                _running = false;
            }
            CloseDevice();
        }

        private void Transcribe(int generation, string wav, string language)
        {
            string text = "";
            string error = "";
            try
            {
                if (!Installed()) throw new InvalidOperationException("whisper-cli or the model is missing from " + Path.GetDirectoryName(EnginePath()));

                string prefix = Path.Combine(Path.GetTempPath(), "qalam-dictation-" + generation);
                string txt = prefix + ".txt";
                try { if (File.Exists(txt)) File.Delete(txt); }
                catch { }

                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = EnginePath();
                // Greedy, no temperature ladder: on the FLEURS clips this is
                // both faster and no less accurate than beam 5 for Arabic.
                info.Arguments = "-m \"" + ModelPath() + "\" -f \"" + wav
                    + "\" -l " + language
                    + " -t 8 -bs 1 -tp 0 -nf -nt -np -otxt -of \"" + prefix + "\"";
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;

                StringBuilder detail = new StringBuilder();
                using (Process process = new Process())
                {
                    process.StartInfo = info;
                    process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data == null) return;
                        lock (detail) detail.AppendLine(e.Data);
                    };
                    process.Start();
                    process.BeginErrorReadLine();
                    // stdout is unused but must be drained, or a chatty run blocks.
                    process.BeginOutputReadLine();

                    if (!process.WaitForExit(TranscribeTimeoutMs))
                    {
                        try { process.Kill(); }
                        catch { }
                        throw new TimeoutException("whisper-cli did not finish within three minutes.");
                    }
                    if (process.ExitCode != 0)
                    {
                        string message;
                        lock (detail) message = detail.ToString().Trim();
                        throw new InvalidOperationException(message.Length > 0
                            ? message
                            : "whisper-cli exited with " + process.ExitCode);
                    }
                }

                if (File.Exists(txt)) text = File.ReadAllText(txt, Encoding.UTF8).Trim();
                try { if (File.Exists(txt)) File.Delete(txt); }
                catch { }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            if (error.Length > 0)
            {
                Post(delegate { Fail(generation, error); });
                return;
            }

            Post(delegate
            {
                if (!Current(generation)) return;
                if (text.Length > 0) Deliver(text);
                Complete();
            });
        }

        private void Complete()
        {
            lock (_gate) _running = false;
            RaiseFinished();
        }

        private void Fail(int generation, string message)
        {
            lock (_gate)
            {
                if (_generation != generation) return;
                _recording = false;
                _running = false;
                _generation++;
            }
            RaiseProblem(message);
            RaiseFinished();
        }

        private bool Current(int generation)
        {
            lock (_gate) return _generation == generation && _running;
        }

        private void Deliver(string text)
        {
            Action<string> handler = TextReady;
            if (handler != null) handler(text);
        }

        private void RaiseProblem(string message)
        {
            Action<string> handler = Problem;
            if (handler != null) handler(message);
        }

        private void RaiseFinished()
        {
            Action handler = Finished;
            if (handler != null) handler();
        }

        private void Post(Action action)
        {
            if (_ui == null)
            {
                action();
                return;
            }
            _ui.Post(delegate { action(); }, null);
        }

        private static string Record(bool preferSixteenKhz)
        {
            string error = Mci("open new type waveaudio alias " + Alias);
            if (error.Length == 0) error = Mci("set " + Alias + " time format milliseconds");
            if (preferSixteenKhz && error.Length == 0)
                error = Mci("set " + Alias + " channels 1 samplespersec 16000 bitspersample 16");
            if (error.Length == 0) error = Mci("record " + Alias);
            return error;
        }

        private static void CloseDevice()
        {
            // Closing an alias that was never opened fails harmlessly.
            Mci("close " + Alias);
        }

        private static string Mci(string command)
        {
            StringBuilder buffer = new StringBuilder(256);
            int code = mciSendString(command, buffer, buffer.Capacity, IntPtr.Zero);
            if (code == 0) return "";
            StringBuilder message = new StringBuilder(256);
            mciGetErrorString(code, message, message.Capacity);
            return message.ToString();
        }

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern int mciSendString(string command, StringBuilder buffer, int bufferSize, IntPtr callback);

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern bool mciGetErrorString(int code, StringBuilder buffer, int capacity);
    }

    // First-run setup for the wide tier.
    //
    // The engine and the model are far too large to ship inside the app, so
    // they are fetched once into the folder the rest of the dictation code
    // already reads. Both artifacts are pinned by SHA-256: a changed upstream
    // byte aborts the install rather than leaving an engine nobody vetted.
    internal static class WhisperSetup
    {
        private const string ReleaseUrl =
            "https://github.com/ggml-org/whisper.cpp/releases/download/v1.9.2/whisper-bin-x64.zip";
        private const long ReleaseLength = 8194445L;
        private const string ReleaseSha256 = "49dcc16de826f20bd53d44f947a1ae49dfa81f86cad67a64d80820cb192d674a";

        private const string ModelUrl =
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small-q5_1.bin";
        private const long ModelLength = 190085487L;
        private const string ModelSha256 = "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb";

        // The files whisper-cli.exe imports or loads from beside itself. Every
        // CPU backend is kept: ggml picks exactly one for the machine it runs
        // on, and a download cannot know in advance which that will be.
        private static readonly Part[] Engine = new Part[]
        {
            new Part("whisper-cli.exe", 479232L, "95e3c0b0e778ad9499eb0125f97c1dcf437dd9eb4ea77050b043574f93c2631d", true),
            new Part("whisper.dll", 1368064L, "792fc523c7ad16e6b9c348e30ad5e5f591165cbcf6a80ca8d0db02a38ce3eea2", true),
            new Part("ggml.dll", 67584L, "894c6237ee7849843213906a2b6a0b371aaa6234048d465f206d910ae846fafb", true),
            new Part("ggml-base.dll", 666624L, "1482359d921b4c1b183d49db1d770f9b5e90d86a618b8b648d4845c2471ad6b0", true),
            new Part("ggml-cpu-alderlake.dll", 809984L, "d1c5411561361f7ce71ff8455ecf01f666f581b0608fa91a1dfe7d3fd6a25bd1", false),
            new Part("ggml-cpu-cannonlake.dll", 853504L, "2ef36f05fa252ff4fdcb8d42ebce1ceba4f3d3de12b93bed15bdee6237dccd63", false),
            new Part("ggml-cpu-cascadelake.dll", 850944L, "505899aaf3f99c5d714361640f561458ea97f8a09eb0614568a66bead2115cb0", false),
            new Part("ggml-cpu-haswell.dll", 811008L, "f8cf2f35a06498d783d77fde42004dd54d2f8236b0d42ac323b94bba65a603c4", false),
            new Part("ggml-cpu-icelake.dll", 850944L, "78ad143ee2e674d037b4840ef33b5748a0659762a26e0ae2b621c4f9451cbde8", false),
            new Part("ggml-cpu-sandybridge.dll", 803328L, "ee47db7dc40fb30eca73e62a05306059c2c3c42aecddf2e8d6ad7e530069b815", false),
            new Part("ggml-cpu-skylakex.dll", 852992L, "164e2793897944a43ee071ce6c0b09018088bdf4dd8b14ac0755c58849cf8c50", false),
            new Part("ggml-cpu-sse42.dll", 790016L, "7318a9a3b95a85b2453c437b274412bbbae89e5ecdf5babb19b99edc06ded063", false),
            new Part("ggml-cpu-x64.dll", 794112L, "af0f1c2f28ff9e3f472481dd969907bda85fa39d4fde17617d4bb0b389301b60", false)
        };

        private sealed class Part
        {
            public readonly string Name;
            public readonly long Length;
            public readonly string Sha256;
            public readonly bool Core;

            public Part(string name, long length, string sha256, bool core)
            {
                Name = name;
                Length = length;
                Sha256 = sha256;
                Core = core;
            }
        }

        private static string Folder
        {
            get { return Path.GetDirectoryName(WhisperDictation.EnginePath()); }
        }

        // Cheap enough for the button state: existence only. Hashes are checked
        // when installing and before anything downloaded is put in place.
        public static bool Installed()
        {
            try
            {
                string folder = Folder;
                if (folder == null || !System.IO.Directory.Exists(folder)) return false;
                foreach (Part part in Engine)
                    if (part.Core && !File.Exists(Path.Combine(folder, part.Name))) return false;
                if (!File.Exists(WhisperDictation.ModelPath())) return false;
                return CpuBackend(folder);
            }
            catch { return false; }
        }

        // A machine needs at least one CPU backend, but not a particular one:
        // a folder trimmed down to the variant this CPU loads is still usable.
        private static bool CpuBackend(string folder)
        {
            try { return System.IO.Directory.GetFiles(folder, "ggml-cpu-*.dll").Length > 0; }
            catch { return false; }
        }

        // Runs on a worker thread and reports through the caller's UI context.
        public static void Begin(Action<string> progress, Action<bool, string> done)
        {
            // The app already enables TLS 1.2 at startup, but this must not
            // depend on that: GitHub refuses anything older.
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
            catch { }

            SynchronizationContext ui = SynchronizationContext.Current;

            Action<string> report = delegate(string text)
            {
                if (progress == null) return;
                Post(ui, delegate { progress(text); });
            };

            ThreadPool.QueueUserWorkItem(delegate
            {
                string error = "";
                try { Install(report); }
                catch (AggregateException aggregate)
                {
                    // HttpClient blocks with .Result, which buries the useful
                    // message under "One or more errors occurred."
                    StringBuilder text = new StringBuilder();
                    foreach (Exception inner in aggregate.Flatten().InnerExceptions)
                    {
                        if (text.Length > 0) text.Append(" ");
                        text.Append(inner.Message);
                    }
                    error = text.ToString();
                }
                catch (Exception ex) { error = ex.Message; }

                if (error.Length > 0) Logger.Write("whisper setup: " + error);
                if (done == null) return;

                bool ok = error.Length == 0;
                string message = ok
                    ? "Whisper is ready \u2014 press Dictate and speak."
                    : "Whisper setup failed: " + error;
                Post(ui, delegate { done(ok, message); });
            });
        }

        private static void Install(Action<string> report)
        {
            string folder = Folder;
            System.IO.Directory.CreateDirectory(folder);

            bool engine = !EngineReady(folder);
            bool model = !Present(folder, Path.GetFileName(WhisperDictation.ModelPath()), ModelLength, ModelSha256);
            if (!engine && !model)
            {
                report("Whisper is already installed.");
                return;
            }

            long total = (engine ? ReleaseLength : 0L) + (model ? ModelLength : 0L);
            long before = 0L;

            if (engine)
            {
                string zip = Path.Combine(folder, "whisper-bin-x64.zip.part");
                try
                {
                    Download(ReleaseUrl, zip, ReleaseLength, "Downloading the Whisper engine", before, total, report);
                    if (!string.Equals(Sha256(zip), ReleaseSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("the engine archive did not match its pinned SHA-256.");
                    Extract(zip, folder);
                }
                finally { TryDelete(zip); }
                before += ReleaseLength;
            }

            if (model)
            {
                string part = Path.Combine(folder, "ggml-small-q5_1.bin.part");
                try
                {
                    Download(ModelUrl, part, ModelLength, "Downloading the speech model", before, total, report);
                    if (!string.Equals(Sha256(part), ModelSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("the speech model did not match its pinned SHA-256.");
                    File.Copy(part, WhisperDictation.ModelPath(), true);
                }
                finally { TryDelete(part); }
            }

            if (!Installed())
                throw new InvalidOperationException("the downloaded files are not usable; check free disk space and try again.");
        }

        private static bool EngineReady(string folder)
        {
            foreach (Part part in Engine)
                if (part.Core && !File.Exists(Path.Combine(folder, part.Name))) return false;
            return CpuBackend(folder);
        }

        private static void Download(string url, string path, long expected, string label,
            long before, long total, Action<string> report)
        {
            using (HttpClient client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromMinutes(30);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Qalam");

                using (HttpResponseMessage response =
                    client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).Result)
                {
                    response.EnsureSuccessStatusCode();
                    long? offered = response.Content.Headers.ContentLength;
                    if (offered.HasValue && offered.Value != expected)
                        throw new InvalidOperationException("the server offered " + offered.Value
                            + " bytes where " + expected + " were expected.");

                    using (Stream input = response.Content.ReadAsStreamAsync().Result)
                    using (FileStream output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[131072];
                        long done = 0L;
                        long reported = 0L;
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            output.Write(buffer, 0, read);
                            done += read;
                            if (reported == 0L || done - reported >= 1048576L)
                            {
                                reported = done;
                                report(label + " \u2014 " + Percent(before + done, total) + "%");
                            }
                        }
                        if (reported != done) report(label + " \u2014 100%");
                    }
                }
            }
        }

        // Entries in the release archive live under Release/, so match by name.
        private static void Extract(string zip, string folder)
        {
            using (ZipArchive archive = ZipFile.OpenRead(zip))
            {
                foreach (Part part in Engine)
                {
                    ZipArchiveEntry entry = Find(archive, part.Name);
                    if (entry == null)
                        throw new InvalidOperationException(part.Name + " is missing from the release archive.");

                    string target = Path.Combine(folder, part.Name);
                    string staging = target + ".new";
                    try
                    {
                        using (Stream input = entry.Open())
                        using (FileStream output = new FileStream(staging, FileMode.Create, FileAccess.Write, FileShare.None))
                            input.CopyTo(output);

                        if (!string.Equals(Sha256(staging), part.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(part.Name + " did not match its pinned SHA-256.");
                        File.Copy(staging, target, true);
                    }
                    finally { TryDelete(staging); }
                }
            }
        }

        private static ZipArchiveEntry Find(ZipArchive archive, string name)
        {
            foreach (ZipArchiveEntry entry in archive.Entries)
                if (string.Equals(Path.GetFileName(entry.FullName), name, StringComparison.OrdinalIgnoreCase))
                    return entry;
            return null;
        }

        private static bool Present(string folder, string name, long length, string sha256)
        {
            try
            {
                string path = Path.Combine(folder, name);
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length != length) return false;
                return string.Equals(Sha256(path), sha256, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static string Sha256(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                StringBuilder text = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) text.Append(hash[i].ToString("x2"));
                return text.ToString();
            }
        }

        private static string Percent(long done, long total)
        {
            if (total <= 0L) return "0";
            long percent = done * 100L / total;
            if (percent < 0L) percent = 0L;
            if (percent > 100L) percent = 100L;
            return percent.ToString();
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { }
        }

        private static void Post(SynchronizationContext ui, Action action)
        {
            if (ui == null) { action(); return; }
            ui.Post(delegate { action(); }, null);
        }
    }
}
