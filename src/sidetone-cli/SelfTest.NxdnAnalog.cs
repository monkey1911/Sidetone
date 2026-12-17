// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* Self-test: NXDN and analog channels. One console transmits into a stand-in for the FNE, and what it sent is
* handed to a second console's listening channel, as the FNE would pass it on: clear and AES NXDN, clear and
* scrambled analog. Then recall, recordings, the history, the FNE rejecting a call, and the refusals for what
* isn't on these modes yet.
*/

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using dvmconsole;
using fnecore;
using fnecore.Analog;
using fnecore.NXDN;
using Sidetone.Core;

namespace Sidetone.Cli
{
    public static partial class SelfTest
    {
        private const string NxdnAnalogCodeplug = @"
systems:
  - { name: ""Mixed FNE"", identity: ""MIX"", address: ""127.0.0.1"", port: 62071, peerId: 9000007, rid: ""3100001"", nxdnRid: ""4001"", password: ""PASSWORD"" }
zones:
  - name: ""NXDN""
    channels:
      - { name: ""N Clear"", system: ""Mixed FNE"", tgid: ""21"", mode: ""nxdn"", ran: 5 }
      - { name: ""N Secure"", system: ""Mixed FNE"", tgid: ""22"", mode: ""nxdn"", algo: ""aes"", keyId: ""10"", selectable_encryption: true }
      - { name: ""N Bad"", system: ""Mixed FNE"", tgid: ""23"", mode: ""nxdn"", algo: ""arc4"", keyId: ""10"" }
  - name: ""Analog""
    channels:
      - { name: ""A Clear"", system: ""Mixed FNE"", tgid: ""31"", mode: ""analog"" }
      - { name: ""A Scrambled"", system: ""Mixed FNE"", tgid: ""32"", mode: ""analog"", scrambler_code: 4, selectable_encryption: true }
      - { name: ""A Bad"", system: ""Mixed FNE"", tgid: ""33"", mode: ""analog"", algo: ""aes"", keyId: ""10"" }
      - { name: ""P25 side"", system: ""Mixed FNE"", tgid: ""31"", mode: ""p25"" }
";

        /// <summary>An NXDN packet as fnecore hands it on (FnePeer's own reading of the header).</summary>
        private static NXDNDataReceivedEvent NxdnEvent(byte[] p, ushort seq, uint stream)
        {
            NXDNMessageType type = (NXDNMessageType)p[4];
            return new NXDNDataReceivedEvent(1, FneUtils.Bytes3ToUInt32(p, 5), FneUtils.Bytes3ToUInt32(p, 8), (p[15] & 0x40) != 0 ? CallType.PRIVATE : CallType.GROUP,
                                             type, type != NXDNMessageType.MESSAGE_TYPE_TX_REL ? FrameType.VOICE : FrameType.TERMINATOR, seq, stream, p);
        }

        /// <summary>An analog packet as fnecore hands it on.</summary>
        private static AnalogDataReceivedEvent AnalogEvent(byte[] p, ushort seq, uint stream)
        {
            AudioFrameType type = (AudioFrameType)(p[15] & 0x0F);
            return new AnalogDataReceivedEvent(1, FneUtils.Bytes3ToUInt32(p, 5), FneUtils.Bytes3ToUInt32(p, 8), CallType.GROUP, type,
                                               type != AudioFrameType.TERMINATOR ? FrameType.VOICE : FrameType.TERMINATOR, seq, stream, p);
        }

