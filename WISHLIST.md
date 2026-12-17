# Wishlist

What we'd like Sidetone to do, in three parts: what hasn't been started, what is done but has
something left, and what is finished. Nothing here is promised or scheduled. When something is
done it is struck through with the version it came in; an entry moves down a section once nothing
is left in it.

## To be implemented

Roughly in the order that makes sense to do them.

1. **An automated network test.** Run a real dvmfne in CI with two console instances and check login, voice in both directions and encryption (key delivery from the FNE, then an AES call decrypted on the other side). Today every on-air check is done by hand.
   - ~~**Waiting** for dvmhost's `r05a06_dev` to be merged into `master` (expected soon, per the FNE's maintainers), so the test is pinned to what CTRS will run rather than a moving dev branch.~~ Merged on 2026-11-27 as R06A00 (dvmhost `master` eb2f9ae): pin the test's dvmfne to that commit.
   - The CI script writes the FNE's config, talkgroup rules, peer list, RID list, key container and both codeplugs each run, with made-up passwords and a test key; nothing is committed. The RID list must allow both consoles' radio IDs to request keys, or the FNE silently ignores their key requests.
   - An FNE alone would not have caught the missing grant encrypt flag fixed in 0.24.2: the dvmhost site denied that grant, not the FNE. Catching that would need a dvmhost in the test too (not yet checked whether one runs without a modem).

