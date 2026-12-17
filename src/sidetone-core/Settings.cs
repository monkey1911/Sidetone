// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone - an IP dispatch console for DVMProject FNE networks.
*
* Remembered TUI settings, kept per system in a small JSON file
* (~/.config/sidetone/settings.json, or $XDG_CONFIG_HOME/sidetone/settings.json).
* Settings from before the rename (~/.config/dvmcli) are copied over the first time.
* Holds no passwords or key material.
*/

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sidetone.Core
{
    /// <summary>
    /// Settings for one channel card.
    /// </summary>
    public sealed class ChannelSettings
    {
        public bool Listening { get; set; }
        public bool Muted { get; set; }
        public double Gain { get; set; } = 1.0;
        /// <summary>On a channel whose encryption is selectable: transmit in the clear.</summary>
        public bool TxClear { get; set; }
        /// <summary>Calls on this channel are recorded to disk.</summary>
        public bool Record { get; set; }
        /// <summary>This channel's own audio output (a device name), or null to follow its tab.</summary>
        public string Output { get; set; }
    }

    /// <summary>
    /// Settings for one system.
    /// </summary>
    public sealed class SystemSettings
    {
        /// <summary>Per channel, keyed by "zone/name/tg".</summary>
        public Dictionary<string, ChannelSettings> Channels { get; set; } = new Dictionary<string, ChannelSettings>();
        public string Focused { get; set; }
        /// <summary>The focused channel's system, when the console has several (null for the primary's own).</summary>
        public string FocusedSystem { get; set; }
        /// <summary>Turned off in Settings: not connected when the codeplug opens (the codeplug's other systems are).</summary>
        public bool? Off { get; set; }
        /// <summary>Audio outputs for tabs (zone name to device name). Null for none.</summary>
        public Dictionary<string, string> ZoneOutputs { get; set; }
        /// <summary>Zones (tabs) hidden in this system: their channels are switched off. Null for none.</summary>
        public List<string> HiddenZones { get; set; }
        /// <summary>Web stream volumes (stream name to gain, 1 is as sent). Null for none.</summary>
        public Dictionary<string, double> StreamVolumes { get; set; }
        public bool GlobalMute { get; set; }
        public string PageA { get; set; } = string.Empty;
        public string PageB { get; set; } = string.Empty;
        public string PageRid { get; set; } = string.Empty;
        /// <summary>The time announcement for this system (its words, clock, zone and schedule). Null until it's set up.</summary>
        public TimeAnnouncementSettings TimeAnnouncement { get; set; }
    }

    /// <summary>
    /// A spoken time announcement: the words before and after the time, its clock and zone, and when it plays by itself.
    /// </summary>
    public sealed class TimeAnnouncementSettings
    {
        /// <summary>Said before the time.</summary>
        public string Before { get; set; } = "The time is";
        /// <summary>Said after the time (and zone), as a sentence of its own.</summary>
        public string After { get; set; }
        /// <summary>An IANA time zone id like America/Chicago, or null for the computer's own.</summary>
        public string TimeZone { get; set; }
        /// <summary>24-hour time ("fourteen twenty") instead of 12-hour ("two twenty P M").</summary>
        public bool Hour24 { get; set; }
        /// <summary>Say the time zone after the time.</summary>
        public bool SayZone { get; set; } = true;
        /// <summary>What to say for the zone (like "Pacific time"), or null to spell out its abbreviation ("P S T").</summary>
        public string ZoneName { get; set; }
        /// <summary>Plays by itself every this many minutes, on the clock (0 is off).</summary>
        public int EveryMinutes { get; set; }
        /// <summary>The channel it plays on by itself (its name), or null for the focused channel.</summary>
        public string Channel { get; set; }

        public TimeAnnouncementSettings Copy() => (TimeAnnouncementSettings)MemberwiseClone();
    }

    /// <summary>
    /// All remembered settings.
    /// </summary>
    public sealed class AppSettings
    {
        public bool TalkPermitTone { get; set; } = true;
        /// <summary>The graphical console's theme: "light", "dark", or null to follow the desktop.</summary>
        public string Theme { get; set; }
        /// <summary>Audio output chosen in the graphical console's Settings (the sound system's device name), or null for the system default.</summary>
        public string AudioOutput { get; set; }
        /// <summary>Microphone chosen in Settings (the sound system's device name), or null for the system default.</summary>
        public string AudioInput { get; set; }
        /// <summary>PTT device chosen in Settings (its name), or null for none.</summary>
        public string PttDeviceName { get; set; }
        /// <summary>PTT button on that device (like BTN_THUMB), or null to choose automatically.</summary>
        public string PttButton { get; set; }
        /// <summary>Mute button on that device, "none", or null to choose automatically.</summary>
        public string MuteButton { get; set; }
        /// <summary>Android: the hardware key used as PTT (its key code, or minus its scan code when Android has no key code for it), or null for none.</summary>
        public int? HardwarePttKey { get; set; }
        /// <summary>Android: that key's name, as Android gives it (like KEYCODE_VOLUME_DOWN).</summary>
        public string HardwarePttKeyName { get; set; }
        /// <summary>Android: keep the screen on while a console is open (null: off).</summary>
        public bool? KeepScreenOn { get; set; }
        /// <summary>Android: wake the screen when a call comes in while it's off (null: on).</summary>
        public bool? WakeOnCall { get; set; }
        /// <summary>
        /// Android: take PTT from key broadcasts (the device's PTT key service, Sonim's and Zebra's, and key programmers),
        /// which work with the screen off; any app can send them, so they're taken only when this is true (null: off).
        /// </summary>
        public bool? PttFromBroadcasts { get; set; }
        /// <summary>Android: the "PTT key detected" prompt was answered Not now, or the setting was turned off again: don't ask (null: ask).</summary>
        public bool? PttPromptDismissed { get; set; }
        /// <summary>Microphone processing stages; null means the default (on for all but the noise gate).</summary>
        public bool? MicLowCut { get; set; }
        public bool? MicAutoLevel { get; set; }
        public bool? MicNoiseGate { get; set; }
        public bool? MicLimiter { get; set; }
        /// <summary>Even out the level of received audio between talkers.</summary>
        public bool RxAutoLevel { get; set; }
        /// <summary>Folder for talkgroup recordings, or null for the default (~/.local/share/sidetone/recordings).</summary>
        public string RecordingsFolder { get; set; }
        /// <summary>Announcement WAV files (full paths), in the order they were added.</summary>
        public List<string> Announcements { get; set; }
        /// <summary>Announcements' level in dB, compared with the microphone's (0, or null, is the same; -3 is quieter).</summary>
        public int? AnnouncementLevelDb { get; set; }
        /// <summary>Spoken announcements: texts said by the text-to-speech engine, in the order they were added.</summary>
        public List<string> SpokenAnnouncements { get; set; }
        /// <summary>Text-to-speech engine: "piper", "espeak-ng", or null to choose automatically.</summary>
        public string SpeechEngine { get; set; }
        /// <summary>Its voice: a Piper model (.onnx path) or an espeak-ng voice name; null for the first found or en-us.</summary>
        public string SpeechVoice { get; set; }
        /// <summary>Speaking speed (0.9 is 10% slower than the voice's own pace); null is the voice's own.</summary>
        public double? SpeechRate { get; set; }
        /// <summary>Keep the call history (Recent calls and instant recall) between runs; null means yes.</summary>
        public bool? KeepHistory { get; set; }
        /// <summary>Keep secure calls' (decrypted) voice in that history too.</summary>
        public bool HistoryKeepSecure { get; set; }
        /// <summary>Recording file format: "wav", or null for Opus (.opus).</summary>
        public string RecordingFormat { get; set; }
        /// <summary>Recordings older than this many days are deleted; null keeps them.</summary>
        public int? RecordingKeepDays { get; set; }
        /// <summary>Show a desktop notification when the console is paged (null means yes).</summary>
        public bool? Notifications { get; set; }
        /// <summary>Play a chime when a system connects or drops (null means yes).</summary>
        public bool? ConnectionChimes { get; set; }
        /// <summary>The connection chimes' level in dB (0, or null, is the original level; one of DispatchConsole.ChimeLevels).</summary>
        public int? ChimeLevelDb { get; set; }
        /// <summary>Seconds between channel marker beeps (5 to 600); null is a minute.</summary>
        public int? MarkerSeconds { get; set; }
        /// <summary>The console's MDC1200 unit ID on analog channels (1 to 4 hex digits), or null for none: no PTT ID, no call alerts.</summary>
        public string MdcId { get; set; }
        /// <summary>When the MDC1200 PTT ID is sent: "start", "end" or "both"; null is at the start.</summary>
        public string MdcPttId { get; set; }
        /// <summary>The operator's tone presets (both consoles).</summary>
        public List<TonePreset> TonePresets { get; set; }
        /// <summary>The operator's DTMF presets (both consoles).</summary>
        public List<DtmfPreset> DtmfPresets { get; set; }
        /// <summary>Recent calls and the log are folded down to one line (both consoles).</summary>
        public bool? BottomCollapsed { get; set; }
        /// <summary>Display scale for the graphical console (1.0 = 100%), or null to work it out.</summary>
        public double? UiScale { get; set; }
        /// <summary>Local key file (.ekc) chosen in Settings, or null to use the codeplug's, if it names one.</summary>
        public string KeyFile { get; set; }
        /// <summary>An external vocoder library (the operator's own; see ExternalAmbe), or null for the built-in vocoder.</summary>
        public string AmbeLibrary { get; set; }
        /// <summary>Transmit time limit in seconds, or null for the default.</summary>
        public int? TxLimitSeconds { get; set; }
        /// <summary>Space starts and stops transmit instead of hold-to-talk.</summary>
        public bool SpaceToggle { get; set; }
        /// <summary>The codeplug the graphical console opened last.</summary>
        public string LastCodeplug { get; set; }
        /// <summary>The system the graphical console used last.</summary>
        public string LastSystem { get; set; }
        /// <summary>The console was taken offline (Go offline): start offline too, until Go online. Null: online.</summary>
        public bool? Offline { get; set; }
        public Dictionary<string, SystemSettings> Systems { get; set; } = new Dictionary<string, SystemSettings>(StringComparer.OrdinalIgnoreCase);


        /// <summary>Settings folder name under the config folder.</summary>
        public const string FolderName = "sidetone";
        /// <summary>The folder name from before the project was renamed.</summary>
        public const string LegacyFolderName = "dvmcli";

        private static bool legacyChecked;

        /// <summary>The default settings file.</summary>
        public static string DefaultPath
        {
            get
            {
                string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                if (string.IsNullOrWhiteSpace(config))
                    config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
                if (!legacyChecked)
                {
                    legacyChecked = true;
                    AdoptLegacyFolder(config);
                }
                return Path.Combine(config, FolderName, "settings.json");
            }
        }

        /// <summary>
        /// Copies the settings folder from before the rename (settings and the alias cache) to the new
        /// name, once: only when the new folder doesn't exist yet. The old folder is left alone, so an
        /// older version still finds its settings. Returns true when something was copied.
        /// </summary>
        public static bool AdoptLegacyFolder(string configRoot)
        {
            try
            {
                string from = Path.Combine(configRoot, LegacyFolderName), to = Path.Combine(configRoot, FolderName);
                if (!Directory.Exists(from) || Directory.Exists(to))
                    return false;
                CopyFolder(from, to, 0);
                return true;
            }
            catch (Exception)
            {
                return false;   // settings are a convenience; starting fresh is fine
            }
        }

        private static void CopyFolder(string from, string to, int depth)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: false);
            if (depth >= 4)
                return;
            foreach (string dir in Directory.GetDirectories(from))
                CopyFolder(dir, Path.Combine(to, Path.GetFileName(dir)), depth + 1);
        }

        /// <summary>
        /// Loads settings; a missing or unreadable file gives defaults (and <paramref name="error"/> says why, if unreadable).
        /// </summary>
        public static AppSettings Load(string path, out string error)
        {
            error = null;
            try
            {
                if (path == null || !File.Exists(path))
                    return new AppSettings();
                AppSettings s = JsonSerializer.Deserialize(File.ReadAllText(path), SettingsJson.Default.AppSettings) ?? new AppSettings();
                s.Systems = new Dictionary<string, SystemSettings>(s.Systems ?? new(), StringComparer.OrdinalIgnoreCase);
                return s;
            }
            catch (Exception ex)
            {
                // kept, since the next save writes over it: a typo in a hand edit, or a newer version's file
                string kept = path + ".bad";
                try { File.Copy(path, kept, overwrite: true); }
                catch (Exception copyEx) when (copyEx is IOException || copyEx is UnauthorizedAccessException) { kept = null; }
                error = $"settings file {path} unreadable, using defaults ({ex.Message})" + (kept != null ? $"; the file was kept as {kept}" : string.Empty);
                DebugLog.Write("settings", error);
                return new AppSettings();
            }
        }

        /// <summary>
        /// Saves settings (written to a temporary file, then renamed, so a crash can't leave half a file).
        /// </summary>
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, SettingsJson.Default.AppSettings));
            File.Move(tmp, path, overwrite: true);
        }

        /// <summary>The settings for a system (created if new).</summary>
        public SystemSettings For(string systemName)
        {
            if (!Systems.TryGetValue(systemName ?? string.Empty, out SystemSettings s))
                Systems[systemName ?? string.Empty] = s = new SystemSettings();
            return s;
        }
    } // public sealed class AppSettings

    /// <summary>
    /// The settings file's JSON, generated at build time (indented, nulls left out): reflection-based JSON doesn't
    /// work in the NativeAOT build (libsidetone, the ATAK plugin's core).
    /// </summary>
    [JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(AppSettings))]
    internal partial class SettingsJson : JsonSerializerContext { }
}
