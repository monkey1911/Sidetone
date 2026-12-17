// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* MDC1200 on analog channels: the console's PTT ID, radio commands and call alerts sent as bursts in a short
* transmission (through the tone job, like an announcement), and the packets heard in analog calls reported.
*/

using fnecore.P25;
using Chan = Sidetone.Core.ConsoleChannel;

namespace Sidetone.Core
{
    public partial class DispatchConsole
    {
        /// <summary>When the PTT ID is sent (<see cref="AppSettings.MdcPttId"/>).</summary>
        public const string MdcAtStart = "start", MdcAtEnd = "end", MdcAtBoth = "both";

        /// <summary>The console's MDC1200 unit ID from Settings, or 0 when none is set.</summary>
        public ushort MdcUnit => Mdc1200.TryParseUnit(Settings?.MdcId, out ushort unit) ? unit : (ushort)0;

        /// <summary>When the PTT ID goes out: <see cref="MdcAtStart"/>, <see cref="MdcAtEnd"/> or <see cref="MdcAtBoth"/>.</summary>
        public string MdcPttId => Settings?.MdcPttId is MdcAtEnd or MdcAtBoth ? Settings.MdcPttId : MdcAtStart;

        /// <summary>Gives an analog transmission the console's PTT ID, when an MDC1200 ID is set.</summary>
        private void AddPttId(AnalogTransmitter t)
        {
            ushort unit = MdcUnit;
            if (unit == 0)
                return;
            if (MdcPttId != MdcAtEnd)
                t.PreBurst = Mdc1200.Encode(new MdcPacket(MdcPacket.PttId, MdcPacket.PttIdPre, unit));
            if (MdcPttId != MdcAtStart)
                t.PostBurst = Mdc1200.Encode(new MdcPacket(MdcPacket.PttId, MdcPacket.PttIdPost, unit));
        }

        /// <summary>
        /// A radio command on the focused analog channel, as MDC1200: check, stun (inhibit) or revive (uninhibit).
        /// </summary>
        private string SendMdcCommand(Chan c, string label, ExtendedFunction fn, uint rid)
        {
            if (!Mdc1200.TryUnitFromRid(rid, out ushort unit))
                return "on an analog channel the radio ID is its MDC1200 unit: 1 to 4 digits (1 to 9999)";
            MdcPacket p = fn switch
            {
                ExtendedFunction.CHECK => new MdcPacket(MdcPacket.RadioCheck, MdcPacket.RadioCheckArg, unit),
                ExtendedFunction.INHIBIT => new MdcPacket(MdcPacket.Inhibit, MdcPacket.InhibitArg, unit),
                _ => new MdcPacket(MdcPacket.Inhibit, MdcPacket.UninhibitArg, unit)
            };
            string why = SendMdc(c, p, $"MDC1200 {label.ToLowerInvariant()}");
            if (why != null)
                return why;
            lastPageRid = rid.ToString();
            MarkDirty();
            AddRecent("radio", Mdc1200.UnitText(unit), $"{label.ToLowerInvariant()} (MDC1200)", tx: true);
            return null;
        }

        /// <summary>A call alert on the focused analog channel, as MDC1200, from the console's own unit ID.</summary>
        private string SendMdcCallAlert(Chan c, uint rid)
        {
            if (!Mdc1200.TryUnitFromRid(rid, out ushort unit))
                return "on an analog channel the radio ID is its MDC1200 unit: 1 to 4 digits (1 to 9999)";
            if (MdcUnit == 0)
                return "set the console's MDC1200 ID in Settings first: a call alert says who it's from";
            string why = SendMdc(c, Mdc1200.CallAlertPacket(unit, MdcUnit), "MDC1200 call alert");
            if (why != null)
                return why;
            lastPageRid = rid.ToString();
            MarkDirty();
            AddRecent("call alert", Mdc1200.UnitText(unit), "MDC1200 call alert", tx: true);
            return null;
        }

        /// <summary>Sends one MDC1200 packet in a short transmission on the channel; null, or why not.</summary>
        private string SendMdc(Chan c, MdcPacket p, string name)
        {
            string why = ToneBlocker();
            if (why != null)
                return why;
            SendTone(TonePlan.FromAudio($"{name} to {p.UnitText}", Mdc1200.Encode(p)), new List<Chan> { c }, quiet: false);
            return toneJob != null ? null : "it wasn't sent (see the log)";
        }

        /// <summary>A packet heard in an analog call (the network thread): logged, and what concerns a dispatcher kept in Recent calls.</summary>
        private void OnMdc(Chan c, MdcPacket p)
        {
            AddLog($"{c.Cfg.Name}: MDC1200 {p.Describe()}");
            string unit = p.UnitText;
            switch (p.Op)
            {
                case MdcPacket.Emergency:
                    AddRecent(c.Cfg.Name, unit, "EMERGENCY (MDC1200)", tx: false);
                    break;
                case MdcPacket.RadioCheckAck:
                    AddRecent("radio", unit, "radio check answered", tx: false);
                    break;
                case MdcPacket.InhibitAck:
                    AddRecent("radio", unit, p.Arg == MdcPacket.UninhibitArg ? "revived" : "stunned", tx: false);
                    break;
                case MdcPacket.CallAlertAck:
                    AddRecent("call alert", unit, "acknowledged", tx: false);
                    break;
                default:
                    if (p.IsDouble && p.Extra?[0] is MdcPacket.CallAlert or 0x81 && p.Unit == MdcUnit && MdcUnit != 0)
                    {
                        string from = Mdc1200.UnitText(p.ExtraUnit);
                        AddRecent("call alert", from, "paged this console (MDC1200)", tx: false);
                        uint rid = Mdc1200.RidFromUnit(p.ExtraUnit);
                        PostToUi(() => NotifyPaged(c.Link, rid));
                    }
                    break;
            }
        }
    } // public partial class DispatchConsole
}
