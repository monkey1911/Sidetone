// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* Self-test: MDC1200 and tones on analog channels. The packet coding against known blocks (worked out from the
* reference MDC1200 library's own steps), the decoder against offsets, levels, noise and voice, then a console
* sending the marker, PTT IDs, radio commands and a call alert on an analog channel, and another hearing them.
*/

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using dvmconsole;
using fnecore;
using fnecore.Analog;
using Sidetone.Core;

namespace Sidetone.Cli
{
    public static partial class SelfTest
    {
        /// <summary>The MDC1200 packets in analog packets' audio.</summary>
        private static List<MdcPacket> MdcIn(IEnumerable<byte[]> packets)
        {
            MdcDecoder d = new MdcDecoder();
            List<MdcPacket> found = new List<MdcPacket>();
            d.Packet += found.Add;
            foreach (byte[] p in packets)
                if (AnalogVoicePacketCodec.TryDecode(p, out short[] s))
                    d.Feed(s);
            return found;
        }

        private static List<MdcPacket> MdcIn(short[] audio)
        {
            MdcDecoder d = new MdcDecoder();
            List<MdcPacket> found = new List<MdcPacket>();
            d.Packet += found.Add;
            for (int i = 0; i < audio.Length; i += 160)
                d.Feed(audio.AsSpan(i, Math.Min(160, audio.Length - i)));
            return found;
        }

        private static void MdcTests(string tmp)
        {
            // the coding: CRC, parity and interleaving give the reference's blocks
            static string Hex(byte[] b) => string.Concat(b.Select(x => x.ToString("X2")));
            Check(Hex(Mdc1200.Block(0x01, 0x80, 0x12, 0x34)) == "8E942A2E06992204001C18A22C88" &&
                  Hex(Mdc1200.Block(0x35, 0x89, 0x12, 0x34)) == "8EB56A2D86782067C01F9A20280C" &&
                  Hex(Mdc1200.Block(0x83, 0x0D, 0x00, 0x99)) == "CCA8C0E404C25CBE48420C941054" &&
                  Mdc1200.Crc(new byte[] { 0x01, 0x80, 0x12, 0x34 }, 4) == 0x3E2E,
                  "MDC1200: blocks (CRC, parity, interleaving) match the reference coding");
            byte[] bits = new byte[112];
            byte[] block = Mdc1200.Block(0x01, 0x80, 0x12, 0x34);
            for (int t = 0; t < 112; t++)
                bits[t] = (byte)(block[t / 8] >> (7 - t % 8) & 1);
            byte[] good = Mdc1200.Unblock(bits);
            bits[16] ^= 1;      // data bit 1 (bits in the parity half aren't checked)
            Check(good != null && Hex(good) == "01801234" && Mdc1200.Unblock(bits) == null, "MDC1200: a block decodes back, and a wrong bit fails its CRC");

            // the decoder: any alignment, level, polarity, through mu-law, with noise; double packets; nothing from voice
            MdcPacket ptt = new MdcPacket(MdcPacket.PttId, MdcPacket.PttIdPre, 0x1234);
            short[] burst = Mdc1200.Encode(ptt);
            Random rng = new Random(1200);
            int ok = 0, cases = 0;
            foreach (int offset in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 13, 101 })
                foreach (double gain in new[] { 1.0, 0.03, -1.0 })
                {
                    short[] a = new short[offset + burst.Length + 800];
                    for (int i = 0; i < burst.Length; i++)
                    {
                        double v = (burst[i] + rng.NextDouble() * 600 - 300) * gain;     // noise about 25 dB under the burst
                        a[offset + i] = AnalogVoicePacketCodec.DecodeSample(AnalogVoicePacketCodec.EncodeSample((short)Math.Clamp(v, short.MinValue, short.MaxValue)));
                    }
                    List<MdcPacket> got = MdcIn(a);
                    cases++;
                    if (got.Count == 1 && got[0] == ptt)
                        ok++;
                }
            MdcPacket alert = Mdc1200.CallAlertPacket(0x1234, 0x0042);
            List<MdcPacket> alertGot = MdcIn(Mdc1200.Encode(alert));
            short[] voice = Enumerable.Range(0, 1000).SelectMany(f => VoicedFrame(f).Select(s => (short)(s + rng.Next(-200, 200)))).ToArray();
            List<MdcPacket> fromVoice = MdcIn(voice);
            Check(ok == cases && alertGot.Count == 1 && alertGot[0].IsDouble && alertGot[0].Unit == 0x1234 && alertGot[0].ExtraUnit == 0x0042 &&
                  alertGot[0].Describe() == "call alert to 1234 from 0042" && fromVoice.Count == 0 && burst.Length < 9 * 160,
                  $"MDC1200: the decoder finds a burst at any alignment, level and polarity through mu-law with noise ({ok} of {cases}), double packets too; 20 s of voice gives none");
            Check(Mdc1200.TryParseUnit("1234", out ushort u1) && u1 == 0x1234 && Mdc1200.TryParseUnit("a1", out ushort u2) && u2 == 0xA1 &&
                  !Mdc1200.TryParseUnit("0", out _) && !Mdc1200.TryParseUnit("FFFF", out _) && !Mdc1200.TryParseUnit("12345", out _) && !Mdc1200.TryParseUnit("12G4", out _) &&
                  Mdc1200.TryUnitFromRid(1234, out ushort u3) && u3 == 0x1234 && !Mdc1200.TryUnitFromRid(12345, out _) &&
                  Mdc1200.RidFromUnit(0x1234) == 1234 && Mdc1200.RidFromUnit(0x12AB) == 0,
                  "MDC1200: unit IDs are 1 to 4 hex digits; a typed radio ID's digits are the unit's");

