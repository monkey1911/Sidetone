// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* Connects to an FNE master as a console peer (using fnecore) and forwards
* P25, DMR, NXDN and analog traffic to the console, which hands it to its channels' receivers.
*/

using System.Net;
using dvmconsole;
using fnecore;
using fnecore.DMR;
using fnecore.NXDN;
using fnecore.P25;
using fnecore.P25.KMM;
using fnecore.P25.LC.TSBK;

namespace Sidetone.Core
{
    /// <summary>
    /// FNE console peer for the CLI.
    /// </summary>
    public sealed class CliPeer : fnecore.FneSystemBase, IP25TrafficSink
    {
        private readonly KeyStore keys;
        private readonly bool verbose;
        private readonly uint consoleRid;
        private readonly object keyLock = new object();
        private readonly List<(byte alg, ushort kid)> pendingKeyRequests = new List<(byte, ushort)>();

        /// <summary>Raised with a status line for the user.</summary>
        public event Action<string> Status;

        /// <summary>Raised on the network thread for every P25 frame from the FNE (all talkgroups).</summary>
        public event Action<P25DataReceivedEvent> P25Frame;

        /// <summary>
        /// The talkgroups the FNE announced for this peer (its rules: active, and deactivated ones marked Invalid), or
        /// an empty list before any arrived. A copy: fnecore changes its list on the network thread.
        /// </summary>
        public IReadOnlyList<TalkgroupEntry> AnnouncedTalkgroups
        {
            get
            {
                for (int tries = 0; tries < 3; tries++)
                {
                    try { return fne.AnnouncedTGs?.ToArray() ?? Array.Empty<TalkgroupEntry>(); }
                    catch (InvalidOperationException) { /* changed while read; again */ }
                    catch (ArgumentException) { }
                }
                return Array.Empty<TalkgroupEntry>();     // couldn't read it: as if none arrived (allowed, as the Windows console)
            }
        }

        /// <summary>A DMR packet from the network (group or private; the console picks what it listens to).</summary>
        public event Action<DMRDataReceivedEvent> DmrFrame;

        /// <summary>An NXDN packet from the network.</summary>
        public event Action<NXDNDataReceivedEvent> NxdnFrame;

        /// <summary>An analog packet from the network.</summary>
        public event Action<AnalogDataReceivedEvent> AnalogFrame;

        /// <summary>The FNE rejected what this peer is sending (In-Call Control, reject traffic): the mode, talkgroup, DMR slot (1 or 2; 0 = either). Network thread.</summary>
        public event Action<Codeplug.ChannelMode, uint, byte> TrafficRejected;

        /// <summary>
        /// Raised for every P25 control message (TSDU): LCO, header source and destination, and the decoded 12-byte
        /// TSBK (null if it couldn't be decoded). The receiver decides what concerns it: a radio's reply to a radio
        /// check is addressed to the radio, with the console RID only in the argument.
        /// </summary>
        public event Action<byte, uint, uint, byte[]> P25Control;

        /// <summary>
        /// True while the master has us logged in. fnecore logs in again by itself when the connection is lost (no
        /// pongs, the master closing, a network change), and its state says so; a flag set at login wouldn't.
        /// </summary>
        public bool Connected => fne.Information?.State == ConnectionState.RUNNING;

        internal FnePeer PeerForTest => fne;

        /// <summary>The console RID from the codeplug (0 if missing); used as the source of key requests and transmissions.</summary>
        public uint ConsoleRid => consoleRid;

        /// <summary>Radio aliases for this system; downloaded from the FNE after each login when syncRadioAliases is on.</summary>
        public RadioAliasBook Aliases { get; set; }

