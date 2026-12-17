// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* MDC1200 signalling on analog channels: a 1200 baud burst of 1200 and 1800 Hz tones carrying an opcode, an
* argument and a 16-bit unit ID (PTT ID, emergency, radio check, stun/revive, call alert, and their replies).
* Written for Sidetone from the format: preamble 0x55 x7, sync 07 09 2A 44 6F, then 7-byte blocks (op, arg,
* unit hi, unit lo, CRC-16 lo/hi, 0) with a rate-1/2 convolutional parity half (taps 0, 2, 5, 6), interleaved
* 7 x 16. A tone is 1800 Hz where a bit differs from the one before it, 1200 Hz where it is the same.
*/

namespace Sidetone.Core
{
    /// <summary>One MDC1200 packet; <see cref="Extra"/> is the second block of a double packet (4 bytes), else null.</summary>
    public sealed record MdcPacket(byte Op, byte Arg, ushort Unit, byte[] Extra = null)
    {
        public const byte PttId = 0x01, PttIdPre = 0x80, PttIdPost = 0x00;
        public const byte Emergency = 0x00, EmergencyAck = 0x20;
        public const byte RadioCheck = 0x63, RadioCheckArg = 0x85, RadioCheckAck = 0x03;
        public const byte Inhibit = 0x2B, InhibitAck = 0x0B, InhibitArg = 0x00, UninhibitArg = 0x0C;
        public const byte DoubleA = 0x35, DoubleB = 0x55, DoubleArg = 0x89;
        public const byte CallAlert = 0x83, CallAlertArg = 0x0D, CallAlertAck = 0xA0;

        public bool IsDouble => Op is DoubleA or DoubleB;

        /// <summary>The unit ID as radios show it: four hex digits.</summary>
        public string UnitText => Mdc1200.UnitText(Unit);

        /// <summary>The unit of a double packet's second block (a call alert's caller).</summary>
        public ushort ExtraUnit => Extra == null ? (ushort)0 : (ushort)(Extra[2] << 8 | Extra[3]);

        /// <summary>What the packet means, for the log ("PTT ID 1234", "emergency from 1234").</summary>
        public string Describe() => (Op, Arg) switch
        {
            (PttId, _) => $"PTT ID {UnitText}",
            (Emergency, _) => $"EMERGENCY from {UnitText}",
            (EmergencyAck, _) => $"emergency acknowledged for {UnitText}",
            (RadioCheck, _) => $"radio check to {UnitText}",
            (RadioCheckAck, _) => $"radio {UnitText} answered the radio check",
            (Inhibit, UninhibitArg) => $"revive to {UnitText}",
            (Inhibit, _) => $"stun to {UnitText}",
            (InhibitAck, UninhibitArg) => $"radio {UnitText} confirmed it is revived",
            (InhibitAck, _) => $"radio {UnitText} confirmed it is stunned",
            (CallAlertAck, _) => $"radio {UnitText} acknowledged the call alert",
            _ when IsDouble && Extra?[0] is CallAlert or 0x81 => $"call alert to {UnitText} from {Mdc1200.UnitText(ExtraUnit)}",
            _ => $"MDC1200 op {Op:X2} arg {Arg:X2} unit {UnitText}"
        };
    } // public sealed record MdcPacket

    /// <summary>MDC1200 encoding (to 8 kHz audio) and the helpers the decoder shares.</summary>
    public static class Mdc1200
    {
        public const int SampleRate = 8000, Baud = 1200;
        internal const double SamplesPerBit = (double)SampleRate / Baud;
        internal const ulong Sync = 0x07092A446F;
        private static readonly byte[] Leader = { 0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x07, 0x09, 0x2A, 0x44, 0x6F };

        /// <summary>Peak level of a burst on the air: -14 dBFS, about voice peaks.</summary>
        public const double Amplitude = 0.2;

        /// <summary>A unit ID as four hex digits.</summary>
        public static string UnitText(ushort unit) => unit.ToString("X4");

        /// <summary>
        /// A unit ID as typed: 1 to 4 hex digits, not 0000 or FFFF (no radio has those).
        /// </summary>
        public static bool TryParseUnit(string text, out ushort unit)
        {
            unit = 0;
            text = (text ?? string.Empty).Trim();
            return text.Length is >= 1 and <= 4 &&
                   ushort.TryParse(text, System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out unit) &&
                   unit != 0 && unit != 0xFFFF;
        }

        /// <summary>
        /// The radio command and digital page boxes take a decimal radio ID; on an analog channel its digits are the
        /// MDC unit's hex digits (1234 is unit 1234), as radios show it.
        /// shortcut: units with letters (A-F) can't be typed there; take hex text in the boxes if someone needs them.
        /// </summary>
        public static bool TryUnitFromRid(uint rid, out ushort unit) => TryParseUnit(rid.ToString(System.Globalization.CultureInfo.InvariantCulture), out unit);

