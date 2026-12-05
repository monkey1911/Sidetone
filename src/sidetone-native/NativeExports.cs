// SPDX-License-Identifier: AGPL-3.0-only
/*
** JNI entry points for the Sidetone ATAK plugin: the Java class com.sidetone.atak.SidetoneNative
** declares these as static native methods. No C glue: each export takes JNIEnv* and calls
** the JNI function table itself. Nothing may throw out of an export (it would take ATAK down with it).
*/

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using dvmconsole;
using Sidetone.Core;

namespace Sidetone.Native
{
    public static unsafe class NativeExports
    {
        // JNINativeInterface slots, fixed by the JNI specification
        private const int NewStringUTF = 167, GetStringUTFChars = 169, ReleaseStringUTFChars = 170;

        private static readonly object gate = new object();
        private static DispatchConsole console;
        private static Thread loop;
        private static volatile bool running;
        private static int systemCount;
        // calls into the console run on its own thread (it isn't thread-safe): queued here, run between Ticks
        private static readonly ConcurrentQueue<Action> calls = new ConcurrentQueue<Action>();
        private static AutoResetEvent wake;

        /// <summary>String version()</summary>
        [UnmanagedCallersOnly(EntryPoint = "Java_com_sidetone_atak_SidetoneNative_version")]
        public static IntPtr Version(IntPtr env, IntPtr cls) => ToJava(env, Guard(() => DispatchConsole.Version));

        /// <summary>String start(String codeplugPath, String stateDir): "" when started, else why not.</summary>
        [UnmanagedCallersOnly(EntryPoint = "Java_com_sidetone_atak_SidetoneNative_start")]
        public static IntPtr Start(IntPtr env, IntPtr cls, IntPtr codeplugPath, IntPtr stateDir)
        {
            string cp = FromJava(env, codeplugPath), dir = FromJava(env, stateDir);
            return ToJava(env, Guard(() => StartConsole(cp, dir)));
        }

        /// <summary>String status(): connection count and the latest log lines.</summary>
        [UnmanagedCallersOnly(EntryPoint = "Java_com_sidetone_atak_SidetoneNative_status")]
        public static IntPtr Status(IntPtr env, IntPtr cls) => ToJava(env, Guard(StatusText));

        /// <summary>
        /// String state(): for the pane's cards, one tab-separated line per item. First "console", connected systems,
        /// systems, focused channel (0-based), audio backend; then per channel: name, talkgroup text, listening (1/0),
        /// activity (ChannelActivity), status text, muted (1/0). "stopped" when no console runs.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "Java_com_sidetone_atak_SidetoneNative_state")]
        public static IntPtr State(IntPtr env, IntPtr cls) => ToJava(env, Guard(() => OnConsole(c =>
        {
            static string F(object v) => (v?.ToString() ?? string.Empty).Replace('\t', ' ').Replace('\n', ' ');
            string vocoder = ExternalAmbe.LoadedPath != null ? "external vocoder" : "built-in vocoder";
            IEnumerable<string> lines = new[] { string.Join("\t", "console", c.ConnectedCount, systemCount, c.FocusIndex, F(AudioBackend.Current.Name), vocoder) }
                .Concat(c.Channels.Select(ch =>
                {
                    ChannelStatus st = c.GetStatus(ch);
                    return string.Join("\t", F(ch.Cfg.Name), F(ch.TgText), ch.Selected ? 1 : 0, st.Activity, F(st.Text), st.Muted ? 1 : 0);
                }));
            return string.Join("\n", lines);
        })));

        /// <summary>void ptt(boolean down): hold-to-talk on the focused channel.</summary>
        [UnmanagedCallersOnly(EntryPoint = "Java_com_sidetone_atak_SidetoneNative_ptt")]
        public static void Ptt(IntPtr env, IntPtr cls, byte down) => Guard(() => OnConsole(c => { c.HoldToTalk(down != 0); return null; }));

        /// <summary>void focus(int index): the channel PTT transmits on.</summary>
        [UnmanagedCallersOnly(EntryPoint = "Java_com_sidetone_atak_SidetoneNative_focus")]
        public static void Focus(IntPtr env, IntPtr cls, int index) => Guard(() => OnConsole(c => { c.SetFocus(index); return null; }));