        /// <summary>Downloads the alias list from the FNE now (manual refresh).</summary>
        public void SyncAliases()
        {
            if (Aliases == null)
                return;
            if (!Connected)
            {
                Status?.Invoke("aliases: not connected to the FNE yet");
                return;
            }
            _ = Aliases.SyncAsync(fne, manual: true);
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="CliPeer"/> class.
        /// </summary>
        public CliPeer(Codeplug.System system, KeyStore keys, bool verbose)
            : base(CreatePeer(system), verbose ? LogLevel.DEBUG : LogLevel.INFO)
        {
            this.keys = keys;
            this.verbose = verbose;

            // key requests identify the requesting radio; the console uses its configured RID
            uint.TryParse(system.Rid, out consoleRid);

            fne.P25InCallControl += (s, e) => OnInCallControl(Codeplug.ChannelMode.P25, e.DstId, 0, e.Command);
            fne.DMRInCallControl += (s, e) => OnInCallControl(Codeplug.ChannelMode.DMR, e.DstId, e.Slot, e.Command);
            fne.NXDNInCallControl += (s, e) => OnInCallControl(Codeplug.ChannelMode.NXDN, e.DstId, 0, e.Command);
            fne.AnalogInCallControl += (s, e) => OnInCallControl(Codeplug.ChannelMode.Analog, e.DstId, 0, e.Command);

            fne.Logger = (LogLevel level, string message) =>
            {
                // fnecore levels are flags (INFO 0, WARNING 1, ERROR 2, DEBUG 4, FATAL 8): show all but DEBUG unless verbose
                if (level != LogLevel.DEBUG || verbose)
                    Status?.Invoke($"fne {level}: {message}");
            };
        }

        /// <summary>In-Call Control from the FNE: only "reject traffic" concerns a console (the rest is DMR radio power control).</summary>
        internal void OnInCallControl(Codeplug.ChannelMode mode, uint tg, byte slot, byte command)
        {
            if (command == Constants.NET_ICC_REJECT_TRAFFIC)
                TrafficRejected?.Invoke(mode, tg, slot);
        }

        /// <summary>
        /// The FNE's address: an IP address as it is, or a host name looked up (IPv4 first). Spaces around it are
        /// ignored. Throws FneAddressException, saying what to check, when the name can't be found.
        /// </summary>
        internal static IPAddress ResolveAddress(string text)
        {
            string host = (text ?? string.Empty).Trim();
            if (IPAddress.TryParse(host, out IPAddress ip))
                return ip;
            if (host.Contains("://"))
                throw new FneAddressException(host, "the FNE's address has a scheme (like http://) in it: the codeplug's address should be just the host name or IP address");
            int colon = host.LastIndexOf(':');
            if (colon > 0 && host.IndexOf(':') == colon && int.TryParse(host.Substring(colon + 1), out _))
                throw new FneAddressException(host, "the FNE's address has a port in it: the codeplug's address should be just the host name, with the port in its own field");
            try
            {
                IPAddress[] found = Dns.GetHostAddresses(host);
                return found.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) ?? found.FirstOrDefault()
                    ?? throw new FneAddressException(host, "the FNE's address was looked up but has no IP address");
            }
            catch (System.Net.Sockets.SocketException ex)
            {
                throw new FneAddressException(host, $"couldn't find the FNE's address ({ex.SocketErrorCode}). Check this device's internet connection, " +
                                                    "the address in the codeplug, and whether it only works on a particular network or VPN");
            }
        }

        /// <summary>
        /// What the FNE is told this peer runs, in the Windows console's form (CONSOLE_R01A02: major and minor), with the
        /// platform after it: SIDETONE_R00A31_LNX. The FNE's peer list then shows the version and OS of each Sidetone.
        /// </summary>
        internal static string SoftwareId(Version v, string os) =>
            $"SIDETONE_R{(v?.Major ?? 0):D2}A{(v?.Minor ?? 0):D2}" + (os != null ? "_" + os : string.Empty);

        /// <summary>The platform as the FNE is told it: LNX, AND, WIN or MAC (null for anything else).</summary>
        internal static string OsTag() =>
            OperatingSystem.IsAndroid() ? "AND" : OperatingSystem.IsLinux() ? "LNX" : OperatingSystem.IsWindows() ? "WIN" : OperatingSystem.IsMacOS() ? "MAC" : null;

