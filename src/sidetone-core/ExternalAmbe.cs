/*
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* An external vocoder, as the Windows console can use: a native library the operator supplies (ambe_init_enc/dec,
* ambe_voice_enc/dec), called exactly as the Windows console calls its own. Never shipped with Sidetone. It must be
* a 64-bit build for the machine (x86 or ARM; Linux, Android, Windows): a 32-bit one can't load into this process.
*
* Loaded once for the process (Use); VoiceDecoder and VoiceEncoder use it while it's loaded, libvocoder otherwise.
* A library that crashes takes the process with it (native code), so loading leaves a marker until its check has
* passed: a start-up that finds the marker skips that library instead of crashing again.
*/

using System;
using System.IO;
using System.Runtime.InteropServices;
using dvmconsole;

namespace Sidetone.Core
{
    /// <summary>The external vocoder library for the whole process (see the file's header).</summary>
    public static unsafe class ExternalAmbe
    {
        /// <summary>A loaded library's functions (cdecl; these argument widths matter on 64-bit ARM).</summary>
        internal sealed class Library
        {
            public string Path;
            public delegate* unmanaged[Cdecl]<byte*, int, short, short> InitEnc;
            public delegate* unmanaged[Cdecl]<byte*, int, short> InitDec;
            public delegate* unmanaged[Cdecl]<short*, short, short*, short, int, int, nint, byte*, short> VoiceEnc;
            public delegate* unmanaged[Cdecl]<short*, short, short*, short, int, short, byte*, short> VoiceDec;
        }

        private static volatile Library current;
        private static readonly object useLock = new object();

        internal static Library Current => current;

        /// <summary>The library in use, or null for the built-in vocoder.</summary>
        public static string LoadedPath => current?.Path;

        /// <summary>Why the last library asked for isn't in use, or null.</summary>
        public static string Error { get; private set; }

        /// <summary>Where the loading marker lives: $XDG_STATE_HOME/sidetone (Android: the app's own storage).</summary>
        internal static string MarkerPath
        {
            get
            {
                string state = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
                if (string.IsNullOrWhiteSpace(state))
                    state = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
                return System.IO.Path.Combine(state, AppSettings.FolderName, "ambe-loading");
            }
        }

        /// <summary>
        /// Uses the library at <paramref name="path"/> from the next call on (null or empty: the built-in vocoder). False,
        /// with <see cref="Error"/> saying why, when it can't be used; the built-in vocoder is used then.
        /// <paramref name="retry"/>: load it even if it crashed Sidetone last time (the operator chose it again).
        /// </summary>
        public static bool Use(string path, bool retry = false)
        {
            lock (useLock)
            {
                Error = null;
                if (string.IsNullOrWhiteSpace(path))
                {
                    current = null;
                    return true;
                }
                path = System.IO.Path.GetFullPath(path);
                if (current?.Path == path)
                    return true;
                current = null;
                string name = System.IO.Path.GetFileName(path);
                string marker = MarkerPath;
                try
                {
                    if (!retry && File.Exists(marker) && File.ReadAllText(marker).Trim() == path)
                        return Fail($"{name} stopped Sidetone the last time it was loaded; choose it again in Settings to retry");
                    if (!File.Exists(path))
                        return Fail($"{name} isn't there");
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(marker));
                    File.WriteAllText(marker, path);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // no marker: load it anyway (nothing to protect against but a crash loop)
                }

                if (!NativeLibrary.TryLoad(path, out IntPtr handle))
                    return Fail($"{name} can't be loaded here (built for another kind of computer, or 32-bit? it needs a 64-bit build for this one)", marker);
                Library lib = new Library { Path = path };
                if (!NativeLibrary.TryGetExport(handle, "ambe_init_enc", out IntPtr ie) || !NativeLibrary.TryGetExport(handle, "ambe_init_dec", out IntPtr id) ||
                    !NativeLibrary.TryGetExport(handle, "ambe_voice_enc", out IntPtr ve) || !NativeLibrary.TryGetExport(handle, "ambe_voice_dec", out IntPtr vd))
                    return Fail($"{name} isn't a vocoder library (no ambe_voice_enc/ambe_voice_dec)", marker);
                lib.InitEnc = (delegate* unmanaged[Cdecl]<byte*, int, short, short>)ie;
                lib.InitDec = (delegate* unmanaged[Cdecl]<byte*, int, short>)id;
                lib.VoiceEnc = (delegate* unmanaged[Cdecl]<short*, short, short*, short, int, int, nint, byte*, short>)ve;
                lib.VoiceDec = (delegate* unmanaged[Cdecl]<short*, short, short*, short, int, short, byte*, short>)vd;

                // a frame through each direction and rate: a library that crashes does it here, with the marker down
                short[] pcm = new short[160], heard = new short[160];
                for (int i = 0; i < pcm.Length; i++)
                    pcm[i] = (short)(3000 * Math.Sin(2 * Math.PI * 300 * i / 8000.0));
                byte[] imbe = new byte[11], dmr = new byte[9];
                new AmbeCodec(lib, VoiceCodec.Imbe, true).Encode(pcm, imbe);
                new AmbeCodec(lib, VoiceCodec.Imbe, false).Decode(imbe, heard);
                new AmbeCodec(lib, VoiceCodec.Ambe, true).Encode(pcm, dmr);
                new AmbeCodec(lib, VoiceCodec.Ambe, false).Decode(dmr, heard);

                try { File.Delete(marker); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                current = lib;
                DebugLog.Write("vocoder", $"external vocoder: {name}");
                return true;
            }
        }

