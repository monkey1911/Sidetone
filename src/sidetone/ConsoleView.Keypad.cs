// SPDX-License-Identifier: AGPL-3.0-only
/**
* Sidetone - an IP dispatch console for DVMProject FNE networks. Graphical front end.
*
* The keypad view, for phones without a touchscreen (a flip phone such as the Sonim XP3plus: 240x320, keypad only).
* It covers the whole console and works like a portable radio: one channel on screen, PTT on the phone's PTT key
* (the usual Android paths), up/down and the digits change channel, the soft keys change tab and open the Menu, OK
* listens, left/right set the volume, * mutes the channel and # mutes all. With the lid closed, the two outside
* buttons step the channel. The Menu is a list moved with up/down and picked with OK; with no codeplug open it holds
* the welcome view's actions. Desktops get it with --keypad (F1/F2/F3 are the soft keys, [ and ] the outside buttons).
*/

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Sidetone.Gui
{
    /// <summary>A key of a keypad phone, as the keypad view takes it.</summary>
    public enum KeypadKey
    {
        Up, Down, Left, Right, Ok, Back, SoftLeft, SoftCentre, SoftRight, Star, Pound, OutsideLeft, OutsideRight,
        Digit0, Digit1, Digit2, Digit3, Digit4, Digit5, Digit6, Digit7, Digit8, Digit9
    }

    public sealed partial class ConsoleView
    {
        private Grid keypadRoot;
        private readonly TextBlock kpSystem = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock kpTab = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 110, Margin = new Thickness(8, 0, 0, 0) };
        private readonly TextBlock kpChannel = new TextBlock { FontSize = 20, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
        private readonly TextBlock kpTg = new TextBlock { FontSize = 14 };
        private readonly TextBlock kpStatus = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
        private readonly TextBlock kpVolume = new TextBlock { FontSize = 13 };
        private readonly Border kpStatusPill = new Border { Padding = new Thickness(6, 2), CornerRadius = new CornerRadius(Ui.CornerRadius), HorizontalAlignment = HorizontalAlignment.Left };
        private readonly StackPanel kpBody = new StackPanel { Spacing = 4, Margin = new Thickness(10, 8) };
        private readonly Border kpBar = new Border { Padding = new Thickness(10, 5) };
        private readonly TextBlock kpBarText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 3 };
        private readonly TextBlock[] kpSoft = { new TextBlock(), new TextBlock(), new TextBlock() };
        private readonly Grid kpSoftRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        private readonly StackPanel kpMenuRows = new StackPanel();
        private ScrollViewer kpMenuScroll;
        private Border kpHeader;

        private bool kpLearning;
        private bool kpMenuOpen, kpMenuForConsole;
        private int kpMenuIndex;
        private readonly List<(string Label, Func<bool> Run)> kpMenu = new List<(string, Func<bool>)>();

        /// <summary>The keypad view is in use: no touchscreen, or --keypad.</summary>
        internal bool Keypad => opt.Keypad || GuiPlatform.Current?.KeypadOnly == true;

        /// <summary>What the keypad view shows (self-check hooks): the channel line, the bar, the soft keys' labels, the Menu's rows (null when closed) and the row picked.</summary>
        internal string KeypadChannelText => kpChannel.Text;
        internal string KeypadBarText => kpBarText.Text;
        internal string KeypadSoftKeys => string.Join("|", kpSoft.Select(t => t.Text));
        internal IReadOnlyList<string> KeypadMenu => kpMenuOpen ? kpMenu.Select(m => m.Label).ToList() : null;
        internal int KeypadMenuIndex => kpMenuIndex;

        private void BuildKeypad()
        {
            DockPanel top = new DockPanel();
            DockPanel.SetDock(kpTab, Dock.Right);
            top.Children.Add(kpTab);
            top.Children.Add(kpSystem);
            kpHeader = new Border { Child = top, Padding = new Thickness(10, 5), BorderThickness = new Thickness(0, 0, 0, 1) };

            kpStatusPill.Child = kpStatus;
            kpBody.Children.Add(kpChannel);
            kpBody.Children.Add(kpTg);
            kpBody.Children.Add(kpStatusPill);
            kpBody.Children.Add(kpVolume);
            kpMenuScroll = new ScrollViewer { Content = kpMenuRows, IsVisible = false };

            kpBar.Child = kpBarText;
            for (int i = 0; i < kpSoft.Length; i++)
            {
                kpSoft[i].FontSize = 13;
                kpSoft[i].FontWeight = FontWeight.SemiBold;
                kpSoft[i].HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : i == 1 ? HorizontalAlignment.Center : HorizontalAlignment.Right;
                kpSoft[i].Margin = new Thickness(8, 4);
                Grid.SetColumn(kpSoft[i], i);
                kpSoftRow.Children.Add(kpSoft[i]);
            }

            keypadRoot = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), IsVisible = false };
            Grid.SetRow(kpHeader, 0);
            Grid.SetRow(kpBody, 1);
            Grid.SetRow(kpMenuScroll, 1);
            Grid.SetRow(kpBar, 2);
            Grid.SetRow(kpSoftRow, 3);
            keypadRoot.Children.Add(kpHeader);
            keypadRoot.Children.Add(kpBody);
            keypadRoot.Children.Add(kpMenuScroll);
            keypadRoot.Children.Add(kpBar);
            keypadRoot.Children.Add(kpSoftRow);
            Grid.SetRowSpan(keypadRoot, 2);
            root.Children.Add(keypadRoot);      // over everything else, which carries on underneath
        }

        /// <summary>The desktop's keys for the keypad view (--keypad), or null for a key it doesn't take.</summary>
        internal static KeypadKey? KeypadKeyFor(KeyEventArgs e) => e.Key switch
        {
            Key.Up => KeypadKey.Up,
            Key.Down => KeypadKey.Down,
            Key.Left => KeypadKey.Left,
            Key.Right => KeypadKey.Right,
            Key.Enter => KeypadKey.Ok,
            Key.Escape => KeypadKey.Back,
            Key.F1 => KeypadKey.SoftLeft,
            Key.F2 => KeypadKey.SoftCentre,
            Key.F3 => KeypadKey.SoftRight,
            Key.OemOpenBrackets => KeypadKey.OutsideLeft,
            Key.OemCloseBrackets => KeypadKey.OutsideRight,
            Key.Multiply => KeypadKey.Star,
            >= Key.D0 and <= Key.D9 when e.KeySymbol == "*" => KeypadKey.Star,
            >= Key.D0 and <= Key.D9 when e.KeySymbol == "#" => KeypadKey.Pound,
            >= Key.D0 and <= Key.D9 => KeypadKey.Digit0 + (e.Key - Key.D0),
            >= Key.NumPad0 and <= Key.NumPad9 => KeypadKey.Digit0 + (e.Key - Key.NumPad0),
            _ => e.KeySymbol == "*" ? KeypadKey.Star : e.KeySymbol == "#" ? KeypadKey.Pound : null
        };

        /// <summary>
        /// Android's keys for the keypad view, by the name KeyEvent.keyCodeToString gives them (Sonim's own soft keys and
        /// outside buttons aren't in Android's list of key codes), or null for a key it doesn't take. The XP3plus's soft
        /// keys are MENU, MULTIFUNC_CENTER and MULTIFUNC_RIGHT, its outside buttons ELSK and ERSK (its key layout files).
        /// </summary>
        public static KeypadKey? KeypadKeyFor(string androidName) => androidName switch
        {
            "KEYCODE_DPAD_UP" => KeypadKey.Up,
            "KEYCODE_DPAD_DOWN" => KeypadKey.Down,
            "KEYCODE_DPAD_LEFT" => KeypadKey.Left,
            "KEYCODE_DPAD_RIGHT" => KeypadKey.Right,
            "KEYCODE_ENTER" or "KEYCODE_DPAD_CENTER" => KeypadKey.Ok,
            "KEYCODE_BACK" => KeypadKey.Back,
            "KEYCODE_MENU" or "KEYCODE_SOFT_LEFT" => KeypadKey.SoftLeft,
            "KEYCODE_MULTIFUNC_CENTER" => KeypadKey.SoftCentre,
            "KEYCODE_MULTIFUNC_RIGHT" or "KEYCODE_SOFT_RIGHT" => KeypadKey.SoftRight,
            "KEYCODE_ELSK" => KeypadKey.OutsideLeft,
            "KEYCODE_ERSK" => KeypadKey.OutsideRight,
            "KEYCODE_STAR" => KeypadKey.Star,
            "KEYCODE_POUND" => KeypadKey.Pound,
            { Length: 9 } when androidName.StartsWith("KEYCODE_", StringComparison.Ordinal) && androidName[8] is >= '0' and <= '9'
                => KeypadKey.Digit0 + (androidName[8] - '0'),
            _ => null
        };

        /// <summary>
        /// A key pressed in the keypad view (UI thread). True when it was used; false lets it do what it usually does
        /// (Back with nothing to go back from leaves the app, as on any phone).
        /// </summary>
        public bool KeypadPress(KeypadKey k)
        {
            if (!Keypad)
                return false;
            bool used = KeypadAct(k);
            RefreshNow();
            return used;
        }

        private bool KeypadAct(KeypadKey k)
        {
            DispatchConsole c = console;

            // the PTT key prompt: the soft keys answer it
            if (c != null && KeypadPromptOn)
            {
                if (k == KeypadKey.SoftLeft) { AnswerPttPrompt(true); return true; }
                if (k == KeypadKey.SoftRight) { AnswerPttPrompt(false); return true; }
                if (k == KeypadKey.Back) { ClearPttPrompt(); return true; }
            }

            // the Menu (always open while there's no console: it's the welcome view's actions)
            if (kpMenuOpen || c == null)
            {
                if (!kpMenuOpen)
                    OpenKeypadMenu();
                switch (k)
                {
                    case KeypadKey.Up: MoveKeypadMenu(-1); return true;
                    case KeypadKey.Down: MoveKeypadMenu(1); return true;
                    case KeypadKey.Ok:
                        if (kpMenuIndex < kpMenu.Count)
                        {
                            bool keepOpen = kpMenu[kpMenuIndex].Run();
                            if (keepOpen || console == null)
                                OpenKeypadMenu(kpMenuIndex);     // its labels follow what was changed
                            else
                                kpMenuOpen = false;
                        }
                        return true;
                    case KeypadKey.SoftCentre:
                    case KeypadKey.Back:
                        if (console == null)
                            return k == KeypadKey.SoftCentre;     // nothing to go back to: Back leaves the app
                        kpMenuOpen = false;
                        return true;
                    default:
                        return true;        // nothing else does anything while the Menu is open
                }
            }

            ConsoleChannel focus = c.Channels[c.FocusIndex];
            switch (k)
            {
                case KeypadKey.Up: case KeypadKey.OutsideLeft: StepChannel(c, -1); break;
                case KeypadKey.Down: case KeypadKey.OutsideRight: StepChannel(c, 1); break;
                case KeypadKey.SoftLeft: c.NextZone(-1); break;
                case KeypadKey.SoftRight: c.NextZone(1); break;
                case KeypadKey.SoftCentre: OpenKeypadMenu(); break;
                case KeypadKey.Ok: c.ToggleSelect(focus); break;
                case KeypadKey.Left: c.Quieter(focus); break;
                case KeypadKey.Right: c.Louder(focus); break;
                case KeypadKey.Star: c.ToggleMute(focus); break;
                case KeypadKey.Pound: c.ToggleGlobalMute(); break;
                case KeypadKey.Back:
                    if (c.ActiveTone != null)
                        c.CancelTones();
                    else if (c.Transmitting)
                        c.StopTx(null);
                    else
                        return false;
                    break;
                default:
                    if (k >= KeypadKey.Digit0 && k <= KeypadKey.Digit9)
                    {
                        int n = k == KeypadKey.Digit0 ? 10 : k - KeypadKey.Digit0;     // 0 is the tenth, as on a radio
                        IReadOnlyList<ConsoleChannel> onTab = c.CurrentZone.Channels;
                        if (n <= onTab.Count)
                            FocusChannel(c, onTab[n - 1]);
                    }
                    break;
            }
            return true;
        }

        /// <summary>The next or previous channel on the tab, round from the last to the first, like a radio's knob.</summary>
        private static void StepChannel(DispatchConsole c, int delta)
        {
            IReadOnlyList<ConsoleChannel> onTab = c.CurrentZone.Channels;
            if (onTab.Count == 0)
                return;
            int at = 0;
            for (int i = 0; i < onTab.Count; i++)
                if (onTab[i] == c.Channels[c.FocusIndex])
                    at = i;
            FocusChannel(c, onTab[((at + delta) % onTab.Count + onTab.Count) % onTab.Count]);
        }

        private static void FocusChannel(DispatchConsole c, ConsoleChannel ch)
        {
            for (int i = 0; i < c.Channels.Count; i++)
                if (c.Channels[i] == ch)
                    c.SetFocus(i);
        }

        private bool KeypadPromptOn => pttDetected != null && appSettings.PttFromBroadcasts != true && appSettings.PttPromptDismissed != true;

        /*
        ** The Menu
        */

        /// <summary>Opens (or rebuilds) the Menu: the console's actions, or the welcome view's with no codeplug open.</summary>
        private void OpenKeypadMenu(int index = 0)
        {
            kpMenu.Clear();
            DispatchConsole c = console;
            if (c == null)
            {
                if (offlinePath != null)
                    kpMenu.Add(("Connect to FNE", () => { GoOnline(); return false; }));
                else if (appSettings.LastCodeplug != null)
                {
                    kpMenu.Add(($"Open {Path.GetFileName(appSettings.LastCodeplug)}", () => { OpenCodeplug(appSettings.LastCodeplug, null); ApplyTheme(); return false; }));
                    kpMenu.Add(("Work offline", () => { WorkOffline(); return true; }));
                }
                kpMenu.Add((offlinePath != null ? "Open another codeplug…" : "Open codeplug…", () => { _ = PickCodeplug(); return true; }));
                if (offlinePath == null)
                    kpMenu.Add(("Try the demo", () => { StartDemo(); return false; }));
                kpMenu.Add(("Save debug logs…", () => { _ = SaveDebugLogsFromWelcome(); return true; }));
            }
            else
            {
                ConsoleChannel focus = c.Channels[c.FocusIndex];
                for (int n = 1; n <= 6; n++)
                {
                    int number = n;
                    kpMenu.Add(($"Alert tone {n}", () => { c.SendAlert(number); return false; }));
                }
                kpMenu.Add((c.MarkerOn ? "Channel marker: on" : "Channel marker: off", () => { c.ToggleMarker(); return true; }));
                kpMenu.Add((c.TalkPermit ? "Talk permit tone: on" : "Talk permit tone: off", () => { c.ToggleTalkPermit(); return true; }));
                if (focus.Encrypted && !c.HasKey(focus))
                    kpMenu.Add(($"Request key {focus.KeyId:X4}", () => { c.RequestKey(focus); return false; }));
                if (focus.Encrypted && focus.Selectable)
                    kpMenu.Add((focus.TxSecure ? "Transmit: encrypted" : "Transmit: CLEAR", () => { c.ToggleTxSecure(focus); return true; }));
                kpMenu.Add((c.MicMuted ? "Microphone: MUTED" : "Microphone: on", () => { c.ToggleMicMute(); return true; }));
                kpMenu.Add((c.MicMonitor ? "Mic check: on" : "Mic check: off", () => { c.ToggleMicMonitor(); return true; }));
                bool device = appSettings.PttFromBroadcasts == true, wake = appSettings.WakeOnCall != false, screen = appSettings.KeepScreenOn == true;
                if (GuiPlatform.Current != null)
                    kpMenu.Add((kpLearning ? "PTT key: press it now…" : $"PTT key: {(appSettings.HardwarePttKey is int key ? SettingsOverlay.KeyLabel(appSettings.HardwarePttKeyName, key) : "none")}", () => { LearnKeypadPttKey(); return true; }));
                kpMenu.Add(($"Device PTT key: {(device ? "on" : "off")}", () => { ApplyDeviceSetting(s => s.PttFromBroadcasts = device ? null : true); return true; }));
                kpMenu.Add(($"Wake on call: {(wake ? "on" : "off")}", () => { ApplyDeviceSetting(s => s.WakeOnCall = wake ? false : null); return true; }));
                kpMenu.Add(($"Keep screen on: {(screen ? "on" : "off")}", () => { ApplyDeviceSetting(s => s.KeepScreenOn = screen ? null : true); return true; }));
                kpMenu.Add(("Open codeplug…", () => { _ = PickCodeplug(); return false; }));
                kpMenu.Add((demoFromWelcome ? "Leave demo" : "Go offline", () => { GoOffline(); return true; }));
            }
            kpMenuIndex = Math.Clamp(index, 0, Math.Max(0, kpMenu.Count - 1));
            kpMenuOpen = true;
            kpMenuForConsole = c != null;
        }

        /// <summary>The next key pressed becomes PTT (a phone whose own PTT key is kept for its maker's PTT app: Sonim's SOS key works).</summary>
        private void LearnKeypadPttKey()
        {
            kpLearning = true;
            GuiPlatform.Current.LearnPttKey((code, name) =>
            {
                kpLearning = false;
                ApplyDeviceSetting(s => { s.HardwarePttKey = code; s.HardwarePttKeyName = name; });
                if (kpMenuOpen && console != null)
                    OpenKeypadMenu(kpMenuIndex);
                RefreshNow();
            });
        }

        private void ApplyDeviceSetting(Action<AppSettings> change)
        {
            ChangeSettings(change);
            GuiPlatform.Current?.Apply(appSettings, offline ? null : console);
        }

        private void MoveKeypadMenu(int delta)
        {
            if (kpMenu.Count > 0)
                kpMenuIndex = (kpMenuIndex + delta + kpMenu.Count) % kpMenu.Count;
        }

        /*
        ** Drawing
        */

        private void RefreshKeypad()
        {
            if (keypadRoot == null)
                return;
            bool on = Keypad;
            keypadRoot.IsVisible = on;
            if (!on)
                return;
            Palette p = palette;
            DispatchConsole c = console;
            if (kpMenuOpen && kpMenuForConsole != (c != null))
            {
                kpMenuOpen = false;     // a codeplug opened (the file picker finishes later) or the console closed: that Menu is out of date
                kpMenuIndex = 0;
            }
            if (c == null)
                OpenKeypadMenu(kpMenuIndex);    // the welcome Menu follows what changed (a codeplug remembered, gone offline), keeping its row

            keypadRoot.Background = p.Window;
            kpHeader.Background = p.Panel;
            kpHeader.BorderBrush = p.Edge;
            kpSoftRow.Background = p.Panel;
            foreach (TextBlock t in kpSoft)
                t.Foreground = p.Text;
            kpChannel.Foreground = p.Text;
            kpTg.Foreground = p.Dim;
            kpVolume.Foreground = p.Dim;

            // the top line: the system and its connection, then the tab
            if (c == null)
            {
                kpSystem.Text = offlinePath != null ? $"○ {offlineSystem ?? Path.GetFileNameWithoutExtension(offlinePath)} (offline)" : "Sidetone";
                kpSystem.Foreground = p.Dim;
                kpTab.Text = string.Empty;
            }
            else
            {
                (LinkState link, _) = ConnectionStatus(offline, c.ConnectedCount, c.Links.Count);
                string name = c.MultiSystem ? $"{c.ConnectedCount}/{c.Links.Count} systems" : c.SystemConfig.Name;
                kpSystem.Text = offline ? $"● {name} (demo)" : $"{(link == LinkState.Up ? "●" : "○")} {name}";
                kpSystem.Foreground = offline ? p.Dim : link == LinkState.Up ? p.Rx : link == LinkState.Part ? p.Warn : p.Tx;
                kpTab.Text = c.CurrentZone.Name;
                kpTab.Foreground = p.Dim;
            }

            // the Menu, or the channel
            kpMenuScroll.IsVisible = kpMenuOpen;
            kpBody.IsVisible = !kpMenuOpen;
            if (kpMenuOpen)
                RefreshKeypadMenu(p);
            else
                RefreshKeypadChannel(c, p);

            // the bar: what PTT would do, or why it can't; red while sending
            ToneJob tone = c?.ActiveTone;
            bool tx = c?.Transmitting == true || tone != null;
            string refused = c?.RecentRefusal;
            kpBar.Background = tx || refused != null ? p.Tx : p.Panel;
            kpBarText.Foreground = tx || refused != null ? p.OnStrong : p.Dim;
            if (c == null)
                kpBarText.Text = !string.IsNullOrEmpty(welcomeError.Text) ? welcomeError.Text : !string.IsNullOrEmpty(saveLogsResult.Text) ? saveLogsResult.Text
                               : offlinePath != null ? "Offline: nothing is received or sent." : "Copy your codeplug (.yml) to Downloads, then Open codeplug.";
            else if (KeypadPromptOn)
                kpBarText.Text = $"{(pttDetected.Length > 0 ? pttDetected + " " : string.Empty)}PTT key detected. Allow it to key Sidetone? Other apps could too.";
            else if (refused != null)
                kpBarText.Text = $"PTT DENIED: {refused}";
            else if (tone != null)
                kpBarText.Text = $"SENDING {tone.Plan.Name.ToUpperInvariant()}";
            else if (tx && c.Transmitter is IVoiceTransmitter t)
                kpBarText.Text = $"● TX {DateTime.UtcNow - t.StartedAt:mm\\:ss}   {(t.Encrypted ? KeyStore.AlgorithmName(t.AlgorithmId) : "clear")}{(c.MicMuted ? "   MIC MUTED" : string.Empty)}";
            else if (offline)
                kpBarText.Text = "DEMO: PTT doesn't transmit";
            else
            {
                (LinkState link, _) = ConnectionStatus(offline, c.ConnectedCount, c.Links.Count);
                ConsoleChannel focus = c.Channels[c.FocusIndex];
                kpBarText.Text = link == LinkState.Down ? "NOT CONNECTED, reconnecting…" : link == LinkState.Part ? $"{c.ConnectedCount} of {c.Links.Count} systems connected"
                               : focus.NoTx || !focus.IsVoice ? "PTT: no transmit on this channel" : $"PTT: {focus.TxDescription}";
                if (link != LinkState.Up)
                    kpBarText.Foreground = link == LinkState.Part ? p.Warn : p.Tx;
            }

            // the soft keys' labels, over the phone's own soft-key strip
            if (c != null && KeypadPromptOn)
                SetSoftKeys("Allow", string.Empty, "Not now");
            else if (kpMenuOpen)
                SetSoftKeys(string.Empty, c == null ? string.Empty : "Close", string.Empty);
            else
                SetSoftKeys("◀ Tab", "Menu", "Tab ▶");
        }

        private void SetSoftKeys(string left, string centre, string right)
        {
            kpSoft[0].Text = left;
            kpSoft[1].Text = centre;
            kpSoft[2].Text = right;
        }

        private void RefreshKeypadChannel(DispatchConsole c, Palette p)
        {
            if (c == null)
                return;
            ConsoleChannel ch = c.Channels[c.FocusIndex];
            IReadOnlyList<ConsoleChannel> onTab = c.CurrentZone.Channels;
            int number = 0;
            for (int i = 0; i < onTab.Count; i++)
                if (onTab[i] == ch)
                    number = i + 1;
            kpChannel.Text = $"{number}  {ch.Cfg.Name}";
            string crypt = !ch.IsVoice ? ch.Cfg.Mode : ch.TxConfigError != null ? "TX refused" : ch.Encrypted ? (ch.TxSecure ? KeyStore.AlgorithmName(ch.TxAlg) : "TX CLEAR")
                         : ch.DmrSecure ? "DMR encrypted" : ch.Cfg.RxOnly ? "receive only" : "clear";
            string key = ch.Encrypted && !c.HasKey(ch) ? $" · key {ch.KeyId:X4} missing" : string.Empty;
            kpTg.Text = $"TG {(ch.Tg != 0 ? ch.Tg : ch.Cfg.Tgid)}{(ch.IsDmr ? $" TS{ch.Slot}" : string.Empty)} · {crypt}{key}";
            kpTg.Foreground = key.Length > 0 || ch.TxConfigError != null ? p.Warn : p.Dim;

            ChannelStatus st = c.GetStatus(ch);
            kpStatus.Text = st.Activity == ChannelActivity.Listening ? "LISTENING" : st.Activity == ChannelActivity.Idle ? "not listening" : st.Text;
            (IBrush back, IBrush fore) = st.Activity switch
            {
                ChannelActivity.Transmitting or ChannelActivity.SendingTone => (p.Tx, p.OnStrong),
                ChannelActivity.Receiving => (p.Rx, p.OnStrong),
                ChannelActivity.ReceivingNoKey or ChannelActivity.Busy => (p.Warn, p.OnStrong),
                ChannelActivity.Listening => (p.Accent, p.OnStrong),
                _ => (Brushes.Transparent, p.Dim)
            };
            kpStatusPill.Background = back;
            kpStatus.Foreground = fore;
            kpVolume.Text = $"Vol {ch.Gain * 100:0}%{(ch.Muted ? " · MUTED" : string.Empty)}{(c.GlobalMute ? " · ALL MUTED" : string.Empty)}";
            kpVolume.Foreground = ch.Muted || c.GlobalMute ? p.Warn : p.Dim;
        }

        private void RefreshKeypadMenu(Palette p)
        {
            while (kpMenuRows.Children.Count < kpMenu.Count)
                kpMenuRows.Children.Add(new Border { Padding = new Thickness(10, 7), Child = new TextBlock { FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis } });
            for (int i = 0; i < kpMenuRows.Children.Count; i++)
            {
                Border row = (Border)kpMenuRows.Children[i];
                row.IsVisible = i < kpMenu.Count;
                if (!row.IsVisible)
                    continue;
                bool picked = i == kpMenuIndex;
                TextBlock label = (TextBlock)row.Child;
                label.Text = kpMenu[i].Label;
                label.Foreground = picked ? p.OnStrong : p.Text;
                row.Background = picked ? p.Accent : Brushes.Transparent;
                if (picked)
                    row.BringIntoView();
            }
        }
    } // public sealed partial class ConsoleView
}