        /// <summary>
        /// Builds the fnecore peer from a codeplug system entry.
        /// </summary>
        private static FnePeer CreatePeer(Codeplug.System system)
        {
            if (string.IsNullOrWhiteSpace(system.Address))
                throw new ArgumentException($"system '{system.Name}' has no address");

            IPAddress address = ResolveAddress(system.Address);

            string networkKey = system.Encrypted ? system.PresharedKey : null;
            FnePeer peer = new FnePeer("SIDETONE", system.PeerId, new IPEndPoint(address, system.Port), networkKey);
            if (!string.IsNullOrWhiteSpace(system.KmfPresharedKey))
                peer.SetKMFPresharedKey(system.KmfPresharedKey);

            string identity = string.IsNullOrWhiteSpace(system.Identity) ? system.PeerId.ToString() : system.Identity;

            peer.Passphrase = system.Password;
            peer.Information = new PeerInformation
            {
                Details = new PeerDetails
                {
                    ConventionalPeer = true,
                    PeerClass = PeerConnectionClass.PEER_CONN_CLASS_CONSOLE,
                    Software = SoftwareId(typeof(CliPeer).Assembly.GetName().Version, OsTag()),
                    Identity = identity
                }
            };
            peer.PingTime = 5;

            return peer;
        }

        /*
        ** P25
        */

        /// <inheritdoc/>
        protected override bool P25DataValidate(uint peerId, uint srcId, uint dstId, CallType callType, P25DUID duid, FrameType frameType, uint streamId, byte[] message) => true;

        /// <inheritdoc/>
        protected override void P25DataPreprocess(object sender, P25DataReceivedEvent e) { }

        /// <inheritdoc/>
        protected override void P25DataReceived(object sender, P25DataReceivedEvent e)
        {
            try
            {
                if (verbose)
                    Status?.Invoke($"p25 {e.DUID} src {e.SrcId} tg {e.DstId} stream {e.StreamId} ({e.Data.Length} bytes)");

                // control messages (as dvmconsole reads them: the LCO is in the network header)
                if (e.DUID == P25DUID.TSDU)
                {
                    if (e.Data.Length > 4)
                        P25Control?.Invoke(e.Data[4], e.SrcId, e.DstId, DecodeTsdu(e.Data));
                    return;
                }
                P25Frame?.Invoke(e);
            }
            catch (Exception ex)
            {
                Status?.Invoke($"error handling P25 frame: {ex.Message}");
            }
        }

        /*
        ** Peer / keys
        */

        /// <inheritdoc/>
        protected override bool PeerIgnored(uint peerId, uint srcId, uint dstId, byte slot, CallType callType, FrameType frameType, DMRDataType dataType, uint streamId) => false;

        /// <inheritdoc/>
        protected override void PeerConnected(object sender, PeerConnectedEvent e)
        {
            Status?.Invoke($"connected to FNE as peer {e.PeerId}");

            // send any key requests made before the login completed
            List<(byte alg, ushort kid)> pending;
            lock (keyLock)
            {
                pending = new List<(byte, ushort)>(pendingKeyRequests);
                pendingKeyRequests.Clear();
            }
            foreach ((byte alg, ushort kid) in pending)
                RequestKey(alg, kid);

            // like the Windows console: refresh aliases after every login (off the network thread, once the login has settled)
            RadioAliasBook aliases = Aliases;
            if (aliases != null && aliases.SyncEnabled)
                _ = Task.Run(async () =>
                {
                    await Task.Delay(500).ConfigureAwait(false);
                    if (Connected)
                        await aliases.SyncAsync(fne).ConfigureAwait(false);
                });
        }