        /// <summary>A unit shown as a radio ID (the same digits) when it has no letters; else 0.</summary>
        public static uint RidFromUnit(ushort unit) =>
            uint.TryParse(UnitText(unit), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint rid) ? rid : 0;

        /// <summary>The burst for one packet as 8 kHz samples.</summary>
        public static short[] Encode(MdcPacket p, double amplitude = Amplitude)
        {
            List<byte> bytes = new List<byte>(Leader);
            bytes.AddRange(Block(p.Op, p.Arg, (byte)(p.Unit >> 8), (byte)p.Unit));
            if (p.Extra != null)
                bytes.AddRange(Block(p.Extra[0], p.Extra[1], p.Extra[2], p.Extra[3]));

            int bits = bytes.Count * 8;
            short[] pcm = new short[(int)Math.Ceiling(bits * SamplesPerBit)];
            double phase = 0, peak = amplitude * short.MaxValue;
            int last = 0;
            for (int n = 0, bit = -1, hz = 0; n < pcm.Length; n++)
            {
                int b = (int)(n / SamplesPerBit);
                if (b != bit)
                {
                    bit = b;
                    int v = bytes[b / 8] >> (7 - b % 8) & 1;
                    hz = v != last ? 1800 : 1200;
                    last = v;
                }
                pcm[n] = (short)Math.Round(Math.Sin(phase) * peak);
                phase += 2 * Math.PI * hz / SampleRate;
            }
            return pcm;
        }

        /// <summary>Audio cut into 20 ms frames (160 samples), the last one padded with silence.</summary>
        public static IEnumerable<short[]> Frames(short[] pcm)
        {
            for (int i = 0; i < pcm.Length; i += 160)
            {
                short[] frame = new short[160];
                Array.Copy(pcm, i, frame, 0, Math.Min(160, pcm.Length - i));
                yield return frame;
            }
        }

        /// <summary>A call alert (page) to <paramref name="target"/> from <paramref name="from"/>: a double packet.</summary>
        public static MdcPacket CallAlertPacket(ushort target, ushort from) =>
            new MdcPacket(MdcPacket.DoubleA, MdcPacket.DoubleArg, target, new[] { MdcPacket.CallAlert, MdcPacket.CallAlertArg, (byte)(from >> 8), (byte)from });

        /// <summary>One 14-byte block as sent: the data, its CRC, the parity half, interleaved.</summary>
        internal static byte[] Block(byte b0, byte b1, byte b2, byte b3)
        {
            byte[] data = new byte[14];
            data[0] = b0; data[1] = b1; data[2] = b2; data[3] = b3;
            ushort crc = Crc(data, 4);
            data[4] = (byte)crc;
            data[5] = (byte)(crc >> 8);

            int reg = 0;        // the last 7 data bits, newest in bit 0
            for (int s = 0; s < 56; s++)
            {
                reg = (reg << 1 | data[s / 8] >> (s % 8) & 1) & 0x7F;
                int parity = (reg ^ reg >> 2 ^ reg >> 5 ^ reg >> 6) & 1;
                data[7 + s / 8] |= (byte)(parity << (s % 8));
            }

            // bit s (LSB first in each byte) goes out at (s % 7) * 16 + s / 7, MSB first in each byte
            byte[] sent = new byte[14];
            for (int s = 0; s < 112; s++)
            {
                int t = s % 7 * 16 + s / 7;
                if ((data[s / 8] >> (s % 8) & 1) != 0)
                    sent[t / 8] |= (byte)(0x80 >> (t % 8));
            }
            return sent;
        }

        /// <summary>The inverse of <see cref="Block"/>'s interleaving and checks: the 4 data bytes, or null when the CRC fails.</summary>
        internal static byte[] Unblock(ReadOnlySpan<byte> bits)
        {
            byte[] data = new byte[14];
            for (int s = 0; s < 112; s++)
                if (bits[s % 7 * 16 + s / 7] != 0)
                    data[s / 8] |= (byte)(1 << (s % 8));
            ushort crc = Crc(data, 4);
            // shortcut: no error correction from the parity half; the network carries the audio cleanly, so the CRC alone decides
            return data[4] == (byte)crc && data[5] == (byte)(crc >> 8) ? data[..4] : null;
        }

        /// <summary>MDC1200's CRC-16: CCITT polynomial, reflected, initial 0, final XOR FFFF.</summary>
        internal static ushort Crc(byte[] data, int count)
        {
            ushort crc = 0;
            for (int i = 0; i < count; i++)
            {
                crc ^= data[i];
                for (int k = 0; k < 8; k++)
                    crc = (crc & 1) != 0 ? (ushort)(crc >> 1 ^ 0x8408) : (ushort)(crc >> 1);
            }
            return (ushort)(crc ^ 0xFFFF);
        }
    } // public static class Mdc1200

