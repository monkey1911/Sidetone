// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* NXDN receive for one listening channel: group calls on its talkgroup, read through fnecore's NXDNFrame (as the
* Windows console's R02A00 does), each 80 ms frame's four AMBE codewords (the DMR layout) decoded like DMR's.
* Encrypted calls (EHR, DES, AES) are decrypted with the system's keys, asked of the FNE when missing.
*/

using dvmconsole.NXDN;
using fnecore;
using fnecore.NXDN;

namespace Sidetone.Core
{
    public sealed class NxdnVoiceReceiver : IVoiceReceiver
    {
        private readonly uint talkgroup;
        private readonly KeyStore keys;
        private readonly object sync = new object();
        private readonly NxdnAmbeCodec codec = new NxdnAmbeCodec();
        private VoiceDecoder decoder;
        private NXDNCallData call;

        private uint streamId;
        private uint sourceId;
        private DateTime callStarted;
        private DateTime lastFrame;
        private int callFrames;
        private int callMuted;
        private bool keyAsked;

        public event Action<short[]> Audio;
        public event Action<string> Status;
        public event Action<byte, ushort> KeyNeeded;
        public event Action<byte[]> Codeword;
        public event Action<uint> CallStarted;
        public event Action<uint, double, int, int, string> CallEnded;

        public VoiceCodec Codec => VoiceCodec.Ambe;
        public bool InCall => streamId != 0;
        public uint CurrentSource => sourceId;
        public uint CurrentStreamId => streamId;
        /// <summary>The key service's algorithm (0x84 AES, 0x81 DES, 1 EHR), so keys and names are shared with P25; 0 when clear.</summary>
        public byte CurrentAlgorithm => call != null && call.IsEncrypted ? KeyAlgorithm(call.AlgorithmId) : (byte)0;
        public ushort CurrentKeyId => call?.KeyId ?? 0;
        public DateTime CallStartedAt => callStarted;
        public bool CallHasMuted => callMuted > 0;
        public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
        public Func<uint, string> DescribeSource { get; set; }

        /// <summary>AMBE codewords decoded since start.</summary>
        public long FramesDecoded { get; private set; }

        /// <summary>The key service's algorithm for an NXDN cipher; 0xFF for one NXDN doesn't have.</summary>
        internal static byte KeyAlgorithm(byte cipher) => cipher is NXDNCrypto.Ehr or NXDNCrypto.Des or NXDNCrypto.Aes ? NXDNCrypto.ToKeyRequestAlgorithm(cipher) : (byte)0xFF;

        private string Src(uint rid) => DescribeSource?.Invoke(rid) ?? rid.ToString();

        public NxdnVoiceReceiver(uint talkgroup, KeyStore keys)
        {
            this.talkgroup = talkgroup;
            this.keys = keys;
            decoder = new VoiceDecoder(VoiceCodec.Ambe);
        }

        /// <summary>One NXDN packet from the network.</summary>
        public void Handle(NXDNDataReceivedEvent e) => Handle(e.SrcId, e.DstId, e.CallType, e.StreamId, e.PacketSequence, e.Data);

        /// <summary>One NXDN packet (self-test entry: the same fields as the network event).</summary>
        public void Handle(uint srcId, uint dstId, CallType callType, uint stream, ushort sequence, byte[] packet)
        {
            if (callType != CallType.GROUP || dstId != talkgroup || stream == 0 || srcId is 0 or > ushort.MaxValue || packet == null)
                return;
            lock (sync)
            {
                if (decoder == null)
                    return;     // disposed
                bool isNew = stream != streamId;
                NXDNCallData state = isNew ? new NXDNCallData { SrcId = srcId, DstId = dstId, TxStreamID = stream } : call;
                byte[] voice = new byte[NXDNFrame.VoiceBytes];
                int got;
                try { got = NXDNFrame.Decode(state, packet, sequence, voice, codec, ResolveKey); }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ObjectDisposedException)
                {
                    if (isNew)
                        state.Dispose();
                    return;
                }
                // a late or repeated release must not start a call
                if (!state.LastPacketAccepted || (isNew && state.IsReleased))
                {
                    if (isNew)
                        state.Dispose();
                    return;
                }

                if (isNew)
                {
                    if (streamId != 0)
                        EndCall();      // another call took the talkgroup without its end arriving
                    StartCall(state, srcId, stream);
                }
                lastFrame = Clock();

                if (state.IsEncrypted && !state.Crypto.HasKey())
                {
                    if (got == 0)
                        callMuted++;
                    if (!keyAsked && state.HasCallInfo)
                    {
                        keyAsked = true;
                        byte alg = KeyAlgorithm(state.AlgorithmId);
                        Status?.Invoke($"call from {Src(sourceId)} is NXDN {KeyStore.AlgorithmName(alg)} key 0x{state.KeyId:X2}; no key yet, muted until it arrives");
                        if (KeyStore.IsSupported(alg))
                            KeyNeeded?.Invoke(alg, state.KeyId);
                    }
                }

                for (int at = 0; at + NXDNFrame.CodewordBytes <= got; at += NXDNFrame.CodewordBytes)
                {
                    byte[] cw = voice.AsSpan(at, NXDNFrame.CodewordBytes).ToArray();
                    Codeword?.Invoke((byte[])cw.Clone());
                    short[] samples = new short[P25VoiceReceiver.FrameSamples];
                    decoder.decode(cw, samples);
                    FramesDecoded++;
                    callFrames++;
                    Audio?.Invoke(samples);
                }

                if (state.IsReleased)
                    EndCall();
            }
        }

        /// <summary>A key for fnecore's decoder: NXDN cipher numbers are looked up under the key service's algorithm.</summary>
        private byte[] ResolveKey(byte cipher, ushort keyId)
        {
            byte alg = KeyAlgorithm(cipher);
            return keys != null && keys.TryGet(alg, keyId, out byte[] key) ? key : null;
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

        private void StartCall(NXDNCallData state, uint srcId, uint stream)
        {
            call?.Dispose();
            call = state;
            streamId = stream;
            sourceId = srcId;
            callStarted = DateTime.Now;
            callFrames = 0;
            callMuted = 0;
            keyAsked = false;
            decoder = new VoiceDecoder(VoiceCodec.Ambe);     // fresh decoder state per call
            Status?.Invoke($"CALL START  src {Src(srcId)}  tg {talkgroup} (NXDN)  stream {stream}");
            CallStarted?.Invoke(srcId);
        }

        private void EndCall(TimeSpan quiet = default)
        {
            double secs = Math.Max(0, (DateTime.Now - callStarted - quiet).TotalSeconds);
            string crypt = call?.IsEncrypted == true ? $"NXDN {KeyStore.AlgorithmName(KeyAlgorithm(call.AlgorithmId))} key 0x{call.KeyId:X2}" : "clear";
            string muted = callMuted > 0 ? $", {callMuted} muted" : string.Empty;
            Status?.Invoke($"CALL END    src {Src(sourceId)}  tg {talkgroup} (NXDN)  {secs:F1} s, {crypt}, {callFrames} voice frames played{muted}");
            streamId = 0;
            CallEnded?.Invoke(sourceId, secs, callFrames, callMuted, crypt);
        }

        public void Dispose()
        {
            lock (sync)
            {
                call?.Dispose();
                call = null;
                decoder = null;
            }
        }
    } // public sealed class NxdnVoiceReceiver
}
