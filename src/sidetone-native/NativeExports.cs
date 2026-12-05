// SPDX-License-Identifier: AGPL-3.0-only
/*
** JNI entry points for the Sidetone ATAK plugin: the Java class com.sidetone.atak.SidetoneNative
** declares these as static native methods. No C glue: each export takes JNIEnv* and calls
** the JNI function table itself. Nothing may throw out of an export (it would take ATAK down with it).
*/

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

        /// <summary>void stop()</summary>
        [UnmanagedCallersOnly(EntryPoint = "Java_com_sidetone_atak_SidetoneNative_stop")]
        public static void Stop(IntPtr env, IntPtr cls) => Guard(() => { StopConsole(); return null; });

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

                // shortcut: no audio yet; the plugin will hand AudioTrack/AudioRecord in through an IAudioBackend once connecting works
                AudioBackend.Current = new NoAudioBackend("the ATAK plugin has no audio yet");
                Codeplug cp = CodeplugLoader.Load(codeplugPath);
                DispatchConsole c = new DispatchConsole(cp, cp.Systems, TimeSpan.FromSeconds(120), logFile: null)
                {
                    LogFolder = Path.Combine(stateDir, "logs")
                };

                AutoResetEvent wake = new AutoResetEvent(false);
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
                return string.Empty;
            }
        }

        internal static string StatusText()
        {
            DispatchConsole c = console;
            if (c == null)
                return "stopped";
            return $"Sidetone {DispatchConsole.Version}: {c.ConnectedCount} of {systemCount} systems connected\n"
                 + string.Join("\n", c.SnapshotLog(40));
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