        private static bool Fail(string why, string marker = null)
        {
            if (marker != null)
            {
                try { File.Delete(marker); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            Error = why;
            DebugLog.Write("vocoder", $"external vocoder not used: {why}");
            return false;
        }
    } // public static class ExternalAmbe

    /// <summary>
    /// One direction of the external codec for one stream, called as the Windows console's AmbeVocoder calls its library:
    /// a frame is one int16 per bit, 20 ms of audio in two 80-sample halves. P25 is full rate (mode 0, the 88 bits of
    /// the 11-byte IMBE codeword); DMR is half rate (mode 1, the 49 bits libvocoder's interleaver takes from and puts in
    /// the 9-byte codeword).
    /// </summary>
    internal sealed unsafe class AmbeCodec
    {
        private const ushort EncoderMode = 0x40 | 0x2000;     // noise suppression and AGC, as the Windows console
        private const int Unknown = 8192;                    // the Windows console's 7th encode argument

        // one call into the library at a time, for the whole process: a library may keep one engine per process, and
        // one built without a C library may have no lock of its own
        private static readonly object callLock = new object();

        private readonly ExternalAmbe.Library lib;
        private readonly bool full;
        private readonly int bits;
        private readonly byte[] state = new byte[0x1800];    // the encoder's is 6144 bytes, the decoder's less
        private readonly MBEInterleaver dmr;

        public AmbeCodec(ExternalAmbe.Library lib, VoiceCodec codec, bool encoder)
        {
            this.lib = lib;
            full = codec == VoiceCodec.Imbe;
            bits = full ? 88 : 49;
            if (!full)
                dmr = new MBEInterleaver(MBE_MODE.DMR_AMBE);
            lock (callLock)
            {
                fixed (byte* st = state)
                {
                    if (encoder)
                        lib.InitEnc(st, full ? 0 : 1, 1);
                    else
                        lib.InitDec(st, full ? 0 : 1);
                }
            }
        }

        /// <summary>A codeword (11 or 9 bytes) to 160 samples; returns what the codec returns (bit errors).</summary>
        public int Decode(byte[] codeword, short[] samples)
        {
            short* cw = stackalloc short[bits * 2];
            if (full)
            {
                for (int i = 0; i < bits; i++)
                    cw[i] = (short)((codeword[i >> 3] >> (7 - (i & 7))) & 1);
            }
            else
            {
                byte[] b = new byte[bits];
                dmr.Decode(codeword, b);
                for (int i = 0; i < bits; i++)
                    cw[i] = b[i];
            }
            lock (callLock)
            {
                fixed (short* s = samples)
                fixed (byte* st = state)
                {
                    short errors = lib.VoiceDec(s, 80, cw, 0, 0, 0, st);
                    lib.VoiceDec(s + 80, 80, cw, 0, 0, 1, st);
                    return errors;
                }
            }
        }

        /// <summary>160 samples to a codeword (11 or 9 bytes).</summary>
        public void Encode(short[] samples, byte[] codeword)
        {
            short* cw = stackalloc short[bits * 2];
            lock (callLock)
            {
                fixed (short* s = samples)
                fixed (byte* st = state)
                {
                    lib.VoiceEnc(cw, 0, s, 80, EncoderMode, 0, Unknown, st);
                    lib.VoiceEnc(cw, 0, s + 80, 80, EncoderMode, 1, Unknown, st);
                }
            }
            if (full)
            {
                Array.Clear(codeword, 0, 11);
                for (int i = 0; i < bits; i++)
                    codeword[i >> 3] |= (byte)((cw[i] & 1) << (7 - (i & 7)));
            }
            else
            {
                byte[] b = new byte[bits];
                for (int i = 0; i < bits; i++)
                    b[i] = (byte)(cw[i] & 1);
                dmr.Encode(b, codeword);
            }
        }
    } // internal sealed class AmbeCodec

    /// <summary>A stream's decoder: the external vocoder while one is in use (<see cref="ExternalAmbe"/>), libvocoder otherwise;
    /// analog frames (mu-law) need neither.</summary>
    public sealed class VoiceDecoder
    {
        private readonly MBEDecoder builtIn;
        private readonly AmbeCodec external;
        private readonly bool analog;

        public VoiceDecoder(VoiceCodec codec)
        {
            ExternalAmbe.Library lib = ExternalAmbe.Current;
            if (codec == VoiceCodec.Analog)
                analog = true;
            else if (lib != null)
                external = new AmbeCodec(lib, codec, false);
            else
                builtIn = new MBEDecoder(codec == VoiceCodec.Ambe ? MBE_MODE.DMR_AMBE : MBE_MODE.IMBE_88BIT);
        }

        /// <summary>True when this stream uses the external vocoder.</summary>
        public bool External => external != null;

        public int decode(byte[] codeword, short[] samples)
        {
            if (analog)
            {
                for (int i = 0; i < samples.Length && i < codeword.Length; i++)
                    samples[i] = fnecore.Analog.AnalogVoicePacketCodec.DecodeSample(codeword[i]);
                return 0;
            }
            return external != null ? external.Decode(codeword, samples) : builtIn.decode(codeword, samples);
        }
    } // public sealed class VoiceDecoder

    /// <summary>A stream's encoder: the external vocoder while one is in use (<see cref="ExternalAmbe"/>), libvocoder otherwise.</summary>
    public sealed class VoiceEncoder
    {
        private readonly MBEEncoder builtIn;
        private readonly AmbeCodec external;

        public VoiceEncoder(VoiceCodec codec)
        {
            ExternalAmbe.Library lib = ExternalAmbe.Current;
            if (lib != null)
                external = new AmbeCodec(lib, codec, true);
            else
                builtIn = new MBEEncoder(codec == VoiceCodec.Ambe ? MBE_MODE.DMR_AMBE : MBE_MODE.IMBE_88BIT);
        }

        /// <summary>True when this stream uses the external vocoder.</summary>
        public bool External => external != null;

        public void encode(short[] samples, byte[] codeword)
        {
            if (external != null)
                external.Encode(samples, codeword);
            else
                builtIn.encode(samples, codeword);
        }
    } // public sealed class VoiceEncoder
}