        /// <summary>
        /// Asks the FNE for a traffic key. Requests made before login are queued and sent on connect.
        /// </summary>
        public void RequestKey(byte algId, ushort keyId)
        {
            if (!KeyStore.IsSupported(algId))
            {
                Status?.Invoke($"cannot request a key for unsupported algorithm 0x{algId:X2}");
                return;
            }

            if (!Connected)
            {
                lock (keyLock)
                {
                    if (!pendingKeyRequests.Contains((algId, keyId)))
                        pendingKeyRequests.Add((algId, keyId));
                }
                return;
            }

            if (consoleRid == 0)
            {
                Status?.Invoke($"cannot request key 0x{keyId:X4}: the system has no valid 'rid' in the codeplug (the FNE needs it to answer)");
                return;
            }

            try
            {
                fne.SendMasterKeyRequest(algId, keyId, consoleRid);
                Status?.Invoke($"requested {KeyStore.AlgorithmName(algId)} key 0x{keyId:X4} from the FNE (as RID {consoleRid})");
            }
            catch (Exception ex)
            {
                Status?.Invoke($"key request for 0x{keyId:X4} failed: {ex.Message}");
            }
        }

        /// <inheritdoc/>
        protected override void KeyResponse(object sender, KeyResponseEvent e)
        {
            KeysetItem keyset = e?.KmmKey?.KeysetItem;
            if (keyset?.Keys == null || keyset.Keys.Count == 0)
            {
                Status?.Invoke("FNE sent a key response with no keys (key not in its container, or this peer is not allowed keys)");
                return;
            }

            foreach (KeyItem key in keyset.Keys)
            {
                if (key == null)
                    continue;

                byte[] material = key.GetKey();
                bool stored = keys.Store(keyset.AlgId, key.KeyId, material);
                if (material != null)
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(material);

                Status?.Invoke(stored
                    ? $"received {KeyStore.AlgorithmName(keyset.AlgId)} key 0x{key.KeyId:X4} from the FNE"
                    : $"ignored key 0x{key.KeyId:X4} with unsupported algorithm {KeyStore.AlgorithmName(keyset.AlgId)}");
            }
        }

        /*
        ** Transmit (IP25TrafficSink)
        */

        /// <inheritdoc/>
        public byte[] CreateP25Header(P25DUID duid, RemoteCallData callData, CryptoParams cryptoParams)
        {
            byte[] frame = new byte[P25FrameBuilder.FrameSize];
            CreateP25MessageHdr((byte)duid, callData, ref frame, cryptoParams);
            return frame;
        }

