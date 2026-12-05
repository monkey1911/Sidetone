// SPDX-License-Identifier: AGPL-3.0-only
/*
** Audio for libsidetone on Android, through AAudio (libaaudio.so, Android 8 and newer): the NDK's own
** C API, so no Java is involved. Same behaviour as the Android app's AudioTrack/AudioRecord backend:
** one output stream per channel, the microphone with voice-call processing, the core's 8 kHz 16-bit
** mono 160-sample blocks. Streams use AAudio's ordinary (non low-latency) path, which goes through
** Android's mixer and converts the rate for the device.
*/

using System.Diagnostics;
using System.Runtime.InteropServices;
using Sidetone.Core;

namespace Sidetone.Native
{
    public sealed class AAudioBackend : IAudioBackend
    {
        public const int Rate = 8000;

        /// <summary>Whether AAudio is there (Android 8+); false on desktop Linux, where the Java harness runs.</summary>
        public static bool Available => NativeLibrary.TryLoad("libaaudio.so", out _);

        public string Name => "AAudio";

        // shortcut: Android's own default devices only; picking speaker, headset or Bluetooth needs Java's AudioManager, when the pane gets device choice
        public AudioDeviceList ListDevices() => new AudioDeviceList();

        public IAudioOutput OpenOutput(string device) => new AAudioOutput();

        public IAudioInput OpenInput(string device) => new AAudioInput();

        public IReadOnlyList<string> Problems() => Array.Empty<string>();
    } // public sealed class AAudioBackend

    /// <summary>One stream played with an AAudio output stream.</summary>
    internal sealed class AAudioOutput : IAudioOutput
    {
        private readonly object sync = new object();
        private IntPtr stream;
        private bool failed;
        private long drainedAt;     // Stopwatch time when the audio written so far has all played

        /// <summary>Silence put before a sound that starts on a stream that ran dry (as the Android app's AndroidOutput).</summary>
        private const int WakeSamples = AAudioBackend.Rate * 150 / 1000;

        public event Action<string> Failed;

        public AAudioOutput()
        {
            stream = AAudio.Open(AAudio.DirectionOutput, AAudioBackend.Rate * 2 / 5);    // 200 ms
            AAudio.Check(AAudio.AAudioStream_requestStart(stream), "starting playback");
        }

        public void Write(short[] samples)
        {
            lock (sync)
            {
                if (stream == IntPtr.Zero || failed)
                    return;
                // Android stops a stream's output path after an underrun, and waking it swallows the start of a short
                // sound (the Zebra talk permit tone); after a second of quiet, lead in with silence, as the Android app does
                long now = Stopwatch.GetTimestamp();
                int wake = now - drainedAt >= Stopwatch.Frequency ? WakeSamples : 0;
                drainedAt = Math.Max(drainedAt, now) + (wake + (long)samples.Length) * Stopwatch.Frequency / AAudioBackend.Rate;
                if (wake > 0 && !WriteAll(new short[wake]))
                    return;
                WriteAll(samples);
            }
        }

