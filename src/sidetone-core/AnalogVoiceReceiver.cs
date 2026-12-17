// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* Analog receive for one listening channel: group calls on its talkgroup, 20 ms of G.711 mu-law a packet
* (fnecore's AnalogVoicePacketCodec), as the Windows console's R02A00. A channel with a scrambler_code undoes the
* voice inversion while its transmit is scrambled (on a selectable channel switched to clear, calls play as sent).
* Codewords for Instant recall and recordings are the clear audio as mu-law, 160 bytes a frame.
*/

using dvmconsole;
using fnecore;
using fnecore.Analog;

namespace Sidetone.Core
{
    public sealed class AnalogVoiceReceiver : IVoiceReceiver
    {
        private readonly uint talkgroup;
        private readonly Func<int> scrambler;
        private readonly object sync = new object();
        private AnalogVoiceInversion inverter;
        private readonly MdcDecoder mdc = new MdcDecoder();

        private uint streamId;
        private uint sourceId;
        private uint networkSource;     // the source the packets carry (an MDC PTT ID may name the talker instead)
        private DateTime callStarted;
        private DateTime lastFrame;
        private int callFrames;

        public event Action<short[]> Audio;
        public event Action<string> Status;
        public event Action<byte, ushort> KeyNeeded { add { } remove { } }     // analog has no keys
        public event Action<byte[]> Codeword;
        public event Action<uint> CallStarted;
        public event Action<uint, double, int, int, string> CallEnded;
        /// <summary>Raised with each MDC1200 packet heard in a call (on the network thread, under the receiver's lock).</summary>
        public event Action<MdcPacket> Mdc;

        public VoiceCodec Codec => VoiceCodec.Analog;
        public bool InCall => streamId != 0;
        public uint CurrentSource => sourceId;
        public uint CurrentStreamId => streamId;
        public byte CurrentAlgorithm => inverter != null ? KeyStore.Inversion : (byte)0;
        public ushort CurrentKeyId => 0;
        public DateTime CallStartedAt => callStarted;
        public bool CallHasMuted => false;
        public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
        public Func<uint, string> DescribeSource { get; set; }

        /// <summary>Audio frames played since start.</summary>
        public long FramesDecoded { get; private set; }

        private string Src(uint rid) => DescribeSource?.Invoke(rid) ?? rid.ToString();

        /// <param name="talkgroup">The channel's talkgroup.</param>
        /// <param name="scrambler">The scrambler code to undo for a call starting now (0: none); read at each call's start.</param>
        public AnalogVoiceReceiver(uint talkgroup, Func<int> scrambler = null)
        {
            this.talkgroup = talkgroup;
            this.scrambler = scrambler ?? (() => 0);
            mdc.Packet += OnMdc;
        }

        private void OnMdc(MdcPacket p)
        {
            // a PTT ID names the talker when its digits read as a radio ID (1234 for unit 1234)
            if (p.Op == MdcPacket.PttId && streamId != 0 && Mdc1200.RidFromUnit(p.Unit) is uint rid and not 0)
                SetSource(rid);
            Mdc?.Invoke(p);
        }

        /// <summary>The talker became known during the call (a PTT ID, or the network's late source update).</summary>
        private void SetSource(uint rid)
        {
            if (rid == sourceId)
                return;
            sourceId = rid;
            Status?.Invoke($"talker is {Src(rid)}");
        }

        /// <summary>One analog packet from the network.</summary>
        public void Handle(AnalogDataReceivedEvent e) => Handle(e.SrcId, e.DstId, e.CallType, e.AudioFrameType, e.StreamId, e.Data);

        /// <summary>One analog packet (self-test entry: the same fields as the network event).</summary>
        public void Handle(uint srcId, uint dstId, CallType callType, AudioFrameType type, uint stream, byte[] packet)
        {
            if (callType != CallType.GROUP || dstId != talkgroup || stream == 0 || srcId == 0)
                return;
            bool terminator = type == AudioFrameType.TERMINATOR;
            if (!terminator && type is not (AudioFrameType.VOICE_START or AudioFrameType.VOICE))
                return;
            lock (sync)
            {
                if (terminator)
                {
                    if (stream == streamId)
                        EndCall();
                    return;     // a late or repeated terminator never starts a call
                }
                if (!AnalogVoicePacketCodec.TryDecode(packet, out short[] samples))
                    return;
                if (stream != streamId)
                {
                    if (streamId != 0)
                        EndCall();      // another call took the talkgroup without its end arriving
                    StartCall(srcId, stream);
                }
                else if (srcId != networkSource)
                {
                    networkSource = srcId;
                    SetSource(srcId);      // as the Windows console: analog may name the talker late (a gateway's MDC decode)
                }
                lastFrame = Clock();

                byte[] law;
                if (inverter != null)
                {
                    inverter.Process(samples);
                    law = Encode(samples);
                }
                else
                    law = packet.AsSpan(20, AnalogVoicePacketCodec.SampleCount).ToArray();
                Codeword?.Invoke(law);
                FramesDecoded++;
                callFrames++;
                mdc.Feed(samples);
                Audio?.Invoke(samples);
            }
        }

        /// <summary>20 ms of audio as mu-law (what analog frames are kept as).</summary>
        internal static byte[] Encode(short[] samples)
        {
            byte[] law = new byte[samples.Length];
            for (int i = 0; i < samples.Length; i++)
                law[i] = AnalogVoicePacketCodec.EncodeSample(samples[i]);
            return law;
        }

        public bool EndIfIdle(TimeSpan after)
        {
            lock (sync)
            {
                TimeSpan quiet = Clock() - lastFrame;
                if (streamId == 0 || quiet <= after)
                    return false;
                Status?.Invoke($"call from {Src(sourceId)}: its end didn't arrive (lost on the way), so it was ended after {quiet.TotalSeconds:F0} s without frames");
                EndCall(quiet);
                return true;
            }
        }

        private void StartCall(uint srcId, uint stream)
        {
            streamId = stream;
            sourceId = networkSource = srcId;
            callStarted = DateTime.Now;
            callFrames = 0;
            mdc.Reset();
            int code = scrambler();
            inverter = code != 0 && AnalogVoiceInversion.TryGetFrequency(code, out _) ? new AnalogVoiceInversion(code) : null;
            Status?.Invoke($"CALL START  src {Src(srcId)}  tg {talkgroup} (analog)  stream {stream}");
            CallStarted?.Invoke(srcId);
        }

        private void EndCall(TimeSpan quiet = default)
        {
            double secs = Math.Max(0, (DateTime.Now - callStarted - quiet).TotalSeconds);
            string crypt = inverter != null ? KeyStore.AlgorithmName(KeyStore.Inversion) : "clear";
            Status?.Invoke($"CALL END    src {Src(sourceId)}  tg {talkgroup} (analog)  {secs:F1} s, {crypt}, {callFrames} audio frames played");
            streamId = 0;
            CallEnded?.Invoke(sourceId, secs, callFrames, 0, crypt);
        }

        public void Dispose() { }
    } // public sealed class AnalogVoiceReceiver
}