        /// <summary>
        /// Decodes the TSBK from a network TSDU frame (header, then the interleaved, trellis-coded TSDU, as SendP25TSBK
        /// builds it). Returns the 12 TSBK octets, or null if the frame is short or fails the CRC.
        /// </summary>
        public static byte[] DecodeTsdu(byte[] frame)
        {
            const int offset = 24;
            if (frame == null || frame.Length < offset + P25Defines.P25_TSDU_FRAME_LENGTH_BYTES)
                return null;
            try
            {
                byte[] raw = new byte[P25Defines.P25_TSDU_FRAME_LENGTH_BYTES];
                Buffer.BlockCopy(frame, offset, raw, 0, raw.Length);
                byte[] fec = new byte[P25Defines.P25_TSBK_FEC_LENGTH_BYTES];
                P25Interleaver.Decode(raw, ref fec, 114, 318);
                byte[] tsbk = new byte[P25Defines.P25_TSBK_LENGTH_BYTES];
                if (!new fnecore.EDAC.Trellis().Decode12(fec, ref tsbk))
                    return null;
                return fnecore.EDAC.CRC.CheckCCITT162(tsbk, P25Defines.P25_TSBK_LENGTH_BYTES) ? tsbk : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Builds a P25 call alert (digital page) TSBK from <paramref name="srcId"/> to radio <paramref name="dstId"/>.
        /// </summary>
        public static byte[] BuildCallAlert(uint dstId, uint srcId)
        {
            byte[] tsbk = new byte[P25Defines.P25_TSBK_LENGTH_BYTES];
            new IOSP_CALL_ALRT(dstId, srcId).Encode(ref tsbk);
            return tsbk;
        }

        /// <summary>
        /// Sends a P25 call alert ("Page Subscriber" in the Windows console) to one radio, from the console RID.
        /// </summary>
        public bool SendCallAlert(uint dstId, out string error)
        {
            error = null;
            if (!Connected)
                error = "not connected to the FNE yet";
            else if (ConsoleRid == 0)
                error = "the system has no valid 'rid' in the codeplug";
            else if (dstId == 0 || dstId > 0xFFFFFF)
                error = "radio ID must be 1-16777215";
            if (error != null)
                return false;

            RemoteCallData callData = new RemoteCallData
            {
                SrcId = ConsoleRid,
                DstId = dstId,
                LCO = P25Defines.TSBK_IOSP_CALL_ALRT
            };
            SendP25TSBK(callData, BuildCallAlert(dstId, ConsoleRid));
            return true;
        }

        /// <summary>
        /// Builds a P25 extended function TSBK (radio check / inhibit / uninhibit) for radio <paramref name="dstId"/>.
        /// </summary>
        public static byte[] BuildExtendedFunction(ExtendedFunction function, uint argument, uint dstId)
        {
            byte[] tsbk = new byte[P25Defines.P25_TSBK_LENGTH_BYTES];
            new IOSP_EXT_FNCT((ushort)function, argument, dstId).Encode(ref tsbk);
            return tsbk;
        }

        /// <summary>
        /// Sends radio check, inhibit or uninhibit to one radio, as the Windows console does: a check carries the console
        /// RID as its argument, inhibit and uninhibit carry the FNE's WUID.
        /// </summary>
        public bool SendExtendedFunction(ExtendedFunction function, uint dstId, out string error)
        {
            error = null;
            if (function != ExtendedFunction.CHECK && function != ExtendedFunction.INHIBIT && function != ExtendedFunction.UNINHIBIT)
                error = $"unsupported function {function}";
            else if (!Connected)
                error = "not connected to the FNE yet";
            else if (ConsoleRid == 0)
                error = "the system has no valid 'rid' in the codeplug";
            else if (dstId == 0 || dstId > 0xFFFFFF)
                error = "radio ID must be 1-16777215";
            if (error != null)
                return false;

            uint argument = function == ExtendedFunction.CHECK ? ConsoleRid : P25Defines.WUID_FNE;
            RemoteCallData callData = new RemoteCallData
            {
                SrcId = ConsoleRid,
                DstId = dstId,
                LCO = P25Defines.TSBK_IOSP_EXT_FNCT
            };
            SendP25TSBK(callData, BuildExtendedFunction(function, argument, dstId));
            return true;
        }

        /// <inheritdoc/>
        public void SendP25Voice(byte[] frame, ushort packetSequence, uint streamId)
        {
            fne.SendMasterTraffic(FneBase.CreateOpcode(Constants.NET_FUNC_PROTOCOL, Constants.NET_PROTOCOL_SUBFUNC_P25),
                                  frame, packetSequence, streamId);
        }

        /// <summary>Control byte flags in a P25 network message (dvmhost's NET_CTRL_*).</summary>
        internal const byte NetCtrlGrantDemand = 0x80, NetCtrlGrantEncrypt = 0x08;

        /// <inheritdoc/>
        public void SendP25Tdu(uint srcId, uint dstId, uint streamId, bool grantDemand, bool encrypted = false)
        {
            // one grant demand to start; the console sends four TDUs to make sure the call end lands
            int count = grantDemand ? 1 : 4;
            for (int i = 0; i < count; i++)
            {
                byte[] payload = BuildTdu(srcId, dstId, grantDemand, encrypted);
                fne.pktSeq(true);
                fne.SendMasterTraffic(FneBase.CreateOpcode(Constants.NET_FUNC_PROTOCOL, Constants.NET_PROTOCOL_SUBFUNC_P25), payload, Constants.RtpCallEndSeq, streamId);
            }
        }

        /// <summary>
        /// A TDU message, as fnecore builds it, plus the grant encrypt flag: a grant demand for an
        /// encrypted call says so, as dvmhost's own tools do. A site whose talkgroup is strapped to
        /// encryption refuses a grant demand without it ("TGID enc. strapping rejection").
        /// </summary>
        internal byte[] BuildTdu(uint srcId, uint dstId, bool grantDemand, bool encrypted)
        {
            RemoteCallData callData = new RemoteCallData { SrcId = srcId, DstId = dstId, LCO = P25Defines.LC_GROUP };
            byte[] payload = new byte[200];
            CreateP25MessageHdr((byte)P25DUID.TDU, callData, ref payload);
            payload[23] = P25_MSG_HDR_SIZE;
            if (grantDemand)
            {
                payload[14] |= NetCtrlGrantDemand;
                if (encrypted)
                    payload[14] |= NetCtrlGrantEncrypt;
            }
            return payload;
        }

        /*
        ** DMR, NXDN and analog
        */

        /// <inheritdoc/>
        protected override bool DMRDataValidate(uint peerId, uint srcId, uint dstId, byte slot, CallType callType, FrameType frameType, DMRDataType dataType, uint streamId, byte[] message) => true;

        /// <inheritdoc/>
        protected override void DMRDataReceived(object sender, DMRDataReceivedEvent e)
        {
            try
            {
                if (verbose)
                    Status?.Invoke($"dmr src {e.SrcId} tg {e.DstId} TS{e.Slot + 1} {e.FrameType} stream {e.StreamId} ({e.Data?.Length ?? 0} bytes)");
                DmrFrame?.Invoke(e);
            }
            catch (Exception ex)
            {
                Status?.Invoke($"error handling DMR frame: {ex.Message}");
            }
        }

        /// <inheritdoc/>
        protected override bool NXDNDataValidate(uint peerId, uint srcId, uint dstId, CallType callType, NXDNMessageType messageType, FrameType frameType, uint streamId, byte[] message) => true;

        /// <inheritdoc/>
        protected override void NXDNDataReceived(object sender, NXDNDataReceivedEvent e)
        {
            try
            {
                if (verbose)
                    Status?.Invoke($"nxdn src {e.SrcId} tg {e.DstId} {e.MessageType} stream {e.StreamId} ({e.Data?.Length ?? 0} bytes)");
                NxdnFrame?.Invoke(e);
            }
            catch (Exception ex)
            {
                Status?.Invoke($"error handling NXDN frame: {ex.Message}");
            }
        }

        /// <inheritdoc/>
        protected override void AnalogDataReceived(object sender, AnalogDataReceivedEvent e)
        {
            try
            {
                if (verbose)
                    Status?.Invoke($"analog src {e.SrcId} tg {e.DstId} {e.AudioFrameType} stream {e.StreamId} ({e.Data?.Length ?? 0} bytes)");
                AnalogFrame?.Invoke(e);
            }
            catch (Exception ex)
            {
                Status?.Invoke($"error handling analog frame: {ex.Message}");
            }
        }

        /// <summary>Sends one analog packet (fnecore has no helper for it; the Windows console sends it the same way).</summary>
        internal void SendAnalog(byte[] packet, ushort sequence, uint streamId) =>
            fne.SendMasterTraffic(FneBase.CreateOpcode(Constants.NET_FUNC_PROTOCOL, Constants.NET_PROTOCOL_SUBFUNC_ANALOG), packet, sequence, streamId);
    } // public sealed class CliPeer

    /// <summary>
    /// The FNE's address in the codeplug couldn't be used. The message says why and what to check; Host is the
    /// address (kept out of the message, so a debug log doesn't record it).
    /// </summary>
    public sealed class FneAddressException : ArgumentException
    {
        public string Host { get; }

        public FneAddressException(string host, string message) : base(message) => Host = host;
    }
}
