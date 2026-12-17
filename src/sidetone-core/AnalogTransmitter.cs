// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* Analog transmit for the console's PTT: group voice on a talkgroup as 20 ms G.711 mu-law packets, through the
* Windows console's AnalogTxCall (paced on its own task, queued audio finishing before the terminator, voice
* inversion when the channel scrambles). Recall keeps the clear audio, as mu-law.
*/

using dvmconsole;

namespace Sidetone.Core
{
    public sealed class AnalogTransmitter : IVoiceTransmitter
    {
        private readonly FneLink link;
        private readonly int scrambler;
        private readonly object sync = new object();
        private AnalogTxCall call;
        private AnalogTxCall lastEnded;
        private volatile int framesSent, framesOut;

        public VoiceCodec Codec => VoiceCodec.Analog;
        public uint SourceId { get; }
        public uint Talkgroup { get; }
        public byte AlgorithmId => scrambler != 0 ? KeyStore.Inversion : (byte)0;
        public ushort KeyId => 0;
        public bool Encrypted => scrambler != 0;
        public bool IsTransmitting { get; private set; }
        public uint StreamId { get; private set; }
        public DateTime StartedAt { get; private set; }
        public int FramesSent => framesSent;
        /// <summary>
        /// Frames handed over but not on the network yet. The call drops what waits over 250 ms without saying so,
        /// so only frames handed over within that time count: anything older has gone out or been dropped.
        /// </summary>
        public int Queued
        {
            get
            {
                lock (pushedAt)
                {
                    long old = Environment.TickCount64 - 250;
                    while (pushedAt.Count > 0 && pushedAt.Peek() < old)
                        pushedAt.Dequeue();
                    return Math.Min(pushedAt.Count, framesSent - framesOut);
                }
            }
        }
        private readonly Queue<long> pushedAt = new Queue<long>();
        /// <summary>Why the transmission stopped by itself (the network failed), or null.</summary>
        public string Failure { get; private set; }

        public event Action<byte[]> ClearFrame;

        /// <summary>An MDC1200 burst sent at the start in place of the microphone (a pre PTT ID), or null; set before Start.</summary>
        public short[] PreBurst { get; set; }
        /// <summary>An MDC1200 burst sent after the microphone at the end (a post PTT ID), or null.</summary>
        public short[] PostBurst { get; set; }
        private Queue<short[]> pre;

        /// <param name="scrambler">The voice inversion code, 2 to 16, or 0 for none.</param>
        public AnalogTransmitter(FneLink link, uint sourceId, uint talkgroup, int scrambler)
        {
            this.link = link;
            SourceId = sourceId;
            Talkgroup = talkgroup;
            this.scrambler = scrambler;
        }

        public bool Start(out string error)
        {
            lock (sync)
            {
                error = null;
                if (IsTransmitting)
                    return true;
                if (SourceId == 0 || SourceId > 0xFFFFFF)
                {
                    error = "the system has no valid 'rid' in the codeplug (analog needs 1 to 16777215)";
                    return false;
                }
                if (Talkgroup == 0 || Talkgroup > 0xFFFFFF)
                {
                    error = "analog talkgroups are 1 to 16777215";
                    return false;
                }
                if (scrambler != 0 && !AnalogVoiceInversion.TryGetFrequency(scrambler, out _))
                {
                    error = "scrambler_code must be 0 (off) or 2 to 16";
                    return false;
                }
                if (!link.CanSend)
                {
                    error = $"not connected to {link.Name}";
                    return false;
                }

                uint stream = StreamId = P25Transmitter.NewStreamId();
                call = new AnalogTxCall(SourceId, Talkgroup, stream, scrambler, (packet, sequence) =>
                {
                    link.SendAnalog(packet, sequence, stream);
                    framesOut++;
                });
                framesSent = framesOut = 0;
                pre = PreBurst == null ? null : new Queue<short[]>(Mdc1200.Frames(PreBurst));
                Failure = null;
                StartedAt = DateTime.UtcNow;
                IsTransmitting = true;
                return true;
            }
        }

        public void PushAudio(short[] samples)
        {
            AnalogTxCall c;
            lock (sync)
            {
                if (!IsTransmitting)
                    return;
                c = call;
                if (pre?.Count > 0)
                    samples = pre.Dequeue();      // the microphone waits for the PTT ID, as on a radio
            }
            Send(c, samples);
        }

        private void Send(AnalogTxCall c, short[] samples)
        {
            try
            {
                ClearFrame?.Invoke(AnalogVoiceReceiver.Encode(samples));
                c.Process(samples);
                lock (pushedAt)
                    pushedAt.Enqueue(Environment.TickCount64);
                framesSent++;
            }
            catch (InvalidOperationException ex)
            {
                // the sender stopped (the network went away): stop rather than keep queueing
                lock (sync)
                    Failure ??= c.Completion.Exception?.GetBaseException().Message ?? ex.Message;
                Stop();
            }
        }

        public void Stop()
        {
            AnalogTxCall c;
            lock (sync)
            {
                if (!IsTransmitting)
                    return;
                IsTransmitting = false;
                c = call;
                call = null;
                lastEnded = c;
            }
            if (PostBurst == null)
            {
                End(c);
                return;
            }
            // the post PTT ID, fed at the sender's pace (it drops audio queued 250 ms), then the end
            short[] burst = PostBurst;
            _ = Task.Run(() =>
            {
                foreach (short[] frame in Mdc1200.Frames(burst))
                {
                    for (int wait = 0; Queued > 3 && wait < 100; wait++)
                        Thread.Sleep(5);
                    Send(c, frame);
                }
                End(c);
            });
        }

        private static void End(AnalogTxCall c)
        {
            // what's queued still goes out at its pace, then the terminator
            c.End();
            _ = c.Completion.ContinueWith(_ => c.Dispose(), TaskScheduler.Default);
        }

        /// <summary>Waits until everything queued has gone out and the call has ended (self-test).</summary>
        internal bool WaitSentForTest(TimeSpan timeout)
        {
            AnalogTxCall c = call ?? lastEnded;
            try { return c == null || c.Completion.Wait(timeout); }
            catch (AggregateException) { return true; }     // it ended, by failing
        }

        public void Dispose() => Stop();
    } // public sealed class AnalogTransmitter
}