        /// <summary>How alike two signals' spectra are: the correlation of their energy in 100 Hz steps, 200 Hz to 3.8 kHz.</summary>
        private static double SpectrumLikeness(short[] a, short[] b)
        {
            double[] Bands(short[] x)
            {
                double[] e = new double[36];
                for (int k = 0; k < e.Length; k++)
                {
                    double w = 2 * Math.PI * (200 + k * 100) / 8000.0, re = 0, im = 0;
                    for (int i = 0; i < x.Length; i++)
                    {
                        re += x[i] * Math.Cos(w * i);
                        im += x[i] * Math.Sin(w * i);
                    }
                    e[k] = Math.Sqrt(re * re + im * im);
                }
                return e;
            }
            double[] ea = Bands(a), eb = Bands(b);
            double ma = ea.Average(), mb = eb.Average(), ab = 0, aa = 0, bb = 0;
            for (int k = 0; k < ea.Length; k++)
            {
                ab += (ea[k] - ma) * (eb[k] - mb);
                aa += (ea[k] - ma) * (ea[k] - ma);
                bb += (eb[k] - mb) * (eb[k] - mb);
            }
            return aa > 0 && bb > 0 ? ab / Math.Sqrt(aa * bb) : 0;
        }

        /// <summary>The best normalised correlation of two signals with b delayed by 0 to maxLag samples.</summary>
        private static double BestCorrelation(short[] a, short[] b, int maxLag)
        {
            double best = 0;
            for (int lag = 0; lag <= maxLag; lag++)
            {
                double ab = 0, aa = 0, bb = 0;
                for (int i = 0; i + lag < b.Length && i < a.Length; i++)
                {
                    ab += (double)a[i] * b[i + lag];
                    aa += (double)a[i] * a[i];
                    bb += (double)b[i + lag] * b[i + lag];
                }
                if (aa > 0 && bb > 0)
                    best = Math.Max(best, ab / Math.Sqrt(aa * bb));
            }
            return best;
        }