    /// <summary>
    /// Finds MDC1200 bursts in 8 kHz audio, fed a block at a time. Eight bit clocks a fraction of a bit apart each
    /// judge every bit by its frequency (the signal's lag-2 autocorrelation, so the level doesn't matter); the first
    /// to find the sync word and a good CRC wins, and the others' copies of the same packet are dropped.
    /// </summary>
    public sealed class MdcDecoder
    {
        private const int Clocks = 8;
        private const double Threshold = -0.63;     // lag-2 autocorrelation: -0.31 at 1200 Hz, -0.95 at 1800 Hz
        private const int SyncErrors = 2;

        private sealed class Clock
        {
            public double NextEdge;
            public double Num, Den;
            public int LastBit;
            public ulong Shift;
            public bool Inverted;
            public byte[] Bits;      // collecting a block after the sync: 0/1 per bit
            public int Count;
            public byte[] First;     // a double packet's first block
        }

        private readonly Clock[] clocks = new Clock[Clocks];
        private long n;                     // samples seen
        private short x1, x2;               // the two samples before this one
        private long lastFoundAt = long.MinValue;
        private MdcPacket lastFound;

        /// <summary>Raised for each packet found.</summary>
        public event Action<MdcPacket> Packet;

        public MdcDecoder()
        {
            for (int i = 0; i < Clocks; i++)
                clocks[i] = new Clock { NextEdge = Mdc1200.SamplesPerBit * (i + 1) / Clocks };
        }

        /// <summary>Starts over (a new call).</summary>
        public void Reset()
        {
            for (int i = 0; i < Clocks; i++)
                clocks[i] = new Clock { NextEdge = n + Mdc1200.SamplesPerBit * (i + 1) / Clocks };
        }

        public void Feed(ReadOnlySpan<short> samples)
        {
            foreach (short s in samples)
            {
                double num = (double)s * x2, den = ((double)s * s + (double)x2 * x2) / 2;
                foreach (Clock c in clocks)
                {
                    c.Num += num;
                    c.Den += den;
                    if (n + 1 >= c.NextEdge)
                    {
                        c.NextEdge += Mdc1200.SamplesPerBit;
                        bool change = c.Den > 0 && c.Num / c.Den < Threshold;
                        c.Num = c.Den = 0;
                        Bit(c, change ? c.LastBit ^ 1 : c.LastBit);
                    }
                }
                x2 = x1;
                x1 = s;
                n++;
            }
        }

        private void Bit(Clock c, int bit)
        {
            c.LastBit = bit;
            if (c.Bits != null)
            {
                c.Bits[c.Count++] = (byte)(bit ^ (c.Inverted ? 1 : 0));
                if (c.Count == 112)
                    Block(c);
                return;
            }
            c.Shift = (c.Shift << 1 | (uint)bit) & 0xFF_FFFF_FFFF;
            int errors = System.Numerics.BitOperations.PopCount(c.Shift ^ Mdc1200.Sync);
            int inverse = System.Numerics.BitOperations.PopCount(~c.Shift & 0xFF_FFFF_FFFF ^ Mdc1200.Sync);
            if (errors <= SyncErrors || inverse <= SyncErrors)
            {
                c.Inverted = inverse < errors;
                c.Bits = new byte[112];
                c.Count = 0;
                c.First = null;
            }
        }

        private void Block(Clock c)
        {
            byte[] data = Mdc1200.Unblock(c.Bits);
            c.Bits = null;
            c.Shift = 0;
            if (data == null)
            {
                c.First = null;
                return;
            }
            if (c.First == null && data[0] is MdcPacket.DoubleA or MdcPacket.DoubleB)
            {
                c.First = data;         // the second block follows at once
                c.Bits = new byte[112];
                c.Count = 0;
                return;
            }
            byte[] head = c.First ?? data;
            MdcPacket p = new MdcPacket(head[0], head[1], (ushort)(head[2] << 8 | head[3]), c.First != null ? data : null);
            c.First = null;

            // the other clocks find the same burst within a bit or two of this one
            if (lastFound != null && SamePacket(lastFound, p) && n - lastFoundAt < Mdc1200.SampleRate / 2)
                return;
            lastFound = p;
            lastFoundAt = n;
            Packet?.Invoke(p);
        }

        private static bool SamePacket(MdcPacket a, MdcPacket b) =>
            a.Op == b.Op && a.Arg == b.Arg && a.Unit == b.Unit && (a.Extra == null ? b.Extra == null : b.Extra != null && a.Extra.AsSpan().SequenceEqual(b.Extra));
    } // public sealed class MdcDecoder
}