        private bool WriteAll(short[] samples)
        {
            int done = 0;
            while (done < samples.Length)
            {
                int n = AAudio.Write(stream, samples, done, samples.Length - done);
                if (n < 0)
                {
                    failed = true;
                    Failed?.Invoke($"audio output error: {AAudio.Text(n)}");
                    return false;
                }
                done += n;
            }
            return true;
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (stream == IntPtr.Zero)
                    return;
                AAudio.AAudioStream_requestStop(stream);
                AAudio.AAudioStream_close(stream);
                stream = IntPtr.Zero;
            }
        }
    } // internal sealed class AAudioOutput

    /// <summary>The microphone, read on a thread of its own, 160 samples at a time.</summary>
    internal sealed class AAudioInput : IAudioInput
    {
        private const int BlockSize = 160;
        private readonly IntPtr stream;
        private readonly Thread thread;
        private volatile bool stopping;

        public event Action<short[]> Block;
        public event Action<string> Failed;

        public AAudioInput()
        {
            stream = AAudio.Open(AAudio.DirectionInput, AAudioBackend.Rate * 2 / 5);
            int r = AAudio.AAudioStream_requestStart(stream);
            if (r < 0)
            {
                AAudio.AAudioStream_close(stream);
                AAudio.Check(r, "starting the microphone");
            }
            thread = new Thread(Run) { IsBackground = true, Name = "sidetone-mic" };
            thread.Start();
        }

        private void Run()
        {
            short[] buffer = new short[BlockSize];
            int filled = 0;
            while (!stopping)
            {
                int n = AAudio.Read(stream, buffer, filled, BlockSize - filled);
                if (n < 0)
                {
                    if (!stopping)
                        Failed?.Invoke($"microphone error: {AAudio.Text(n)}");
                    return;
                }
                filled += n;
                if (filled < BlockSize)
                    continue;
                Block?.Invoke((short[])buffer.Clone());
                filled = 0;
            }
        }

        public void Dispose()
        {
            if (stopping)
                return;
            stopping = true;
            AAudio.AAudioStream_requestStop(stream);    // ends a blocked read
            thread.Join(500);
            AAudio.AAudioStream_close(stream);
        }
    } // internal sealed class AAudioInput

    /// <summary>The parts of the AAudio C API used here (aaudio/AAudio.h).</summary>
    internal static unsafe class AAudio
    {
        private const string Lib = "libaaudio.so";
        public const int DirectionOutput = 0, DirectionInput = 1;
        private const int FormatPcmI16 = 1, SharingShared = 1, PerformanceNone = 10;
        private const int UsageMedia = 1, ContentSpeech = 1, PresetVoiceCommunication = 7;
        private const long TimeoutNanos = 1_000_000_000;

        [DllImport(Lib)] private static extern int AAudio_createStreamBuilder(out IntPtr builder);
        [DllImport(Lib)] private static extern void AAudioStreamBuilder_setDirection(IntPtr b, int direction);
        [DllImport(Lib)] private static extern void AAudioStreamBuilder_setSampleRate(IntPtr b, int rate);
        [DllImport(Lib)] private static extern void AAudioStreamBuilder_setChannelCount(IntPtr b, int count);
        [DllImport(Lib)] private static extern void AAudioStreamBuilder_setFormat(IntPtr b, int format);
        [DllImport(Lib)] private static extern void AAudioStreamBuilder_setSharingMode(IntPtr b, int mode);
        [DllImport(Lib)] private static extern void AAudioStreamBuilder_setPerformanceMode(IntPtr b, int mode);
        [DllImport(Lib)] private static extern void AAudioStreamBuilder_setBufferCapacityInFrames(IntPtr b, int frames);
        [DllImport(Lib)] private static extern int AAudioStreamBuilder_openStream(IntPtr b, out IntPtr stream);
        [DllImport(Lib)] private static extern int AAudioStreamBuilder_delete(IntPtr b);
        [DllImport(Lib)] public static extern int AAudioStream_requestStart(IntPtr s);
        [DllImport(Lib)] public static extern int AAudioStream_requestStop(IntPtr s);
        [DllImport(Lib)] public static extern int AAudioStream_close(IntPtr s);
        [DllImport(Lib)] private static extern int AAudioStream_write(IntPtr s, short* buffer, int frames, long timeoutNanos);
        [DllImport(Lib)] private static extern int AAudioStream_read(IntPtr s, short* buffer, int frames, long timeoutNanos);
        [DllImport(Lib)] private static extern IntPtr AAudio_convertResultToText(int result);
        // Android 9 and newer
        [DllImport(Lib)] private static extern void AAudioStreamBuilder_setUsage(IntPtr b, int usage);
        [DllImport(Lib)] private static extern void AAudioStreamBuilder_setContentType(IntPtr b, int type);
        [DllImport(Lib)] private static extern void AAudioStreamBuilder_setInputPreset(IntPtr b, int preset);

        public static string Text(int result) => Marshal.PtrToStringUTF8(AAudio_convertResultToText(result)) ?? result.ToString();

        public static void Check(int result, string doing)
        {
            if (result < 0)
                throw new InvalidOperationException($"{doing}: {Text(result)}");
        }

        /// <summary>Opens an 8 kHz 16-bit mono stream; throws, saying why, when Android refuses.</summary>
        public static IntPtr Open(int direction, int bufferFrames)
        {
            Check(AAudio_createStreamBuilder(out IntPtr b), "creating an audio stream");
            try
            {
                AAudioStreamBuilder_setDirection(b, direction);
                AAudioStreamBuilder_setSampleRate(b, AAudioBackend.Rate);
                AAudioStreamBuilder_setChannelCount(b, 1);
                AAudioStreamBuilder_setFormat(b, FormatPcmI16);
                AAudioStreamBuilder_setSharingMode(b, SharingShared);
                AAudioStreamBuilder_setPerformanceMode(b, PerformanceNone);
                AAudioStreamBuilder_setBufferCapacityInFrames(b, bufferFrames);
                try
                {
                    if (direction == DirectionOutput)
                    {
                        AAudioStreamBuilder_setUsage(b, UsageMedia);
                        AAudioStreamBuilder_setContentType(b, ContentSpeech);
                    }
                    else
                        AAudioStreamBuilder_setInputPreset(b, PresetVoiceCommunication);    // echo cancelling, noise suppression
                }
                catch (EntryPointNotFoundException) { /* Android 8: Android's defaults */ }
                int r = AAudioStreamBuilder_openStream(b, out IntPtr stream);
                if (r < 0)
                    throw new InvalidOperationException(direction == DirectionInput
                        ? $"the microphone couldn't be opened ({Text(r)}); ATAK needs the microphone permission"
                        : $"audio output couldn't be opened ({Text(r)})");
                return stream;
            }
            finally { AAudioStreamBuilder_delete(b); }
        }

        public static int Write(IntPtr s, short[] samples, int offset, int count)
        {
            fixed (short* p = samples)
                return AAudioStream_write(s, p + offset, count, TimeoutNanos);
        }

        public static int Read(IntPtr s, short[] samples, int offset, int count)
        {
            fixed (short* p = samples)
                return AAudioStream_read(s, p + offset, count, TimeoutNanos);
        }
    } // internal static class AAudio
}