            // a console on analog: the marker, PTT IDs, radio commands and a call alert go out as audio
            string path = Path.Combine(tmp, "mdc.yml");
            File.WriteAllText(path, NxdnAnalogCodeplug);
            Codeplug cp = Program.LoadCodeplug(path);
            Codeplug.System sys = cp.Systems[0];
            string settings = Path.Combine(tmp, "mdc-settings.json");
            FakeAudio fake = new FakeAudio();
            IAudioBackend realAudio = AudioBackend.Current;
            try
            {
                AudioBackend.Current = fake;
                DispatchConsole d = new DispatchConsole(cp, sys, TimeSpan.FromSeconds(120), null, null, settings) { NoAudio = false, HistoryFolder = Path.Combine(tmp, "mdc-history") };
                d.consoleRidForTest = 3100001;
                d.localSoundForTest = _ => { };
                List<byte[]> sent = new List<byte[]>();
                d.Links[0].AnalogSendForTest = (packet, seq, s) => { lock (sent) sent.Add((byte[])packet.Clone()); };
                ConsoleChannel aClear = d.Channels.First(c => c.Cfg.Name == "A Clear");
                d.SetFocus(d.chans.IndexOf(aClear));
                bool Ended() { lock (sent) return sent.Count > 0 && (AudioFrameType)(sent[^1][15] & 0x0F) == AudioFrameType.TERMINATOR; }
                List<byte[]> Take() { lock (sent) { List<byte[]> l = sent.ToList(); sent.Clear(); return l; } }

                string toneWhy = d.ToneBlocker();
                d.SendManual(TonePlan.Marker());
                bool markerStarted = d.ActiveTone != null;
                WaitFor(() => d.ActiveTone == null && Ended(), 10);
                List<byte[]> marker = Take();
                List<short> markerAudio = marker.SelectMany(p => AnalogVoicePacketCodec.TryDecode(p, out short[] s) ? s : Array.Empty<short>()).ToList();
                short[] beep = markerAudio.Skip(TonePlan.LeadInMs * 8 + 400).Take(3200).ToArray();
                double peak = beep.Length == 0 ? 0 : beep.Max(s => Math.Abs((int)s)) / 32768.0;
                // the share of the audio's power at the marker's frequency (1 for a pure tone)
                double re = 0, im = 0, power = 0;
                for (int i = 0; i < beep.Length; i++)
                {
                    re += beep[i] * Math.Cos(2 * Math.PI * TonePlan.MarkerHz * i / 8000);
                    im += beep[i] * Math.Sin(2 * Math.PI * TonePlan.MarkerHz * i / 8000);
                    power += (double)beep[i] * beep[i];
                }
                double beepLike = power > 0 ? (re * re + im * im) / (beep.Length / 2.0 * power) : 0;
                Check(toneWhy == null && markerStarted && marker.Count > 50 && Math.Abs(peak - TonePlan.AirAmplitude) < 0.02 && beepLike > 0.95 &&
                      FneUtils.Bytes3ToUInt32(marker[0], 5) == 3100001 && FneUtils.Bytes3ToUInt32(marker[0], 8) == 31,
                      $"analog tones: the marker goes out as a {TonePlan.MarkerHz:F0} Hz tone in the call's audio, at {peak:F2} of full scale ({beepLike:P0} of its power at that frequency; {marker.Count} packets; {toneWhy}){(peak > 0.1 ? string.Empty : "; log: " + string.Join(" | ", d.SnapshotLog(8)))}");

                // PTT ID at the start and the end of a transmission, from Settings
                d.Settings.MdcId = "1234";
                d.Settings.MdcPttId = DispatchConsole.MdcAtBoth;
                string txWhy = d.StartTx(aClear);
                for (int i = 0; i < 30; i++)
                {
                    // at the sender's pace (CI's macOS runner sends a frame every 60 ms or so; older audio would be dropped)
                    WaitFor(() => (d.Transmitter as AnalogTransmitter)?.Queued is null or <= 3, 2);
                    fake.Input?.Raise(VoicedFrame(i));
                    Thread.Sleep(20);
                }
                d.StopTx(null);
                WaitFor(Ended, 5);
                List<byte[]> pttCall = Take();
                List<MdcPacket> ids = MdcIn(pttCall);
                AnalogVoicePacketCodec.TryDecode(pttCall[0], out short[] firstFrame);
                Check(txWhy == null && ids.Count == 2 && ids[0] == new MdcPacket(MdcPacket.PttId, MdcPacket.PttIdPre, 0x1234) &&
                      ids[1] == new MdcPacket(MdcPacket.PttId, MdcPacket.PttIdPost, 0x1234) && BestCorrelation(burst.Take(160).ToArray(), firstFrame, 0) > 0.95,
                      $"MDC1200 PTT ID: sent at the start (in place of the microphone) and at the end of an analog transmission ({string.Join(", ", ids.Select(x => $"{x.Describe()} arg {x.Arg:X2}"))}; {txWhy})");

                // radio commands and a call alert on the focused analog channel
                MdcPacket Sent(Func<string> send, out string why)
                {
                    why = send();
                    WaitFor(() => d.ActiveTone == null && Ended(), 10);
                    List<MdcPacket> got = MdcIn(Take());
                    return got.Count == 1 ? got[0] : null;
                }
                MdcPacket check = Sent(() => d.SendRadioCommand(0, 1234), out string checkWhy);
                MdcPacket stun = Sent(() => d.SendRadioCommand(1, 1234), out string stunWhy);
                MdcPacket revive = Sent(() => d.SendRadioCommand(2, 1234), out string reviveWhy);
                MdcPacket page = Sent(() => d.SendDigitalPage(77), out string pageWhy);
                string badUnit = d.SendRadioCommand(0, 12345);
                Check(checkWhy == null && check == new MdcPacket(MdcPacket.RadioCheck, MdcPacket.RadioCheckArg, 0x1234) &&
                      stunWhy == null && stun == new MdcPacket(MdcPacket.Inhibit, MdcPacket.InhibitArg, 0x1234) &&
                      reviveWhy == null && revive == new MdcPacket(MdcPacket.Inhibit, MdcPacket.UninhibitArg, 0x1234) &&
                      pageWhy == null && page != null && page.Unit == 0x0077 && page.ExtraUnit == 0x1234 && badUnit != null && badUnit.Contains("MDC1200") &&
                      d.SnapshotRecent(10).Any(r => r.Who == "1234" && r.Detail == "check (MDC1200)"),
                      $"MDC1200 on analog: radio check, stun, revive and a call alert{(check == null || page == null ? " [" + string.Join(" | ", d.SnapshotLog(8)) + "]" : string.Empty)} (from the console's ID) go out as bursts; a 5-digit ID is refused ({badUnit})");
                d.Settings.MdcId = null;
                string noIdWhy = d.SendDigitalPage(77);
                Check(noIdWhy != null && noIdWhy.Contains("MDC1200 ID"), $"MDC1200: a call alert needs the console's own ID ({noIdWhy})");
                d.Shutdown();

                // another console hears them in an analog call: the PTT ID names the talker, an emergency and a page are listed
                DispatchConsole r = new DispatchConsole(cp, sys, TimeSpan.FromSeconds(120), null, null, Path.Combine(tmp, "mdc-settings-rx.json")) { NoAudio = true, HistoryFolder = Path.Combine(tmp, "mdc-history-rx") };
                r.consoleRidForTest = 3100002;
                r.Settings.MdcId = "0077";
                List<string> notified = new List<string>();
                r.notifyForTest = (title, body) => notified.Add(title);
                ConsoleChannel rA = r.Channels.First(c => c.Cfg.Name == "A Clear");
                r.Select(rA);
                short[] heard = new short[160 * 10]
                    .Concat(Mdc1200.Encode(new MdcPacket(MdcPacket.Emergency, 0x80, 0x0555)))
                    .Concat(new short[1600])
                    .Concat(Mdc1200.Encode(Mdc1200.CallAlertPacket(0x0077, 0x0555)))
                    .Concat(VoicedFrame(1).Concat(VoicedFrame(2)))
                    .Concat(Mdc1200.Encode(new MdcPacket(MdcPacket.PttId, MdcPacket.PttIdPost, 0x0555)))
                    .Concat(new short[800]).ToArray();
                List<short[]> frames = Mdc1200.Frames(heard).ToList();
                const uint stream = 0x5150;
                byte seq = 0;
                foreach (short[] f in frames)
                {
                    byte[] p = AnalogVoicePacketCodec.Encode(9999, 31, seq, seq == 0 ? AudioFrameType.VOICE_START : AudioFrameType.VOICE, f);
                    r.OnAnalogFrame(r.Links[0], AnalogEvent(p, seq++, stream));
                }
                uint talker = rA.Rx.CurrentSource;
                r.OnAnalogFrame(r.Links[0], AnalogEvent(AnalogVoicePacketCodec.Encode(9999, 31, seq, AudioFrameType.TERMINATOR, ReadOnlySpan<short>.Empty), seq, stream));
                r.RunControlCalls();
                var recent = r.SnapshotRecent(10);
                Check(talker == 555 && recent.Any(x => x.Detail == "EMERGENCY (MDC1200)" && x.Who == "0555") &&
                      recent.Any(x => x.Detail == "paged this console (MDC1200)" && x.Who == "0555") && notified.Count == 1 &&
                      recent.Any(x => x.Chan.Contains("A Clear:555")) && r.SnapshotLog(30).Any(l => l.Contains("MDC1200 EMERGENCY from 0555")),
                      $"MDC1200 heard on analog: an emergency and a call alert to this console are listed (and notified), and the post PTT ID names the talker ({talker})");

                // the network naming the talker late (a gateway's own MDC decode) is followed too
                const uint stream2 = 0x5151;
                r.OnAnalogFrame(r.Links[0], AnalogEvent(AnalogVoicePacketCodec.Encode(9999, 31, 0, AudioFrameType.VOICE_START, VoicedFrame(0)), 0, stream2));
                uint before = rA.Rx.CurrentSource;
                r.OnAnalogFrame(r.Links[0], AnalogEvent(AnalogVoicePacketCodec.Encode(4321, 31, 1, AudioFrameType.VOICE, VoicedFrame(1)), 1, stream2));
                r.OnAnalogFrame(r.Links[0], AnalogEvent(AnalogVoicePacketCodec.Encode(4321, 31, 2, AudioFrameType.VOICE, VoicedFrame(2)), 2, stream2));
                Check(before == 9999 && rA.Rx.CurrentSource == 4321, $"analog: a talker named late by the network replaces the first source ({before} then {rA.Rx.CurrentSource})");
                r.Shutdown();
            }
            finally
            {
                AudioBackend.Current = realAudio;
            }
        }
    }
}