        /// <summary>void toggleListen(int index): starts or stops listening to a channel.</summary>
        [UnmanagedCallersOnly(EntryPoint = "Java_com_sidetone_atak_SidetoneNative_toggleListen")]
        public static void ToggleListen(IntPtr env, IntPtr cls, int index) => Guard(() => OnConsole(c =>
        {
            if (index >= 0 && index < c.Channels.Count)
                c.ToggleSelect(c.Channels[index]);
            return null;
        }));

        /// <summary>void stop()</summary>
        [UnmanagedCallersOnly(EntryPoint = "Java_com_sidetone_atak_SidetoneNative_stop")]
        public static void Stop(IntPtr env, IntPtr cls) => Guard(() => { StopConsole(); return null; });

        static NativeExports()
        {
            // .NET looks for libvocoder next to the host program (ATAK's is /system/bin/app_process64): load it from beside libsidetone
            NativeLibrary.SetDllImportResolver(typeof(MBEEncoder).Assembly, (name, assembly, path) =>
                name == "libvocoder" && OwnFolder() is string dir && NativeLibrary.TryLoad(Path.Combine(dir, "libvocoder.so"), out IntPtr h) ? h : IntPtr.Zero);
        }

        /// <summary>The folder libsidetone.so was loaded from, or null.</summary>
        private static string OwnFolder()
        {
            delegate* unmanaged<IntPtr, IntPtr, IntPtr> self = &Version;
            return dladdr((IntPtr)self, out DlInfo info) != 0 && info.FileName != IntPtr.Zero
                ? Path.GetDirectoryName(Marshal.PtrToStringUTF8(info.FileName)) : null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DlInfo { public IntPtr FileName, FileBase, SymbolName, SymbolAddress; }

        [DllImport("libc")]
        private static extern int dladdr(IntPtr address, out DlInfo info);

        internal static string StartConsole(string codeplugPath, string stateDir)
        {
            if (string.IsNullOrWhiteSpace(codeplugPath) || string.IsNullOrWhiteSpace(stateDir))
                return "a codeplug path and a state folder are both needed";
            lock (gate)
            {
                if (running)
                    return "already running";

                // the core keeps settings, logs and aliases under the XDG folders: point them into the plugin's storage
                foreach ((string name, string sub) in new[] { ("XDG_CONFIG_HOME", "config"), ("XDG_DATA_HOME", "data"),
                                                              ("XDG_STATE_HOME", "state"), ("XDG_CACHE_HOME", "cache") })
                {
                    string path = Path.Combine(stateDir, sub);
                    Directory.CreateDirectory(path);
                    Environment.SetEnvironmentVariable(name, path);
                }
                Environment.SetEnvironmentVariable("HOME", stateDir);

                AudioBackend.Current = AAudioBackend.Available ? new AAudioBackend() : new NoAudioBackend("no AAudio here (it needs Android 8 or newer)");
                string vocoderNote = UseVocoder(codeplugPath, stateDir);
                Codeplug cp = CodeplugLoader.Load(codeplugPath);
                // the settings file (listening channels, focus, volumes) under XDG_CONFIG_HOME, as the desktop app keeps it
                DispatchConsole c = new DispatchConsole(cp, cp.Systems, TimeSpan.FromSeconds(120), logFile: null, settingsPath: AppSettings.DefaultPath)
                {
                    LogFolder = Path.Combine(stateDir, "logs")
                };

                wake = new AutoResetEvent(false);
                c.WorkQueued += () => wake.Set();
                ManualResetEventSlim ready = new ManualResetEventSlim();
                string startError = null;
                running = true;
                // the console's own thread: Start, then Tick a few times a second, as the TUI loop does
                loop = new Thread(() =>
                {
                    try { c.Start(); }
                    catch (Exception ex) { startError = ex.Message; running = false; ready.Set(); return; }
                    ready.Set();
                    while (running)
                    {
                        wake.WaitOne(100);
                        while (calls.TryDequeue(out Action call))
                            call();
                        try { c.Tick(); }
                        catch (Exception ex) { c.AddLog($"error: {ex.Message}"); }
                    }
                    try { c.Shutdown(); }
                    catch (Exception ex) { c.AddLog($"error while stopping: {ex.Message}"); }
                }) { IsBackground = true, Name = "sidetone-console" };
                loop.Start();
                if (!ready.Wait(TimeSpan.FromSeconds(15)))
                    return "the console didn't start within 15 seconds";
                if (startError != null)
                    return startError;
                console = c;
                systemCount = cp.Systems?.Count ?? 0;
                if (vocoderNote != null)
                    c.AddLog(vocoderNote);
                return string.Empty;
            }
        }

        /// <summary>The external vocoder library's name, looked for beside the codeplug.</summary>
        public const string VocoderFile = "libambe.so";

        /// <summary>
        /// Uses libambe.so from beside the codeplug, if it's there, else the built-in vocoder. Android loads native code only
        /// from the app's own storage (shared storage is mounted noexec), so it's copied into stateDir first, by a rename, as a
        /// library already loaded must not be overwritten in place. A changed file is a new choice: it's tried even if the last
        /// one crashed (ExternalAmbe's marker). Returns a line for the log, or null.
        /// </summary>
        internal static string UseVocoder(string codeplugPath, string stateDir)
        {
            string source = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(codeplugPath)) ?? ".", VocoderFile);
            if (!File.Exists(source))
            {
                ExternalAmbe.Use(null);
                return null;
            }
            string copy = Path.Combine(stateDir, "vocoder", VocoderFile);
            bool changed = !File.Exists(copy) || !File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(source));
            if (changed)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                File.Copy(source, copy + ".tmp", overwrite: true);
                File.Move(copy + ".tmp", copy, overwrite: true);
            }
            if (changed && ExternalAmbe.LoadedPath == copy)
                return $"vocoder: a new {VocoderFile} is used after ATAK restarts (the old one is loaded)";
            return ExternalAmbe.Use(copy, retry: changed)
                ? $"vocoder: external ({VocoderFile})"
                : $"warning: external vocoder not used, the built-in one is: {ExternalAmbe.Error}";
        }

        internal static string StatusText()
        {
            DispatchConsole c = console;
            if (c == null)
                return "stopped";
            string channels = OnConsole(c =>
                string.Join("\n", c.Channels.Select((ch, i) =>
                    $"{(i == c.FocusIndex ? ">" : " ")}{i + 1,2} {(ch.Selected ? "[listening]" : "[off]      ")} {ch.Cfg.Name} ({ch.TgText}): {c.GetStatus(ch).Text}")));
            return $"Sidetone {DispatchConsole.Version} ({AudioBackend.Current.Name}): {c.ConnectedCount} of {systemCount} systems connected\n"
                 + channels + "\n\n" + string.Join("\n", c.SnapshotLog(40));
        }

        internal static void StopConsole()
        {
            lock (gate)
            {
                running = false;
                loop?.Join(TimeSpan.FromSeconds(10));
                loop = null;
                console = null;
            }
        }

        /// <summary>Runs a call on the console thread and waits for its answer.</summary>
        private static string OnConsole(Func<DispatchConsole, string> call)
        {
            DispatchConsole c = console;
            if (c == null)
                return "stopped";
            TaskCompletionSource<string> done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            calls.Enqueue(() =>
            {
                try { done.SetResult(call(c)); }
                catch (Exception ex)
                {
                    c.AddLog($"error: {ex.GetType().Name}: {ex.Message}");     // the void exports drop the answer: keep it visible
                    done.SetResult($"error: {ex.GetType().Name}: {ex.Message}");
                }
            });
            wake?.Set();
            return done.Task.Wait(TimeSpan.FromSeconds(5)) ? done.Task.Result : "the console didn't answer within 5 seconds";
        }

        private static string Guard(Func<string> action)
        {
            try { return action(); }
            catch (Exception ex) { return $"error: {ex.GetType().Name}: {ex.Message}"; }
        }

        private static string FromJava(IntPtr env, IntPtr jstr)
        {
            if (jstr == IntPtr.Zero)
                return null;
            IntPtr* fn = *(IntPtr**)env;
            var get = (delegate* unmanaged<IntPtr, IntPtr, byte*, byte*>)fn[GetStringUTFChars];
            var release = (delegate* unmanaged<IntPtr, IntPtr, byte*, void>)fn[ReleaseStringUTFChars];
            byte* chars = get(env, jstr, null);
            try { return Marshal.PtrToStringUTF8((IntPtr)chars); }
            finally { release(env, jstr, chars); }
        }

        private static IntPtr ToJava(IntPtr env, string s)
        {
            IntPtr* fn = *(IntPtr**)env;
            var make = (delegate* unmanaged<IntPtr, byte*, IntPtr>)fn[NewStringUTF];
            // shortcut: plain UTF-8 equals JNI's modified UTF-8 except for NUL and characters outside the BMP; log text has neither
            byte[] bytes = Encoding.UTF8.GetBytes((s ?? string.Empty) + "\0");
            fixed (byte* p = bytes)
                return make(env, p);
        }
    }
}