2. **TMS (text messaging) and Location, over MQTT.** Waiting on others: what the FNE side will publish and accept.
   - ~~**SMPP** (2026-11-22, from the FNE's maintainers): the console will talk to a TMS server over SMPP.~~ Dropped on 2026-11-22: SMPP can't do secure authentication. Both TMS and the new **Location** feature will go over **MQTT** instead.
   - **Client: MQTTnet** (MIT, a .NET Foundation project, 5.2 with a net10.0 build, July 2026). MQTT 3.1.1 and 5.0, TLS including client certificates, user name and password, MQTT 5 enhanced authentication (the extensible part, if the FNE side wants more than a password), WebSockets. Plain C#, so the same on Linux, macOS, Windows and Android. Sidetone is only a client; the broker is on the FNE or server side. MQTTnet's own broker can stand in for it in the self-test, as a local HTTP server does for web streams.
   - Still to learn from the FNE's maintainers: the broker's address and how a console logs in (likely new codeplug keys per system: host, port, TLS, user name, password or certificate); the topic layout and message format (JSON?) for messages, delivery receipts and locations; how radio IDs map to topics; whether location is pushed regularly or asked for.
   - What it would likely take, once known: one MQTT connection per system in the core (connecting and reconnecting with the FNE link, `FneLink`); a messages panel in the GUI and TUI, and notifications for incoming messages (Android's, and the desktop ones); for Location, the last known position per radio in the call list and radio box at first, with a map later if wanted. Secrets (passwords, a client certificate's key) are never logged, as for FNE passwords.

3. **Clocks for other time zones** (as the Windows console's toolbar clocks). A few clocks in the header, each with its own label and zone; the TUI's title line could show one.

4. **Export and import settings** (as the Windows console). One file to move settings to another machine: tabs, outputs, announcements, tone presets. Never key-file passwords; codeplugs stay separate.

5. **Even Realities G2 glasses on Android** (requested by a user). A heads-up display and PTT for the Android app, through Even's native Android SDK (`com.evenrealities.devices:even-devices-native-android`, a beta). An Even Hub plugin isn't used: it runs in Even's own app, can only connect to web addresses declared in advance (so it couldn't reach Sidetone on the same phone), and Android may suspend it.
   - **Waiting** for an enterprise licence from Even Realities (the SDK turns away glasses not listed in the licence file) and a pair of G2s to test with.
   - The display (576×288, monochrome green, text only in the native SDK's docs): the current call (`SYSTEM:CHANNEL:RADIOID/ALIAS`), receiving or transmitting, the time limit's countdown, and pages as they arrive.
   - PTT: long press and release on the R1 ring or the temple touchpads, through the same hold-to-talk path as other PTT keys (and the latch after a cut-off). Still to measure: the Bluetooth delay, and whether Even's own menu takes some presses first.
   - Microphone, optional: the glasses' mics (16 kHz PCM, resampled to 8 kHz). The phone's mic and Bluetooth headsets already work. The G2 has no speakers, so receive audio stays on the phone or headset.
   - Testing: by hand only. CI has no glasses.

6. **Page alerts to the console** (as the Windows console's R02A00). Call alerts addressed to the console's RID are only logged and notified today; R02A00 also plays a chime three times and lists the page until acknowledged. A chime through the focused channel's output, an entry in Recent calls (or a page list) that a click acknowledges and silences, and Android's notification as now.

7. **Remote patch status** (as the Windows console's R02A00, `PatchStatusService`). Each console publishes its active patches to the FNE's patch status registry every 5 s (records last 15 s), and the FNE sends back the other consoles' records, so a card shows that another console has patched its talkgroup. fnecore already has the protocol (`FnePeer.PatchStatus.cs`). Needs an FNE with the registry, R06A00 or newer; CTRS runs R06A00 since 2026-11-28.

8. **More from R02A00**, each small, to weigh one at a time:
   - Muting receive while transmitting (a setting; the Windows console's "RX mute during TX").
   - Up to four more PTT keys, each assigned to a channel and shown in its colour on the card.
   - Holding several channels' PTT at once, and transmitting to a multi-select group together.
   - ~~fnecore's reconnect backoff and HA list fix~~ Done with the submodule move to R02A00 (fnecore 70e9d60, then 080d273).

9. **Use fnecore's `SendP25TDU` for grant demands** instead of Sidetone's own `CliPeer.BuildTdu`, now that fnecore sets the grant encrypt flag (080d273, in the submodule since 2f13fdb). Less code of our own; keep the self-test that checks the control byte (0x80, plus 0x08 when encrypted).

## Partially implemented

- ~~**Analog**~~ (`mode: analog`), for DVM networks that carry it (CTRS doesn't today). Done in 0.45: receive and transmit as the Windows console's R02A00 does it (8 kHz G.711 mu-law in 20 ms packets, routed by talkgroup; the FNE needs `allowAnalogTraffic: true`), through fnecore's `AnalogVoicePacketCodec` and the Windows console's `AnalogTxCall` and `AnalogVoiceInversion`.
  - ~~Sidetone's side, following DMR (0.37): a receiver and a transmitter behind `IVoiceReceiver`/`IVoiceTransmitter`, and a third codec for Instant recall, recordings and the history.~~ Done in 0.45 (`AnalogVoiceReceiver`, `AnalogTransmitter`, `VoiceCodec.Analog`: frames kept as mu-law).
  - ~~`scrambler_code` 2–16: Kenwood-style voice inversion, basic obfuscation, not encryption. `selectable_encryption: true` gives the card's scrambled/clear switch, saved per channel.~~ Done in 0.45.
  - ~~Testing: the self-test, and two Sidetones through an FNE that allows analog.~~ Done in 0.45: both directions through a test dvmfne R06A00, clear.
  - ~~Still to do: tones and announcements on analog (being plain audio, they can go out there too, unlike DMR so far)~~ Done in 0.46 (alert tones, pages, presets, the marker, announcements and the time announcement, as audio at -17 dBFS peak).
  - ~~MDC1200~~ Done in 0.46: Sidetone's own encoder and decoder (the open-source library is GPL-2.0-only, which can't go into AGPL code). The console's PTT ID (Settings' MDC1200 ID, at the start, the end or both), radio check, stun, revive and call alerts sent on the focused analog channel; PTT IDs, emergencies, acks and call alerts heard in analog calls (a PTT ID names the talker). The network naming the talker late (a gateway's own decode) is followed too.
  - Still to do: MDC1200 with a real radio and gateway (only the self-test so far, against blocks worked out from the reference library's coding); IDs with letters in the radio command and page boxes (they take digits only); error correction from the parity half; muting the burst on receive.
  - Still to do: patches.
  - Still to do: hearing it on a radio (needs an analog gateway or hotspot), and the scrambler codes over the air (the Windows console's are waiting for that too).
- ~~**NXDN**~~, for networks that carry it (CTRS doesn't). Done in 0.45: receive and transmit, clear and encrypted (AES, DES, EHR, keys from the FNE), through fnecore's `NXDNFrame` and the Windows console's `NxdnTxCall` and `NxdnAmbeCodec` (the DMR AMBE codeword layout); `nxdnRid` for systems whose `rid` is above 65535, `ran` per channel.
  - ~~Testing: two Sidetones through an FNE that carries NXDN.~~ Done in 0.45: both directions through a test dvmfne R06A00, clear and AES with the FNE's key.
  - Still to do: patches, tones, announcements, radio commands and digital pages over NXDN.
  - Still to do: hearing it on an NXDN radio (nobody to test it with yet).
- **Choosing which panels show** (as the Windows console's widget selection). Hide Recent calls, the log, alert tones or the transmit bar to give the cards more room.
  - ~~Fold the bottom panels (Recent calls and the log) down to one line.~~ Done in 0.39 (a title's ▾/▸, `b` in the TUI; remembered).
  - Still to do: hiding the alert tones row and other panels outright.
- ~~**DTMF presets**~~ (as the Windows console). Stored DTMF sequences sent on a talkgroup, as IMBE tone frames like the other tones. Done in 0.39, but as audio through the voice encoder (as the Windows console), not tone frames: P25 full-rate IMBE has no DTMF (nor real tone) codewords, only the pre-encoded single-tone table. Measured: the codec often weakens one of a digit's two tones past decoding.
  - Still to do, if DTMF matters on the air: build IMBE codewords that decode to each digit's tone pair (as the single-tone table was), instead of encoding audio.
- ~~**DMR**~~, ~~**and more than one FNE system at a time.**~~ (Several systems at once: done in 0.33; DMR receive and clear transmit: done in 0.37.) libvocoder already has the codec, the cards already show modes that aren't supported yet, and the Windows console in the submodule handles DMR (`MainWindow.DMR.cs`, `FneSystemBase.DMR.cs`, `DMR/DmrTxCall.cs`) to follow, so the work is a receiver and a transmitter. CTRS can carry DMR, but on a second FNE of its own (what setting it up last time required), so for a dispatcher DMR goes with connecting to several FNEs at once, as the Windows console can: one console with the P25 and DMR channels together.
  - ~~Until then, a second Sidetone with a codeplug for the DMR FNE works, in its own window.~~ Done in 0.33: one console connects to every system in the codeplug (each turned off in Settings if wanted), so DMR channels on the DMR FNE will sit beside the P25 ones once DMR itself is done.
  - Testing without radios: two Sidetones through the network test's FNE (item 1). On the air needs someone on CTRS with a DMR radio; until then the release notes say DMR is untested on the air.
  - Ask the FNE's maintainers whether R06A00 (the `r05a06_dev` merge, with DMR grant work from 2026-11-10) still needs a separate FNE for DMR.
  - Still to do: encrypted DMR. Received encrypted calls show and are muted, and an encrypted DMR channel refuses to transmit, as in the Windows console.
  - Still to do: DMR channels in patches (P25 to DMR needs transcoding between IMBE and AMBE).
  - Still to do: alert tones, QCII pages, the channel marker and announcements on DMR channels.
  - Still to do: radio commands and digital pages over DMR.
  - ~~**Analog** too, once we've confirmed how DVM carries it (the Windows console has `MainWindow.Analog.cs`). It may be the simplest.~~ Moved to its own entry (item 2 since 0.38; item 4 when moved) on 2026-11-23, now that the Windows console documents how DVM carries it. Done in 0.45 (see **Analog** above).
- ~~**Windows 10/11 and macOS.**~~ (macOS: done in 0.34; Windows: done in 0.35.) Avalonia and most of the core are already cross-platform, and audio goes through one backend interface (0.23). The Linux-only parts are the audio backend (PipeWire), PTT devices (evdev) and the control socket, so each platform needs its own version of those.
  - ~~macOS is new ground.~~ Done in 0.34: PortAudio over Core Audio, macOS's own speech (`say`), Keychain and notifications, Cmd for Ctrl. Windows already has the upstream console, so the gain there is smaller.
  - ~~**Windows next (0.35):**~~ Done in 0.35: an Inno Setup installer for x64 and ARM64 (per user, no admin), NAudio WASAPI audio (the Windows console's library), SAPI speech, Credential Manager, the TUI through the console's VT mode, CI on `windows-latest` and `windows-11-arm` (both suites natively, then install, the installed self-test and uninstall on both; Windows builds keep .NET's globalization for IANA time zones). The owner tests on Windows 10 and 11 x64 and Windows 11 ARM.
  - Still to do on Windows: PTT devices (USB HID desk mics), toast notifications (need a Start menu identity), signing (see below), and moving to NAudio's WasapiPlayer/WasapiRecorder builders.
  - Test hardware: an Intel MacBook on macOS 15 is available. An Apple silicon tester is still needed (CI runs the tests on Apple silicon, but without sound devices).
  - Still to do on macOS: PTT devices (USB HID desk mics), a `.dmg`, and paid signing and notarization if the Open Anyway step becomes an obstacle.
  - ~~**macOS package: one universal `Sidetone.app`**~~ Done in 0.34 (`packaging/macos`; the launcher is built for both CPUs in one `clang` call, and the Intel half is tested on an Intel runner instead of Rosetta): for Intel and Apple silicon. .NET publishes one architecture at a time, and a self-contained runtime can't be merged with `lipo`, so the app holds both complete builds (`osx-x64` and `osx-arm64`) and a tiny universal launcher (a few lines of C, built for both and joined with `lipo`) starts the right one. About twice the size of one build (roughly 80 to 100 MB zipped), with no .NET install needed. `libvocoder` builds universal directly (`CMAKE_OSX_ARCHITECTURES="x86_64;arm64"`); SkiaSharp and HarfBuzz already ship universal. CI can publish both from one Apple silicon runner and test the Intel half under Rosetta. Rejected: a framework-dependent universal app (smaller, truly merged, but users must install .NET 10 first) and two separate Mac downloads (users must pick).
  - ~~**macOS signing:**~~ Done in 0.34 as planned here (ad-hoc, Open Anyway in the README): a free Apple ID only signs apps for your own Macs; signing for others (a Developer ID certificate) and notarization need the Apple Developer Program ($99 a year). Start without it: builds get the free ad-hoc signature (needed on Apple silicon anyway), and the README explains letting the app in once: on macOS 15 open it, then **System Settings → Privacy & Security → Open Anyway** (right-click → Open no longer works there), or `xattr -dr com.apple.quarantine /Applications/Sidetone.app`. Pay for the program only if the warning becomes a real obstacle; a Developer ID signature can be added to the same `.app` later.
  - **Windows signing:** unsigned programs still run, after SmartScreen's "More info → Run anyway", but on Windows 11 PCs with Smart App Control on they are blocked outright. Options, cheapest first: **SignPath Foundation** (free code signing for open-source projects built in public CI; apply first, they review each project), **Microsoft Trusted Signing** (about $10 a month; check country and identity eligibility), a traditional OV certificate (a few hundred dollars a year, on a hardware token or cloud service, awkward from CI; EV no longer skips SmartScreen's reputation building), or the **Microsoft Store** (MSIX; the Store signs what it distributes). Fallback: unsigned builds with the SmartScreen steps in the README, noting that Smart App Control needs a signed build.

- ~~**Android.**~~ Done in 0.31: Sidetone for Android 11 and newer (built for API 36, as Google Play requires), the graphical console with a phone layout, Android's audio, a foreground service that stays connected with the screen off, the phone's own text to speech, key-file passwords in the Android Keystore, and a hardware PTT key learned by pressing it. CI builds the APK and the Play Store bundle and runs the self-test on an Android 11 emulator.
  - Still to do: publish on Google Play: a developer account, the store listing, the privacy policy, the Data safety form, and the foreground service declaration (with a short video). Maybe separate US and international builds, if the encryption export rules call for it.
  - ~~Still to do: rugged phones whose PTT key reaches only apps that know the maker's own signal (Sonim).~~ Done in 0.31.4 (Sonim's `PTT_KEY_DOWN`/`UP`, Kodiak's and MCPTT's key actions); tested on a Sonim XP10.
  - Still to do: the same for Kyocera and others, once someone with such a phone can say which signal it sends.
  - ~~Still to do: exporting or sharing recordings (they stay in the app's storage).~~ Done in 0.36: Instant recall, Recordings…, Share or Share day through Android's share sheet (a FileProvider that serves only the recordings).
  - ~~Still to do: boxes laid out for a phone (today the desktop boxes are scaled down to fit).~~ Done in 0.36: full-screen sheets on phones (`PhoneSheet`), the usual boxes on tablets.

- ~~**Selectable encryption and local key files.**~~ Done in 0.19: channels marked `selectable_encryption` can be switched between secure and clear for transmit, and keys can come from a password-protected KFDtool `.ekc` container.
  - ~~The terminal console can only unlock a key file before it starts.~~ Done in 0.25: `K` opens its key file box at any time.
  - ~~`sidetone-cli listen` doesn't use a key file yet.~~ Done in 0.29: `--key-file`, Settings' choice or the codeplug's.
  - Still to do: try a key file made by KFDtool itself (so far only one written by the self-test).

- ~~**Patching.**~~ Done in 0.20, passing voice frames between talkgroups without decoding and re-encoding them.
  - ~~Patched calls come out choppy on a radio site.~~ Fixed in 0.24.1: patched voice is buffered and sent at a steady pace.
  - ~~One-way patches (the Windows console has them).~~ Done in 0.28: each patched channel goes both ways, source only or target only.
  - Still to do: remembering patches between runs, if that turns out to be wanted.
  - Still to do: patching across modes, once there are other modes.

- ~~**Desktop notifications.**~~ Done in 0.21, for pages (call alerts) to the console.
  - Tabled: emergency alarms. Upstream added emergency support in late 2024 and removed it on purpose in March 2025 ("what do you think we are mission critical?"); to be decided later whether Sidetone shows the emergency bit at all.

- ~~**Announcements: playing a WAV file onto a talkgroup.**~~ Done in 0.29: a remembered list of WAV files (any common format, converted and levelled), played on the focused channel or every listening channel (the Windows console's custom alert tones).
  - ~~Spoken announcements: text said by a text-to-speech engine.~~ Done in 0.30: Piper or espeak-ng, installed separately; "Hear it" plays them through the vocoder without sending.
  - ~~A time announcement, played when asked or by itself on the clock.~~ Done in 0.30: words before and after, 12- or 24-hour, a time zone (said as its abbreviation or your own words), every 15, 30 or 60 minutes, waiting for quiet channels.
  - Still to do: scheduling WAV files and spoken texts too (once, or repeating), like the Windows console's timed announcements.
  - ~~Text to speech on macOS (its own `say`).~~ Done in 0.34: `SayEngine` runs `/usr/bin/say`, text on stdin into a 16-bit WAV, levelled like any announcement.

- ~~**Packaging.**~~ Done in 0.27: an AppImage and an Arch package (`sidetone-bin` PKGBUILD) with each release, next to the tarballs; the PKGBUILD is built, installed and run on Arch in CI.
  - Still to do: publish it on the AUR, once AUR sign-ups open again (or someone with an account publishes it with us as co-maintainers).

- ~~**The terminal console caught up with the graphical one.**~~ Done in 0.25.
  - ~~Use the graphical console's saved audio devices, PTT device, transmit time limit and key file when no option is given.~~ Done in 0.25.
  - ~~Clickable buttons for Replay, Rec, patch, secure/clear and key request.~~ Done in 0.25, on each card's bottom edge.
  - ~~The same transmit time limit range in both.~~ Done in 0.25: 5 to 900 seconds.
  - ~~Unlocking a key file after start-up.~~ Done in 0.25: `K`.
  - Still to do: sending audio to another machine's sound system, for when the TUI is run over SSH (today audio stays on the machine Sidetone runs on).

## Fully implemented

- ~~**An external vocoder**~~ (as the Windows console). Done in 0.44: a native library supplied by the operator and never shipped, used instead of libvocoder for P25 and DMR voice (`--ambe`, Settings' Vocoder). 64-bit native builds only. Android: the GitHub APK only; the Play build leaves it out (Play doesn't allow loading native code it didn't ship). Not yet heard on the air.

- ~~**Refuse transmit on a P25 channel with bad encryption settings**~~ (as the Windows console since R02A00). Today any `algo` other than blank or `none` marks the channel encrypted, but an unknown one (a typo such as `aess`) gives algorithm 0x80, unencrypted, so it could go out in the clear while the card says secure; and a `keyId` that isn't hexadecimal is now read as 0. `Codeplug.ValidateP25EncryptionConfig` (in the linked `Codeplug.cs` since the R02A00 submodule move) already checks both: call it when channels are made, so such a channel loads and receives but refuses to transmit, with the reason on the card and in the log. A self-test for each case. Done in 0.40.3: `ConsoleChannel.TxConfigError` from `ValidateP25EncryptionConfig`, checked by PTT, tones, announcements and patch forwarding (`NoTx`); the card and TUI say TX refused with the reason.

- ~~**Custom tone presets**~~ (as the Windows console). Your own tone sequences (frequency, length, holds) beside alert tones 1–6, QCII pages and the marker, with an importer for tone preset files (the Windows console's `TonePresetFileImporter` shows the format). Sent the way alert tones are. Done in 0.39 (`TonePresets.cs`, the Tones… box, `g` in the TUI): steps as Hz:seconds, sent as the same IMBE tone codewords as alert tones, 281–2500 Hz (the codeword table's range); MIDI import through the Windows console's own importer, notes moved by octaves into range.

- ~~**The codeplug's transmit timeout, with warning beeps**~~ (as the Windows console). Read the codeplug's `transmitTimeoutSeconds` (the Windows console's default is 180; 0 turns it off). Use it unless `--tx-limit` or Settings say otherwise; Sidetone's own setting is 120 s by default today. Done in 0.38 (`StartupChoices.TxLimit`, `DispatchConsole.Alerts.cs`): as planned here; the codeplug's 0 is Sidetone's longest, 900 s, since a stuck PTT must still stop.
  - ~~A countdown warning before the cut-off: short beeps, heard locally, at most one a second, in the last seconds.~~ Done in 0.38: the last 10 seconds, 1 kHz, and a 1 s tone at the cut-off.
  - ~~After a timeout, PTT has to be released before it keys again (a held key or desk mic doesn't key straight back up).~~ Done in 0.38.

- ~~**Check the talkgroup before PTT**~~ (as the Windows console). The FNE sends its talkgroup table at login ("Activated 217 TGs"). Refuse to transmit on a talkgroup that isn't in it, saying "talkgroup N isn't available on this FNE", instead of keying up into nothing. Tones and announcements check the same way. If a system never sent a table, allow it as today. Done in 0.38 (`DispatchConsole.TalkgroupBlocker`), as planned here; DMR matches the timeslot when the FNE's entries carry one.

- ~~**FNE connection chimes**~~ (as the Windows console). A short sound when a system connects or drops, so a lost connection is heard and not only seen. On by default? To decide. Done in 0.38: a G major chord (G5, B5, D6) rising to connect, the same notes falling for a drop, which is also logged; on unless turned off in Settings (decided: on, as the Windows console).

- ~~**Web streams.**~~ Done in 0.32: the codeplug's `web_streams` per zone, as cards after the tab's channels (a Streams box in the TUI), MP3 decoded by NLayer on every platform, played to the tab's output; the Windows console's 3 attempts and RX hold. AAC, Ogg and HLS streams are refused with a reason.

- ~~**Rename the project.**~~ Done in 0.17: the project is now **Sidetone**, "an IP dispatch console for DVMProject FNE networks". The programs are `sidetone` and `sidetone-cli`, settings carry over, and the old `dvmcli` and `dvmgui` commands kept working for a while.
  - ~~Remove the old command wrappers after a release or two.~~ Done in 0.29.

- ~~**Settings screen in the GUI.**~~ Done in 0.18: audio output and microphone, the PTT device and its buttons, the transmit time limit and what Space does are in a Settings box and are remembered.
  - ~~The terminal console doesn't read these saved choices yet.~~ Done in 0.25: options still win, otherwise the TUI uses what Settings saved.

- ~~**Start the GUI from the desktop's launcher.**~~ Done in 0.18: Settings can add Sidetone to the app launcher, with an icon (`sidetone --install-launcher` does the same from a terminal).
  - ~~System-wide packaging.~~ Done in 0.27 (see Packaging above).

- ~~**Hold-to-talk on the on-screen PTT button, and a PTT on each card.**~~ Done in 0.19.

- ~~**Instant replay and talkgroup recording.**~~ Done in 0.21: the last ten calls per channel, with talkgroup recording in both consoles.
  - ~~Deleting old recordings automatically after a set number of days.~~ Done in 0.26: **Delete after** in Settings (7 to 365 days, or keep them).
  - ~~A compressed format (Opus).~~ Done in 0.26: recordings are Opus by default, about an eighth of the size of WAV; WAV can still be chosen.
  - ~~A call history that survives closing the console.~~ Done in 0.28: Recent calls and instant recall are kept between runs (the Windows console keeps its history in memory only).

- ~~**Microphone processing.**~~ Done in 0.22: low cut, noise gate, automatic level and limiter in C#, plus optional receive leveling.

- ~~**An audio device layer.**~~ Done in 0.23: all playing, recording and device listing goes through one interface, with PipeWire as the first backend. A Windows (WASAPI) or macOS (Core Audio) port now needs only its own backend for audio (PTT devices and the control socket still need theirs).

- ~~**Tabs (zones).**~~ Done in 0.24: each codeplug zone is a tab in both consoles, in the codeplug's colours, and a zone can be hidden (its channels switched off) as with the Windows console's Tab Manager.
  - ~~Sending each zone, and each channel, to its own audio output.~~ Done in 0.28.

- ~~**Log files.**~~ Done in 0.25: a log file per day for both consoles, and Copy log in Settings.