        private static void NxdnAnalogTests(string tmp)
        {
            string path = Path.Combine(tmp, "nxdn-analog.yml");
            File.WriteAllText(path, NxdnAnalogCodeplug);
            Codeplug cp = Program.LoadCodeplug(path);
            Codeplug.System sys = cp.Systems[0];
            string hist = Path.Combine(tmp, "mix-history"), settings = Path.Combine(tmp, "mix-settings.json"), rec = Path.Combine(tmp, "mix-recordings");
            DispatchConsole NewMix(TimeSpan? limit = null) =>
                new DispatchConsole(cp, sys, limit ?? TimeSpan.FromSeconds(120), null, null, settings) { NoAudio = true, HistoryFolder = hist, RecordingsFolder = rec };
            ConsoleChannel Ch(DispatchConsole d, string name) => d.Channels.First(c => c.Cfg.Name == name);

            // the codeplug: modes, NXDN's RAN, cipher and key, analog's scrambler code, and settings that can't transmit
            DispatchConsole pc = NewMix();
            ConsoleChannel nClear = Ch(pc, "N Clear"), nSecure = Ch(pc, "N Secure"), nBad = Ch(pc, "N Bad"),
                           aClear = Ch(pc, "A Clear"), aScr = Ch(pc, "A Scrambled"), aBad = Ch(pc, "A Bad");
            Check(nClear.IsNxdn && nClear.IsVoice && !nClear.IsP25 && nClear.Ran == 5 && nClear.Codec == VoiceCodec.Ambe && nClear.TxDescription == "tg 21, NXDN, clear" &&
                  nSecure.Encrypted && nSecure.NxdnCipher == NXDNCrypto.Aes && nSecure.KeyId == 0x10 && nSecure.KeyRequestAlg == 0x84 && nSecure.Selectable &&
                  nSecure.TxDescription == "tg 22, NXDN, AES-256" && nBad.TxConfigError != null && nBad.NoTx &&
                  aClear.IsAnalog && aClear.Codec == VoiceCodec.Analog && !aClear.Encrypted && aScr.Scrambler == 4 && aScr.Encrypted && aScr.Selectable &&
                  aScr.TxDescription == "tg 32, analog, scrambled" && aBad.TxConfigError != null && aBad.TxConfigError.Contains("scrambler_code") &&
                  pc.GetStatus(nClear).Activity == ChannelActivity.Idle && pc.GetStatus(aClear).Activity == ChannelActivity.Idle,
                  $"NXDN and analog: channels read from the codeplug (RAN, cipher and key, scrambler code; bad settings refuse transmit) ({nSecure.TxDescription}; {aScr.TxDescription}; {nBad.TxConfigError})");
            pc.Shutdown();

            FakeAudio fake = new FakeAudio();
            IAudioBackend realAudio = AudioBackend.Current;
            byte[] aesKey = Enumerable.Range(1, 32).Select(i => (byte)(i * 7)).ToArray();
            try
            {
                AudioBackend.Current = fake;

                // NXDN: one console transmits clear; the frames, as the FNE passes them on, play on another's listening channel
                List<(byte[] Packet, ushort Seq, long At)> Transmit(DispatchConsole d, ConsoleChannel on, int frames, out string why, out uint stream)
                {
                    List<(byte[], ushort, long)> sent = new List<(byte[], ushort, long)>();
                    System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                    d.Links[0].NxdnSendForTest = (call, packet, seq) => { lock (sent) sent.Add(((byte[])packet.Clone(), seq, clock.ElapsedMilliseconds)); };
                    d.Links[0].AnalogSendForTest = (packet, seq, s) => { lock (sent) sent.Add(((byte[])packet.Clone(), seq, clock.ElapsedMilliseconds)); };
                    d.Links[0].DmrFactoryForTest = new CliPeer(sys, new KeyStore(), verbose: false);
                    why = d.StartTx(on);
                    IVoiceTransmitter t = d.Transmitter;
                    stream = t?.StreamId ?? 0;
                    for (int i = 0; i < frames; i++)
                    {
                        fake.Input?.Raise(VoicedFrame(i));
                        Thread.Sleep(20);       // at the microphone's pace: both refuse to queue stale audio
                    }
                    d.StopTx(null);
                    if (t is NxdnTransmitter nt)
                        nt.WaitSentForTest(TimeSpan.FromSeconds(10));
                    else if (t is AnalogTransmitter at)
                        at.WaitSentForTest(TimeSpan.FromSeconds(10));
                    lock (sent)
                        return sent.ToList();
                }

                DispatchConsole tc = NewMix();
                tc.NoAudio = false;
                tc.consoleRidForTest = 3100001;
                List<(byte[] Packet, ushort Seq, long At)> nSent = Transmit(tc, Ch(tc, "N Clear"), 30, out string nWhy, out uint nStream);
                List<RecalledCall> nTxKept = tc.RecalledCalls(Ch(tc, "N Clear"));
                bool nTxLog = tc.SnapshotLog(20).Any(l => l.Contains("TX start as 4001 (NXDN) (clear)"));
                tc.Shutdown();
                double nGap = nSent.Count > 3 ? (nSent[^2].At - nSent[1].At) / (double)(nSent.Count - 3) : 0;
                bool nAddressed = nSent.All(x => FneUtils.Bytes3ToUInt32(x.Packet, 5) == 4001 && FneUtils.Bytes3ToUInt32(x.Packet, 8) == 21);
                bool nShape = nSent.Count == 10 && (NXDNMessageType)nSent[0].Packet[4] == NXDNMessageType.MESSAGE_TYPE_VCALL &&
                              (NXDNMessageType)nSent[^1].Packet[4] == NXDNMessageType.MESSAGE_TYPE_TX_REL;
                Check(nWhy == null && nShape && nAddressed && nGap > 60 && nGap < 400 && nTxLog &&
                      nTxKept.Count == 1 && nTxKept[0].Tx && nTxKept[0].Codec == VoiceCodec.Ambe && nTxKept[0].Frames.Count == 32,
                      $"NXDN transmit: call header, {nSent.Count - 2} voice frames {nGap:F0} ms apart, release, from nxdnRid 4001 to TG 21; kept for recall as AMBE ({nWhy})");

                DispatchConsole rc = NewMix();
                rc.recordInline = true;
                ConsoleChannel rN = Ch(rc, "N Clear");
                rc.Select(rN);
                rc.SetRecord(rN, true);
                List<short[]> nHeard = new List<short[]>();
                rN.Rx.Audio += b => { lock (nHeard) nHeard.Add((short[])b.Clone()); };
                for (int i = 0; i < nSent.Count - 1; i++)
                    rc.OnNxdnFrame(rc.Links[0], NxdnEvent(nSent[i].Packet, nSent[i].Seq, nStream));
                ChannelStatus nDuring = rc.GetStatus(rN);
                rc.OnNxdnFrame(rc.Links[0], NxdnEvent(nSent[^1].Packet, nSent[^1].Seq, nStream));
                List<RecalledCall> nKept = rc.RecalledCalls(rN);
                string nRec = rc.lastRecording;
                Check(nDuring.Activity == ChannelActivity.Receiving && nDuring.Text.Contains("4001") && nHeard.Count == 32 && Rms(nHeard.Take(30)) > 300 && !rN.Rx.InCall &&
                      nKept.Count == 1 && nKept[0].Codec == VoiceCodec.Ambe && nKept[0].Frames.Count == 32 && nKept[0].Frames[0].SequenceEqual(nTxKept[0].Frames[0]) &&
                      rc.SnapshotRecent(5).Any(r => r.Chan == "Mixed FNE:N Clear:4001") && nRec != null && File.Exists(nRec),
                      $"NXDN receive: the call is decoded and played ({nHeard.Count} frames, rms {Rms(nHeard.Take(30)):F0}), shown as RX, ended by its release, kept, recorded and in Recent calls");

                // a channel that isn't listening shows the call as busy; the same TG on P25 or analog is another channel
                ConsoleChannel rNs = Ch(rc, "N Secure");
                byte[] busyPacket = (byte[])nSent[2].Packet.Clone();
                busyPacket[10] = 22;     // to TG 22
                rc.OnNxdnFrame(rc.Links[0], NxdnEvent(busyPacket, 2, 999));
                bool nBusy = rc.GetStatus(rNs).Activity == ChannelActivity.Busy;
                rc.clockForTest = () => DateTime.UtcNow.AddSeconds(5);
                rc.CallHousekeeping();
                rc.clockForTest = null;
                Check(nBusy && rc.GetStatus(rNs).Activity == ChannelActivity.Idle, "NXDN receive: a channel that isn't listening shows a call as busy, until it goes quiet");

                // AES: transmitted encrypted with the system's key; a console with the key hears it, one without asks for it and stays muted
                DispatchConsole ec = NewMix();
                ec.NoAudio = false;
                ec.consoleRidForTest = 3100001;
                ec.Links[0].NxdnSendForTest = (call, packet, seq) => { };
                ec.Links[0].DmrFactoryForTest = new CliPeer(sys, new KeyStore(), verbose: false);
                string noKeyWhy = ec.StartTx(Ch(ec, "N Secure"));
                ec.Links[0].Keys.Store(0x84, 0x10, aesKey);
                List<(byte[] Packet, ushort Seq, long At)> eSent = Transmit(ec, Ch(ec, "N Secure"), 16, out string eWhy, out uint eStream);
                bool eLog = ec.SnapshotLog(20).Any(l => l.Contains("TX start as 4001 (NXDN) (AES-256 key 0x0010)"));
                ec.Shutdown();
                Check(noKeyWhy != null && noKeyWhy.Contains("no AES-256 key 0x10") && eWhy == null && eLog && eSent.Count == 6,
                      $"NXDN transmit: an AES channel without its key refuses (never sending in the clear); with it, the call goes out encrypted ({noKeyWhy})");

                rc.Links[0].Keys.Store(0x84, 0x10, aesKey);
                rc.Select(rNs);
                List<short[]> eHeard = new List<short[]>();
                rNs.Rx.Audio += b => { lock (eHeard) eHeard.Add((short[])b.Clone()); };
                foreach ((byte[] p, ushort s, long _) in eSent)
                    rc.OnNxdnFrame(rc.Links[0], NxdnEvent(p, s, eStream));
                List<RecalledCall> eKept = rc.RecalledCalls(rNs);
                Check(eHeard.Count == 16 && Rms(eHeard.Take(14)) > 300 && eKept.Count == 1 && eKept[0].Crypt == "AES-256",
                      $"NXDN receive: an AES call is decrypted with the system's key and played ({eHeard.Count} frames, rms {Rms(eHeard.Take(14)):F0}; kept as {eKept.FirstOrDefault()?.Crypt})");

                DispatchConsole kc = NewMix();
                ConsoleChannel kN = Ch(kc, "N Secure");
                kc.Select(kN);
                List<short[]> kHeard = new List<short[]>();
                List<(byte, ushort)> asked = new List<(byte, ushort)>();
                kN.Rx.Audio += b => kHeard.Add(b);
                kN.Rx.KeyNeeded += (alg, kid) => asked.Add((alg, kid));
                for (int i = 0; i < eSent.Count - 1; i++)
                    kc.OnNxdnFrame(kc.Links[0], NxdnEvent(eSent[i].Packet, eSent[i].Seq, eStream));
                ChannelStatus kStatus = kc.GetStatus(kN);
                kc.OnNxdnFrame(kc.Links[0], NxdnEvent(eSent[^1].Packet, eSent[^1].Seq, eStream));
                Check(kHeard.Count == 0 && kStatus.Activity == ChannelActivity.ReceivingNoKey && asked.SequenceEqual(new[] { ((byte)0x84, (ushort)0x10) }) &&
                      kc.RecalledCalls(kN).Count == 0,
                      $"NXDN receive: an AES call without the key is muted, shows no key, and the key is asked for once ({kStatus.Text})");
                kc.Shutdown();

                // analog: clear, paced 20 ms, played on the other side; recall, replay and recordings in mu-law
                DispatchConsole ac = NewMix();
                ac.NoAudio = false;
                ac.consoleRidForTest = 3100001;
                List<(byte[] Packet, ushort Seq, long At)> aSent = Transmit(ac, Ch(ac, "A Clear"), 25, out string aWhy, out uint aStream);
                List<RecalledCall> aTxKept = ac.RecalledCalls(Ch(ac, "A Clear"));
                bool aLog = ac.SnapshotLog(20).Any(l => l.Contains("TX start as 3100001 (analog) (clear)"));
                double aGap = aSent.Count > 3 ? (aSent[^2].At - aSent[0].At) / (double)(aSent.Count - 2) : 0;
                bool aShape = aSent.Count == 26 && (AudioFrameType)(aSent[0].Packet[15] & 0x0F) == AudioFrameType.VOICE_START &&
                              (AudioFrameType)(aSent[^1].Packet[15] & 0x0F) == AudioFrameType.TERMINATOR &&
                              aSent.All(x => FneUtils.Bytes3ToUInt32(x.Packet, 5) == 3100001 && FneUtils.Bytes3ToUInt32(x.Packet, 8) == 31);
                Check(aWhy == null && aShape && aLog && aGap > 12 && aGap < 120 && aTxKept.Count == 1 && aTxKept[0].Codec == VoiceCodec.Analog && aTxKept[0].Frames.Count == 25,
                      $"analog transmit: {aSent.Count - 1} mu-law frames {aGap:F0} ms apart, then the terminator, from the RID to TG 31; kept for recall as mu-law ({aWhy})");

                ConsoleChannel rA = Ch(rc, "A Clear"), rP = Ch(rc, "P25 side");
                rc.Select(rA);
                rc.SetRecord(rA, true);
                rc.Select(rP);
                List<short[]> aHeard = new List<short[]>();
                rA.Rx.Audio += b => { lock (aHeard) aHeard.Add((short[])b.Clone()); };
                for (int i = 0; i < aSent.Count - 1; i++)
                    rc.OnAnalogFrame(rc.Links[0], AnalogEvent(aSent[i].Packet, aSent[i].Seq, aStream));
                ChannelStatus aDuring = rc.GetStatus(rA);
                rc.OnAnalogFrame(rc.Links[0], AnalogEvent(aSent[^1].Packet, aSent[^1].Seq, aStream));
                List<RecalledCall> aKept = rc.RecalledCalls(rA);
                double aCorr = BestCorrelation(VoicedFrame(5), aHeard.Count > 5 ? aHeard[5] : new short[160], 0);
                string aRec = rc.lastRecording;
                Check(aDuring.Activity == ChannelActivity.Receiving && aHeard.Count == 25 && aCorr > 0.99 && !rA.Rx.InCall && rc.GetStatus(rP).Activity == ChannelActivity.Listening &&
                      aKept.Count == 1 && aKept[0].Codec == VoiceCodec.Analog && aKept[0].Frames.Count == 25 && aRec != null && File.Exists(aRec) &&
                      rc.SnapshotRecent(5).Any(r => r.Chan == "Mixed FNE:A Clear:3100001"),
                      $"analog receive: the call plays as sent (correlation {aCorr:F3}), ended by its terminator, kept, recorded and listed; the P25 channel on the same TG hears nothing");
                List<short[]> aReplayed = new List<short[]>();
                rc.replaySinkForTest = () => new ListSink(aReplayed);
                rc.Replay(rA, aKept[0]);
                WaitFor(() => rc.Replaying == null, 5);
                Check(aReplayed.Count == 25 && BestCorrelation(VoicedFrame(5), aReplayed[5], 0) > 0.99, $"analog recall: the call replays from its mu-law frames ({aReplayed.Count} frames)");

                // scrambled analog: inverted on the way out, undone by a channel with the same code, unintelligible without it
                DispatchConsole sc = NewMix();
                sc.NoAudio = false;
                sc.consoleRidForTest = 3100001;
                List<(byte[] Packet, ushort Seq, long At)> sSent = Transmit(sc, Ch(sc, "A Scrambled"), 25, out string sWhy, out uint sStream);
                List<RecalledCall> sTxKept = sc.RecalledCalls(Ch(sc, "A Scrambled"));
                sc.Shutdown();
                ConsoleChannel rS = Ch(rc, "A Scrambled");
                rc.Select(rS);
                List<short[]> sHeard = new List<short[]>();
                rS.Rx.Audio += b => { lock (sHeard) sHeard.Add((short[])b.Clone()); };
                foreach ((byte[] p, ushort s, long _) in sSent)
                    rc.OnAnalogFrame(rc.Links[0], AnalogEvent(p, s, sStream));
                short[] onWire = new short[160 * 25], descrambled = new short[160 * 25], original = new short[160 * 25];
                for (int f = 0; f < 25; f++)
                {
                    AnalogVoicePacketCodec.TryDecode(sSent[f].Packet, out short[] w);
                    w.CopyTo(onWire, f * 160);
                    if (f < sHeard.Count)
                        sHeard[f].CopyTo(descrambled, f * 160);
                    VoicedFrame(f).CopyTo(original, f * 160);
                }
                double wireCorr = SpectrumLikeness(original, onWire), backCorr = SpectrumLikeness(original, descrambled);
                Check(sWhy == null && sTxKept.Count == 1 && sTxKept[0].Crypt == "scrambled" && sHeard.Count == 25 && wireCorr < 0.5 && backCorr > 0.8 &&
                      rc.RecalledCalls(rS).FirstOrDefault()?.Crypt == "scrambled",
                      $"analog scrambling: the voice's spectrum is inverted on the network (likeness {wireCorr:F2}) and put back by the channel's code (likeness {backCorr:F2})");

                // history: the clear NXDN and analog calls come back after a restart in their own codecs (secure ones aren't kept by default)
                rc.SaveHistory();
                rc.Shutdown();
                DispatchConsole hc = NewMix();
                hc.LoadHistory();
                List<RecalledCall> hN = hc.RecalledCalls(Ch(hc, "N Clear")), hA = hc.RecalledCalls(Ch(hc, "A Clear"));
                string hText = File.ReadAllText(hc.HistoryPath);
                Check(hN.Count == 1 && hN[0].Codec == VoiceCodec.Ambe && hN[0].Frames.Count == 32 && hA.Count == 1 && hA[0].Codec == VoiceCodec.Analog &&
                      hA[0].Frames.Count == 25 && hA[0].Frames[5].SequenceEqual(aKept[0].Frames[5]) && hText.Contains("\"Codec\":\"analog\"") &&
                      hc.RecalledCalls(Ch(hc, "A Scrambled")).Count == 0 && hc.RecalledCalls(Ch(hc, "N Secure")).Count == 0,
                      $"NXDN and analog history: clear calls are saved and come back after a restart (AMBE, mu-law); scrambled and encrypted ones aren't kept by default");
                hc.Shutdown();

                // the FNE rejecting an NXDN or analog call stops it, for its own mode and talkgroup only
                DispatchConsole jc = NewMix();
                jc.NoAudio = false;
                jc.consoleRidForTest = 3100001;
                jc.localSoundForTest = _ => { };
                jc.Links[0].NxdnSendForTest = (call, packet, seq) => { };
                jc.Links[0].AnalogSendForTest = (packet, seq, s) => { };
                jc.Links[0].DmrFactoryForTest = new CliPeer(sys, new KeyStore(), verbose: false);
                ConsoleChannel jN = Ch(jc, "N Clear"), jA = Ch(jc, "A Clear");
                jc.StartTx(jN);
                jc.OnTrafficRejected(jN.Link, Codeplug.ChannelMode.P25, jN.Tg, 0);
                bool nStill = jc.Transmitting;
                jc.OnTrafficRejected(jN.Link, Codeplug.ChannelMode.NXDN, jN.Tg, 0);
                bool nStopped = !jc.Transmitting;
                Thread.Sleep(600);
                jc.StartTx(jA);
                jc.OnTrafficRejected(jA.Link, Codeplug.ChannelMode.NXDN, jA.Tg, 0);
                bool aStill = jc.Transmitting;
                jc.OnTrafficRejected(jA.Link, Codeplug.ChannelMode.Analog, jA.Tg, 0);
                Check(nStill && nStopped && aStill && !jc.Transmitting, "NXDN and analog: the FNE rejecting the call stops it, for its own mode and talkgroup only");

                // not on NXDN yet: patches, tones, radio commands, each with a plain reason; bad settings refuse
                jc.SetFocus(jc.chans.FindIndex(c => c.Cfg.Name == "N Clear"));
                string toneWhy = jc.ToneBlocker(), cmdWhy = jc.SendRadioCommand(0, 1234);
                jc.SetFocus(jc.chans.FindIndex(c => c.Cfg.Name == "A Clear"));     // analog pages are MDC1200 call alerts, from the console's own MDC1200 ID
                string pageWhy = jc.SendDigitalPage(1234);
                string badWhy = jc.StartTx(Ch(jc, "A Bad"));
                Check(!DispatchConsole.CanPatch(jN) && toneWhy != null && toneWhy.Contains("aren't sent on NXDN") && cmdWhy.Contains("over NXDN aren't supported") &&
                      pageWhy.Contains("MDC1200 ID") && badWhy != null && badWhy.Contains("scrambler_code") && !jc.Transmitting,
                      $"NXDN: patches, tones and radio commands aren't on it yet and say so; an analog call alert needs an MDC1200 ID; bad settings refuse transmit ({toneWhy}; {badWhy})");
                jc.Shutdown();
            }
            finally
            {
                AudioBackend.Current = realAudio;
            }

            // the terminal console shows the mode on the card, and PTT's target says it too
            Tui mt = new Tui(cp, sys, TimeSpan.FromSeconds(120), null) { NoAudio = true };
            string mScreen = string.Join("\n", Enumerable.Range(0, 40).Select(y => mt.Render(160, 40).RowText(y)));
            Check(mScreen.Contains("TG 21 NXDN") && mScreen.Contains("PTT → N Clear (tg 21, NXDN, clear)") && !mScreen.Contains("not supported yet"),
                  "NXDN and analog: the TUI shows the mode on the cards, and PTT's target with it");
            mt.Shutdown();
        }
    }
}
