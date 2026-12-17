// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* NXDN transmit for the console's PTT: group voice on a talkgroup, clear or encrypted (EHR, DES, AES) with a key
* from the system's key store. The microphone's 20 ms blocks are AMBE encoded (the DMR codec) and handed to the
* Windows console's NxdnTxCall, which sends the call header, packs four codewords into each 80 ms frame (fnecore
* encrypts them), paces the frames on its own task and ends with the release. An encrypted channel without its
* key refuses to start, never sending in the clear instead.
*/

using dvmconsole.NXDN;
using fnecore.NXDN;

namespace Sidetone.Core
{
    public sealed class NxdnTransmitter : IVoiceTransmitter
    {
        private readonly FneLink link;
        private readonly byte ran;
        private readonly byte cipher;
        private readonly KeyStore keys;
        private readonly object sync = new object();
        private VoiceEncoder encoder;
        private NxdnTxCall call;
        private NxdnTxCall lastEnded;
        private volatile int framesSent;

        public VoiceCodec Codec => VoiceCodec.Ambe;
        public uint SourceId { get; }
        public uint Talkgroup { get; }
        /// <summary>The key service's algorithm (0x84 AES, 0x81 DES, 1 EHR), or 0 when clear.</summary>
        public byte AlgorithmId => cipher == 0 ? (byte)0 : NxdnVoiceReceiver.KeyAlgorithm(cipher);
        public ushort KeyId { get; }
        public bool Encrypted => cipher != 0;
        public bool IsTransmitting { get; private set; }
        public uint StreamId { get; private set; }
        public DateTime StartedAt { get; private set; }
        public int FramesSent => framesSent;
        /// <summary>Why the transmission stopped by itself (the network failed), or null.</summary>
        public string Failure { get; private set; }

        public event Action<byte[]> ClearFrame;

        /// <param name="cipher">NXDN's cipher number: 0 clear, 1 EHR, 2 DES, 3 AES.</param>
        public NxdnTransmitter(FneLink link, KeyStore keys, uint sourceId, uint talkgroup, byte ran, byte cipher, ushort keyId)
        {
            this.link = link;
            this.keys = keys;
            SourceId = sourceId;
            Talkgroup = talkgroup;
            this.ran = ran;
            this.cipher = cipher;
            KeyId = cipher == 0 ? (ushort)0 : keyId;
        }

        public bool Start(out string error)
        {
            lock (sync)
            {
                error = null;
                if (IsTransmitting)
                    return true;
                if (SourceId == 0 || SourceId > ushort.MaxValue)
                {
                    error = "NXDN radio IDs are 1 to 65535 (set nxdnRid on the system when its rid is larger)";
                    return false;
                }
                if (Talkgroup == 0 || Talkgroup > ushort.MaxValue)
                {
                    error = "NXDN talkgroups are 1 to 65535";
                    return false;
                }
                if (link.DmrFactory == null)
                {
                    error = $"not connected to {link.Name}";
                    return false;
                }

                StreamId = P25Transmitter.NewStreamId();
                NXDNCallData data = new NXDNCallData { SrcId = SourceId, DstId = Talkgroup, TxStreamID = StreamId, Ran = ran };
                byte[] key = null;
                try
                {
                    if (cipher != 0)
                    {
                        if (keys == null || !keys.TryGet(AlgorithmId, KeyId, out key))
                        {
                            error = $"no {KeyStore.AlgorithmName(AlgorithmId)} key 0x{KeyId:X2} yet; not transmitting in the clear on a secure channel";
                            data.Dispose();
                            return false;
                        }
                        data.AlgorithmId = cipher;
                        data.KeyId = KeyId;
                        data.Crypto.SetKey(KeyId, cipher, key);
                    }
                    encoder = new VoiceEncoder(VoiceCodec.Ambe);
                    call = new NxdnTxCall(link.DmrFactory, data, Encode, (packet, sequence) => link.SendNxdn(data, packet, sequence));
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    data.Dispose();
                    error = cipher != 0 ? $"could not use the {KeyStore.AlgorithmName(AlgorithmId)} key 0x{KeyId:X2} ({ex.Message})" : ex.Message;
                    return false;
                }
                finally
                {
                    if (key != null)
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
                }
                framesSent = 0;
                Failure = null;
                StartedAt = DateTime.UtcNow;
                IsTransmitting = true;
                return true;
            }
        }

        private byte[] Encode(short[] samples)
        {
            byte[] ambe = new byte[NXDNFrame.CodewordBytes];
            encoder.encode((short[])samples.Clone(), ambe);
            framesSent++;
            ClearFrame?.Invoke((byte[])ambe.Clone());
            return ambe;
        }

        public void PushAudio(short[] samples)
        {
            NxdnTxCall c;
            lock (sync)
            {
                if (!IsTransmitting)
                    return;
                c = call;
            }
            try { c.Process(samples); }
            catch (InvalidOperationException ex)
            {
                // the sender stopped (the network went away) or fell too far behind: stop rather than send stale audio
                lock (sync)
                    Failure ??= ex.Message;
                Stop();
            }
        }

        public void Stop()
        {
            NxdnTxCall c;
            lock (sync)
            {
                if (!IsTransmitting)
                    return;
                IsTransmitting = false;
                c = call;
                call = null;
                lastEnded = c;
            }
            // what's queued still goes out at its pace (the last frame filled with silence), then the release
            Task done;
            try { done = c.End(); }
            catch (InvalidOperationException) { done = c.Completion; }
            _ = done.ContinueWith(_ => c.Dispose(), TaskScheduler.Default);
        }

        /// <summary>Waits until everything queued has gone out and the call has ended (self-test).</summary>
        internal bool WaitSentForTest(TimeSpan timeout)
        {
            NxdnTxCall c = call ?? lastEnded;
            try { return c == null || c.Completion.Wait(timeout); }
            catch (AggregateException) { return true; }     // it ended, by failing
        }

        public void Dispose() => Stop();
    } // public sealed class NxdnTransmitter
}
