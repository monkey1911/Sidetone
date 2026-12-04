// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone for Android. The on-device self-test, run by CI on an Android 11 emulator (and by
* anyone, with the "selftest" extra): the parts that only Android can check. The vocoder library
* loads and round-trips speech, the folders are the app's own and settings save there, the audio
* backend lists devices and opens an output (and the microphone when it's allowed), the platform's
* text to speech makes audio, the keystore remembers a password, and the demo console is on show.
* Results go to logcat (tag "sidetone"): PASS and FAIL lines, then ALL ANDROID CHECKS PASSED.
*/

using Android.App;
using Log = Android.Util.Log;
using Avalonia.Threading;
using dvmconsole;

namespace Sidetone.Droid
{
    public static class DeviceSelfTest
    {
        private static int failures, checks;

        private static void Check(bool ok, string what)
        {
            checks++;
            if (!ok)
                failures++;
            Log.Info(AndroidPlatform.LogTag, $"{(ok ? "PASS" : "FAIL")}: {what}");
        }

        private static void Try(string what, Func<bool> test)
        {
            try { Check(test(), what); }
            catch (Exception ex) { Check(false, $"{what} ({ex.GetType().Name}: {ex.Message})"); }
        }

        /// <summary>Runs the checks a few seconds after the activity is up (the view needs to be made).</summary>
        public static void RunSoon(Activity activity)
        {
            Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(4));
                Run();
            });
        }

        private static void Run()
        {
            failures = checks = 0;
            Log.Info(AndroidPlatform.LogTag, $"sidetone android self-test (Sidetone {typeof(DeviceSelfTest).Assembly.GetName().Version}, Android API {(int)Android.OS.Build.VERSION.SdkInt})");

            Try("vocoder: libvocoder loads, and IMBE encodes and decodes a second of speech-like audio", () =>
            {
                MBEEncoder encoder = new MBEEncoder(MBE_MODE.IMBE_88BIT);
                MBEDecoder decoder = new MBEDecoder(MBE_MODE.IMBE_88BIT);
                byte[] cw = new byte[11];
                short[] heard = new short[160];
                double energy = 0;
                for (int f = 0; f < 50; f++)
                {
                    short[] frame = new short[160];
                    for (int i = 0; i < 160; i++)
                    {
                        double t = (f * 160 + i) / 8000.0;
                        frame[i] = (short)(6000 * (Math.Sin(2 * Math.PI * 140 * t) + 0.5 * Math.Sin(2 * Math.PI * 280 * t) + 0.3 * Math.Sin(2 * Math.PI * 700 * t)) / 1.8);
                    }
                    encoder.encode(frame, cw);
                    decoder.decode(cw, heard);
                    if (f >= 10)
                        energy += heard.Sum(s => (double)s * s);
                }
                return energy > 0;
            });

#if !PLAY
            // an external AMBE vocoder library: CI's check script puts the Windows console's stub, built freestanding (no C
            // library, as the real port's libambe.so is), in the app's own storage, where Settings copies a chosen one
            string ambeStub = Path.Combine(AndroidPlatform.Instance.AppContext.FilesDir.AbsolutePath, "ambe-stub", "libambe-stub.so");
            if (File.Exists(ambeStub))
            {
                Try("vocoder: an external AMBE library without a C library loads from the app's own storage, and P25 decodes through it", () =>
                {
                    bool used = ExternalAmbe.Use(ambeStub, retry: true);
                    VoiceDecoder decoder = new VoiceDecoder(VoiceCodec.Imbe);
                    short[] heard = new short[160];
                    byte[] cw = new byte[11];
                    cw[0] = 0x80;
                    decoder.decode(cw, heard);
                    bool ok = used && decoder.External && heard[0] == 1 && heard[80] == 1001;
                    ExternalAmbe.Use(null);
                    return ok;
                });
            }
            else
                Log.Info(AndroidPlatform.LogTag, "SKIP: external AMBE vocoder: no stub library in the app's storage (CI's check script puts one there)");
#endif

            Try("folders: settings, data and logs are in the app's own storage, and settings save there", () =>
            {
                string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                string files = AndroidPlatform.Instance.AppContext.FilesDir.AbsolutePath;
                AppSettings s = new AppSettings { HardwarePttKey = 25 };
                string path = Path.Combine(config, "sidetone", "selftest.json");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                s.Save(path);
                AppSettings back = AppSettings.Load(path, out _);
                File.Delete(path);
                return config.StartsWith(files, StringComparison.Ordinal) && AppSettings.DefaultPath.StartsWith(files, StringComparison.Ordinal) &&
                       LogFiles.DefaultFolder.StartsWith(files, StringComparison.Ordinal) && back.HardwarePttKey == 25;
            });

            Try("audio: Android's devices are listed and an output plays a block", () =>
            {
                AudioDeviceList list = AudioBackend.Current.ListDevices();
                using IAudioOutput output = AudioBackend.Current.OpenOutput(null);
                bool failed = false;
                output.Failed += _ => failed = true;
                for (int i = 0; i < 5; i++)
                    output.Write(new short[160]);
                return AudioBackend.Current.Name == "Android" && list.Outputs.Count > 0 && !failed;
            });

            Try("audio: a sound after a second or more of quiet gets 150 ms of silence first (the talk permit tone was swallowed); none sooner", () =>
            {
                long second = System.Diagnostics.Stopwatch.Frequency, t0 = 1000 * second;
                return AndroidOutput.SilenceBefore(t0 + second, t0) == AndroidOutput.WakeSamples && AndroidOutput.WakeSamples == 1200 &&
                       AndroidOutput.SilenceBefore(t0 + second / 2, t0) == 0 && AndroidOutput.SilenceBefore(t0 - second, t0) == 0;
            });

            Try("audio: the microphone opens when it's allowed (refused plainly when not)", () =>
            {
                if (!AndroidPlatform.Instance.HasMicrophone)
                {
                    try { AudioBackend.Current.OpenInput(null); return false; }
                    catch (InvalidOperationException ex) { return ex.Message.Contains("microphone"); }
                }
                using IAudioInput input = AudioBackend.Current.OpenInput(null);
                int blocks = 0;
                input.Block += _ => Interlocked.Increment(ref blocks);
                Thread.Sleep(600);
                return blocks > 5;
            });

            Try("web streams: an MP3 stream from a local server plays through Android's audio (and its activity shows)", () =>
            {
                byte[] mp3;
                using (Stream res = typeof(DeviceSelfTest).Assembly.GetManifestResourceStream("voice.mp3"))
                using (MemoryStream ms = new MemoryStream())
                {
                    res.CopyTo(ms);
                    mp3 = ms.ToArray();
                }
                System.Net.Sockets.TcpListener server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                server.Start();
                int port = ((System.Net.IPEndPoint)server.LocalEndpoint).Port;
                Task serving = Task.Run(() =>
                {
                    try
                    {
                        using System.Net.Sockets.TcpClient client = server.AcceptTcpClient();
                        using System.Net.Sockets.NetworkStream ns = client.GetStream();
                        byte[] request = new byte[4096];
                        ns.Read(request, 0, request.Length);
                        byte[] head = System.Text.Encoding.ASCII.GetBytes("HTTP/1.0 200 OK\r\nContent-Type: audio/mpeg\r\n\r\n");
                        ns.Write(head);
                        for (int i = 0; i < 2; i++)
                            ns.Write(mp3);
                    }
                    catch (Exception) { /* the player hung up */ }
                });
                string cpPath = Path.Combine(Path.GetTempPath(), "sidetone-stream-selftest.yml");
                File.WriteAllText(cpPath, "systems:\n  - { name: \"Test\", identity: \"T\", address: \"127.0.0.1\", port: 62031, peerId: 9000001, rid: \"9000001\", password: \"x\" }\n" +
                                          "zones:\n  - name: \"A\"\n    channels:\n      - { name: \"A1\", system: \"Test\", tgid: \"601\", mode: \"p25\" }\n" +
                                          $"    web_streams:\n      - {{ name: \"Feed\", url: \"http://127.0.0.1:{port}/feed\" }}\n");
                try
                {
                    Codeplug cp = CodeplugLoader.Load(cpPath);
                    DispatchConsole c = new DispatchConsole(cp, cp.Systems[0], TimeSpan.FromSeconds(120), null);
                    ConsoleStream feed = c.Streams.Single();
                    c.ToggleStream(feed);
                    bool heard = false;
                    for (int i = 0; i < 300 && !heard; i++)
                    {
                        heard = feed.State == StreamState.Receiving;
                        Thread.Sleep(10);
                    }
                    bool played = heard && feed.On;
                    c.ToggleStream(feed);
                    return played && !feed.On && feed.State == StreamState.Off;
                }
                finally
                {
                    server.Stop();
                    File.Delete(cpPath);
                }
            });

            Try("sharing: a recording gets a content:// URI from the FileProvider, readable by the app it goes to; nothing outside the recordings folder does", () =>
            {
                string day = Path.Combine(DispatchConsole.DefaultRecordingsFolder, "Selftest", "2026-11-22");
                Directory.CreateDirectory(day);
                string a = Path.Combine(day, "173840_Tac_1_TG101_RX_Unit_12.opus"), b = Path.Combine(day, "174000_Tac_1_TG101_TX_9000001.opus");
                File.WriteAllText(a, "x");
                File.WriteAllText(b, "x");
                try
                {
                    Android.Content.Intent one = AndroidPlatform.Instance.ShareIntent(new[] { a }, "test");
                    Android.Content.Intent both = AndroidPlatform.Instance.ShareIntent(new[] { a, b }, "test");
#pragma warning disable CA1422, CS0618 // the typed overload is Android 13+
                    Android.Net.Uri uri = one.GetParcelableExtra(Android.Content.Intent.ExtraStream) as Android.Net.Uri;
#pragma warning restore CA1422, CS0618
                    bool outsideRefused = false;
                    try { AndroidPlatform.Instance.ShareIntent(new[] { AppSettings.DefaultPath }, "test"); }
                    catch (Java.Lang.IllegalArgumentException) { outsideRefused = true; }
                    return uri != null && uri.Scheme == "content" && uri.Authority == AndroidPlatform.FilesAuthority && uri.Path.StartsWith("/recordings/", StringComparison.Ordinal) &&
                           one.Action == Android.Content.Intent.ActionSend && both.Action == Android.Content.Intent.ActionSendMultiple && both.ClipData?.ItemCount == 2 &&
                           (one.Flags & Android.Content.ActivityFlags.GrantReadUriPermission) != 0 && one.Type == "audio/ogg" && outsideRefused;
                }
                finally
                {
                    Directory.Delete(Path.Combine(DispatchConsole.DefaultRecordingsFolder, "Selftest"), true);
                }
            });

            Try("text to speech: Android's engine is used and says a sentence, levelled like any announcement", () =>
            {
                SpeechEngine e = Speech.Choose(null, null, out string why);
                if (e == null || e.Kind != SpeechEngineKind.Platform)
                    return false;
                try
                {
                    short[] said = Speech.Synthesize(e, "Sidetone self test.");
                    return said.Length > 4000 && Math.Abs(WavFile.SpeechLevelDb(said) - VoiceProcessor.TargetDb) < 3;
                }
                catch (ArgumentException ex) when (ex.Message.Contains("didn't start") || ex.Message.Contains("couldn't start"))
                {
                    Log.Info(AndroidPlatform.LogTag, $"  (no text-to-speech engine on this device: {ex.Message})");
                    return true;    // an emulator image may have none; the device without one is told why
                }
            });

            Try("keystore: a key file password is remembered, encrypted, and forgotten", () =>
            {
                string keyFile = "/selftest/demo.ekc";
                bool stored = SecretStore.Store(keyFile, "s3cret");
                string back = SecretStore.Lookup(keyFile);
                bool cleared = SecretStore.Clear(keyFile);
                return stored && back == "s3cret" && cleared && SecretStore.Lookup(keyFile) == null;
            });

            Try("debug log: it's in the app's own storage and has this start written down", () =>
            {
                string files = AndroidPlatform.Instance.AppContext.FilesDir.AbsolutePath;
                string today = Directory.GetFiles(DebugLog.Folder, "debug-*.log").OrderBy(f => f).Last();
                string text = File.ReadAllText(today);
                return DebugLog.Folder.StartsWith(files, StringComparison.Ordinal) && text.Contains("start: Sidetone") && text.Contains("app: activity created (self-test)");
            });

            Try("hardware PTT: with Device PTT key off, a key broadcast from another app is ignored; allowed, Zebra's key broadcasts, Sonim's, Kodiak's, the LEX L11's, PoC radios' and MCPTT's PTT intents and Sidetone's PTT_DOWN/UP key the console (screen off or locked)", () =>
            {
                AndroidPlatform p = AndroidPlatform.Instance;
                ConsoleService.PttBroadcasts r = new ConsoleService.PttBroadcasts();
                p.Apply(new AppSettings { HardwarePttKey = (int)Android.Views.Keycode.ButtonL2 }, null);
                r.OnReceive(p.AppContext, new Android.Content.Intent("org.sidetone.app.PTT_DOWN"));
                string before = File.ReadAllText(Directory.GetFiles(DebugLog.Folder, "debug-*.log").OrderBy(f => f).Last());
                bool ignored = before.Contains("org.sidetone.app.PTT_DOWN: ignored (Settings, Device PTT key, is off)") && !before.Contains("PTT_DOWN down: keyed");
                p.Apply(new AppSettings { HardwarePttKey = (int)Android.Views.Keycode.ButtonL2, PttFromBroadcasts = true }, null);
                try
                {
                    Android.Content.Intent Zebra(Android.Views.KeyEventActions a)
                    {
                        Android.Content.Intent i = new Android.Content.Intent("com.symbol.button.L2");
                        i.PutExtra(Android.Content.Intent.ExtraKeyEvent, new Android.Views.KeyEvent(a, Android.Views.Keycode.ButtonL2));
                        return i;
                    }
                    r.OnReceive(p.AppContext, Zebra(Android.Views.KeyEventActions.Down));
                    r.OnReceive(p.AppContext, Zebra(Android.Views.KeyEventActions.Up));
                    r.OnReceive(p.AppContext, new Android.Content.Intent("org.sidetone.app.PTT_DOWN"));
                    r.OnReceive(p.AppContext, new Android.Content.Intent("org.sidetone.app.PTT_UP"));
                    // Sonim's firmware sends to the declared receiver; Kodiak-style carries the direction in the key event
                    PttKeyReceiver declared = new PttKeyReceiver();
                    declared.OnReceive(p.AppContext, new Android.Content.Intent(PttIntents.SonimDown));
                    declared.OnReceive(p.AppContext, new Android.Content.Intent(PttIntents.SonimUp));
                    r.OnReceive(p.AppContext, new Android.Content.Intent(PttIntents.LexDown));
                    r.OnReceive(p.AppContext, new Android.Content.Intent(PttIntents.LexUp));
                    r.OnReceive(p.AppContext, new Android.Content.Intent(PttIntents.PocDown));
                    r.OnReceive(p.AppContext, new Android.Content.Intent(PttIntents.PocUp));
                    Android.Content.Intent kodiak = new Android.Content.Intent(PttIntents.Kodiak);
                    kodiak.PutExtra(Android.Content.Intent.ExtraKeyEvent, new Android.Views.KeyEvent(Android.Views.KeyEventActions.Down, (Android.Views.Keycode)228));
                    declared.OnReceive(p.AppContext, kodiak);
                    // the MCPTT key action, which a Sonim XP10 matches Sidetone by
                    foreach (Android.Views.KeyEventActions a in new[] { Android.Views.KeyEventActions.Up, Android.Views.KeyEventActions.Down, Android.Views.KeyEventActions.Up })
                    {
                        Android.Content.Intent mcptt = new Android.Content.Intent(PttIntents.Mcptt);
                        mcptt.PutExtra(Android.Content.Intent.ExtraKeyEvent, new Android.Views.KeyEvent(a, (Android.Views.Keycode)228));
                        declared.OnReceive(p.AppContext, mcptt);
                    }
                    string log = File.ReadAllText(Directory.GetFiles(DebugLog.Folder, "debug-*.log").OrderBy(f => f).Last());
                    return ignored && log.Contains("com.symbol.button.L2: KEYCODE_BUTTON_L2 down") && !log.Contains("KEYCODE_BUTTON_L2 down (not the learned") &&
                           log.Contains("org.sidetone.app.PTT_DOWN down: keyed") && log.Contains("org.sidetone.app.PTT_UP up: keyed") &&
                           log.Contains("com.sonim.intent.action.PTT_KEY_DOWN down: keyed") && log.Contains("com.sonim.intent.action.PTT_KEY_UP up: keyed") &&
                           log.Contains("ACTION_PTT_BUTTON_DOWN down: keyed") && log.Contains("ACTION_PTT_BUTTON_UP up: keyed") &&
                           log.Contains("android.intent.action.PTT.down down: keyed") && log.Contains("android.intent.action.PTT.up up: keyed") &&
                           log.Contains("com.kodiak.intent.action.PTT_BUTTON KEYCODE_12 down: keyed") &&
                           log.Contains("CRITICAL_COMMUNICATION_CONTROL_KEY KEYCODE_12 down: keyed") && log.Contains("CRITICAL_COMMUNICATION_CONTROL_KEY KEYCODE_12 up: keyed");
                }
                finally { p.Apply(new AppSettings(), null); }
            });

            Try("hardware PTT: with Device PTT key off, a PTT key's broadcast brings up the offer to allow it (by maker), and a Zebra one doesn't", () =>
            {
                AndroidPlatform p = AndroidPlatform.Instance;
                string Shown()
                {
                    using ManualResetEventSlim read = new ManualResetEventSlim(false);
                    string s = null;
                    Dispatcher.UIThread.Post(() => { s = App.SingleView?.PttPromptShown; read.Set(); });
                    return read.Wait(TimeSpan.FromSeconds(10)) ? s : "timed out";
                }
                void Clear()
                {
                    using ManualResetEventSlim done = new ManualResetEventSlim(false);
                    Dispatcher.UIThread.Post(() => { App.SingleView?.ClearPttPrompt(); done.Set(); });
                    done.Wait(TimeSpan.FromSeconds(10));
                }
                p.Apply(new AppSettings(), null);
                Clear();
                PttIntents.Handle(new Android.Content.Intent(PttIntents.Zebra[0]));
                string zebra = Shown();
                PttIntents.Handle(new Android.Content.Intent(PttIntents.LexDown));
                string lex = Shown();
                PttIntents.Handle(new Android.Content.Intent(PttIntents.SonimDown));
                string sonim = Shown();
                PttIntents.Handle(new Android.Content.Intent(PttIntents.PocDown));
                string other = Shown();
                Clear();
                return zebra == null && lex == "Motorola PTT key detected" && sonim == "Sonim PTT key detected" && other == "PTT key detected" && Shown() == null;
            });

            Try("hardware PTT: a learned key is named the way Settings shows it", () =>
                SettingsOverlay.KeyLabel(Android.Views.KeyEvent.KeyCodeToString(Android.Views.Keycode.VolumeDown), 25) == "Volume down");

            Try("hardware PTT: a key with only a scan code (the LEX L11's PTT, 744) is learned and keys the console; another scan code, or no code at all, doesn't", () =>
            {
                AndroidPlatform p = AndroidPlatform.Instance;
                Android.Views.KeyEvent Key(Android.Views.KeyEventActions a, int scan) =>
                    new Android.Views.KeyEvent(0, 0, a, Android.Views.Keycode.Unknown, 0, (Android.Views.MetaKeyStates)0, 0, scan);
                int id = 0;
                string name = null;
                using ManualResetEventSlim got = new ManualResetEventSlim(false);
                p.LearnPttKey((n, s) => { id = n; name = s; got.Set(); });
                try
                {
                    bool noCode = !p.OnKey(Key(Android.Views.KeyEventActions.Down, 0));
                    bool taken = p.OnKey(Key(Android.Views.KeyEventActions.Down, 744)) && got.Wait(TimeSpan.FromSeconds(10));
                    p.Apply(new AppSettings { HardwarePttKey = id }, null);
                    bool other = p.OnKey(Key(Android.Views.KeyEventActions.Down, 745)) || p.OnKey(Key(Android.Views.KeyEventActions.Down, 0));
                    bool down = p.OnKey(Key(Android.Views.KeyEventActions.Down, 744)), up = p.OnKey(Key(Android.Views.KeyEventActions.Up, 744));
                    return noCode && taken && id == -744 && SettingsOverlay.KeyLabel(name, id) == "Scan code 744" && !other && down && up;
                }
                finally
                {
                    p.CancelLearn();
                    p.Apply(new AppSettings(), null);
                }
            });

            bool shown = false;
            ManualResetEventSlim done = new ManualResetEventSlim(false);
            Dispatcher.UIThread.Post(() =>
            {
                ConsoleView v = App.SingleView;
                shown = v != null && v.ActiveConsole != null && v.ActiveConsole.Channels.Count > 0 && v.IsEffectivelyVisible;
                done.Set();
            });
            done.Wait(TimeSpan.FromSeconds(10));
            Check(shown, "the demo console is on show");

            Log.Info(AndroidPlatform.LogTag, failures == 0 ? $"ALL ANDROID CHECKS PASSED ({checks})" : $"{failures} ANDROID CHECK(S) FAILED");
        }
    } // public static class DeviceSelfTest
}
