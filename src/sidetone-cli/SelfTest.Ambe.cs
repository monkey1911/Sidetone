/*
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* Self-test: an external vocoder library. A real one is never in CI, so the Windows console's
* stub (extern/dvmconsole/tools/AmbeHost/test/stub_ambe.c, built by CI as a shared library and named by
* SIDETONE_AMBE_STUB) stands in: it decodes each half-frame to n * 1000 + i + the first codeword bit and encodes
* samples[0] + n into the first two bits, so the calls, halves and bit order can be checked exactly.
*/

using System;
using System.IO;
using Sidetone.Core;

namespace Sidetone.Cli
{
    public static partial class SelfTest
    {
        private static void ExternalAmbeTests(string tmp)
        {
            string stub = Environment.GetEnvironmentVariable("SIDETONE_AMBE_STUB");
            if (string.IsNullOrWhiteSpace(stub) || !File.Exists(stub))
            {
                Console.WriteLine("SKIP: external vocoder: no stub library (SIDETONE_AMBE_STUB names one; CI builds it)");
                return;
            }
            string savedState = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
            Environment.SetEnvironmentVariable("XDG_STATE_HOME", Path.Combine(tmp, "ambe-state"));
            try
            {
                // P25: the 88 bits of the IMBE codeword, MSB first, one int16 each; two 80-sample halves
                bool used = ExternalAmbe.Use(stub, retry: true);
                VoiceDecoder p25Dec = new VoiceDecoder(VoiceCodec.Imbe);
                short[] heard = new short[160];
                byte[] imbe = new byte[11];
                imbe[0] = 0x80;
                p25Dec.decode(imbe, heard);
                bool firstBitSet = heard[0] == 1 && heard[79] == 80 && heard[80] == 1001;
                imbe[0] = 0x7F;
                p25Dec.decode(imbe, heard);
                bool firstBitClear = heard[0] == 0 && heard[80] == 1000;
                Check(used && ExternalAmbe.LoadedPath == Path.GetFullPath(stub) && p25Dec.External && firstBitSet && firstBitClear,
                      "external vocoder: the library loads, and P25 frames decode through it in two halves with the codeword's bits MSB first");

                VoiceEncoder p25Enc = new VoiceEncoder(VoiceCodec.Imbe);
                short[] pcm = new short[160];
                pcm[0] = 1;         // first half: bit 0 = 1
                pcm[80] = 0;        // second half: bit 1 = 0 + 1
                byte[] sent = new byte[11];
                p25Enc.encode(pcm, sent);
                Check(p25Enc.External && sent[0] == 0xC0 && sent[1] == 0,
                      "external vocoder: P25 audio encodes through it, its bits packed MSB first into the 11-byte codeword");

                // DMR: half rate, through libvocoder's interleaver (9-byte codewords)
                VoiceEncoder dmrEnc = new VoiceEncoder(VoiceCodec.Ambe);
                byte[] dmr = new byte[9];
                dmrEnc.encode(pcm, dmr);
                VoiceDecoder dmrDec = new VoiceDecoder(VoiceCodec.Ambe);
                dmrDec.decode(dmr, heard);
                Check(dmrEnc.External && dmrDec.External && heard[0] == 1 && heard[80] == 1001,
                      "external vocoder: DMR frames go through it at half rate, the 49 bits through libvocoder's interleaver both ways");

                // libvocoder itself isn't an AMBE library; a missing file is said so; neither leaves the built-in vocoder off
                string vocoder = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "libvocoder.dll" : OperatingSystem.IsMacOS() ? "libvocoder.dylib" : "libvocoder.so");
                bool notAmbe = !ExternalAmbe.Use(vocoder) && ExternalAmbe.Error.Contains("isn't a vocoder library", StringComparison.Ordinal) && ExternalAmbe.LoadedPath == null;
                bool missing = !ExternalAmbe.Use(Path.Combine(tmp, "nowhere.so")) && ExternalAmbe.Error.Contains("isn't there", StringComparison.Ordinal);
                Check(notAmbe && missing && !new VoiceDecoder(VoiceCodec.Imbe).External,
                      "external vocoder: a library without the vocoder functions, or a missing file, is refused with a reason and the built-in vocoder is used");

                // a library that crashed Sidetone while loading (its marker left behind) isn't loaded again until chosen again
                File.WriteAllText(ExternalAmbe.MarkerPath, Path.GetFullPath(stub));
                bool refused = !ExternalAmbe.Use(stub) && ExternalAmbe.Error.Contains("stopped Sidetone", StringComparison.Ordinal);
                bool retried = ExternalAmbe.Use(stub, retry: true) && !File.Exists(ExternalAmbe.MarkerPath);
                bool off = ExternalAmbe.Use(null) && ExternalAmbe.LoadedPath == null && !new VoiceEncoder(VoiceCodec.Imbe).External;
                Check(refused && retried && off,
                      "external vocoder: one that stopped Sidetone while loading is skipped at the next start, loads when chosen again, and can be turned off");
                Check(StartupChoices.AmbeLibrary("/opt/a.so", new AppSettings { AmbeLibrary = "/opt/b.so" }) == "/opt/a.so" &&
                      StartupChoices.AmbeLibrary(null, new AppSettings { AmbeLibrary = "/opt/b.so" }) == "/opt/b.so" && StartupChoices.AmbeLibrary(null, null) == null,
                      "external vocoder: --ambe wins over Settings' choice, and nothing chosen is the built-in vocoder");
            }
            finally
            {
                ExternalAmbe.Use(null);
                Environment.SetEnvironmentVariable("XDG_STATE_HOME", savedState);
            }
        }
    } // public static partial class SelfTest
}
