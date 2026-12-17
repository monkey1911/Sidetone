# Sidetone for ATAK (experimental)

An ATAK plugin that runs the Sidetone console inside ATAK, for devices that can't install other apps. It uses Sidetone's own core, compiled ahead of time into `libsidetone.so` (`src/sidetone-native`), and calls it through JNI.

What works, tested on a Zebra TC57x (Android 13) with the developer ATAK 5.9:
- connecting to the FNE;
- listening and transmitting, with the built-in vocoder or an external `libambe.so`;
- the hardware PTT key, while ATAK is on screen;
- a floating PTT button over the map;
- channel cards, with listening and focus remembered across restarts.

Not yet:
- choosing the audio device (Android's default speaker and microphone are used);
- the ATAK 4.5.1 build on a device: the TPP built and signed it (no Fortify issues), but it needs a production ATAK 4.5.1 to test;
- Motorola's ATAK on APX radios (CIV 4.5.1-based, arm64): untested, and how plugins install there is unclear.

The 5.9 build signed by TAK.gov's Third Party Pipeline works on a production ATAK 5.9.0.3 (Galaxy S23 Ultra): connecting, the external vocoder, and calls both ways.

## Building

The ATAK SDKs come from tak.gov under its license, so they are never in this repository. Put each version's `main.jar` (and, for testing, its developer `atak.apk`) in `atak/sdk/<version>/`:
- `atak/sdk/4.5.1/`
- `atak/sdk/5.9.0/`

Or point `-PatakSdkDir=…` (or `atakSdkDir` in `~/.gradle/gradle.properties`) somewhere else.

You also need:
- the Android SDK, with `sdk.dir` in `atak/local.properties` or `ANDROID_HOME`;
- JDK 17 or newer.

On an ARM64 Linux host, Google's aapt2 is x86-64 only: run it through qemu-user and point `android.aapt2FromMavenOverride` in `~/.gradle/gradle.properties` at that wrapper.

The native libraries come from CI job `atak-native`. After pushing, and once that job is green, fetch them:
```bash
atak/fetch-native.sh
```
Then build, from `atak/`:
```bash
./gradlew assembleAtak590Debug assembleAtak451Debug
```
The unit tests (no device needed):
```bash
./gradlew testAtak590DebugUnitTest
```
The APKs are in `build/outputs/apk/atak590/debug/` and `build/outputs/apk/atak451/debug/`.

## Source zips for TAK.gov's Third Party Pipeline

The Third Party Pipeline (TPP) builds and signs plugins from a source zip: one root folder, TAK's plugin template layout, `assembleCivRelease`, and the SDK through TAK's `atak-gradle-takdev` Gradle plugin. `tpp/make-zips.py` makes one zip per ATAK version from TAK's own template (taken from that version's SDK) and the sources here. The native libraries go in prebuilt: the TPP has no .NET SDK to build `libsidetone.so`.

1. Fetch the native libraries for the commit you're submitting: `atak/fetch-native.sh`.
2. Unzip the SDKs somewhere: tak.gov's `ATAK-CIV-5.9.0.x-SDK.zip`, and `atak-civ-sdk-4.5.1.13.zip` from the [ATAK-CIV GitHub release](https://github.com/deptofdefense/AndroidTacticalAssaultKit-CIV/releases/tag/4.5.1.13).
3. Make the zips (written to `atak/build/tpp/`):
   ```bash
   python3 -I atak/tpp/make-zips.py --sdk 5.9.0=<path>/ATAK-CIV-5.9.0.4-SDK --sdk 4.5.1=<path>/atak-civ
   ```
4. Check that each builds the way the TPP will. Unzip it inside its SDK (5.9: `samples/`, 4.5.1: `plugin-examples/`), where takdev finds the SDK without TAK's servers. Add a `local.properties` with `sdk.dir`; Leave out signing keys, as the TPP does: 4.5.1 then signs with the Android debug key, which the TPP replaces. Then run `./gradlew assembleCivRelease` in the unzipped folder, with JDK 17 like the TPP (`JAVA_HOME=/usr/lib/jvm/java-17-openjdk`). 4.5.1 also needs Android platform 30 and build-tools 30.0.2.
5. Upload the zips at tak.gov → Third Party Pipeline. It emails when builds start and finish; the result zip has `build.log`, the Fortify scan and, if it built, the signed APK.

A TPP-built APK runs only on a production (release) ATAK: the TPP builds it against production ATAK's obfuscated class names, which the developer ATAK doesn't have (it fails with `NoClassDefFoundError: gov/tak/api/plugin/a`). Test it on a device with production ATAK, not the developer one.

Some ATAK builds have no such renaming (Motorola's on APX radios), so the few ATAK calls that the TPP renames (the map widget, MapView's key listeners and component extras, registerDropDownReceiver, GLRenderGlobals) are in `AtakCompat.kt`: made typed first, and by their real names where those aren't there.

What the script changes in TAK's templates, and why, is commented in it. It stops if a template no longer matches, rather than guessing.

## Installing on a test device (wireless adb)

1. Pair the device once: **Developer options → Wireless debugging → Pair device with pairing code**, then `adb pair <ip>:<pairing-port>`.
2. Each session, point adb at the device. The connect port is on the main Wireless debugging screen.
   ```bash
   adb connect <ip>:<port>
   ```
   ```bash
   export ANDROID_SERIAL=<ip>:<port>
   ```
   ```bash
   adb shell getprop ro.product.model
   ```
   The last command must name the test device. Stop if it doesn't: some steps below remove apps.
3. Install the developer ATAK, if it isn't installed yet:
   ```bash
   adb install sdk/5.9.0/atak.apk
   ```
   Open ATAK once and grant its permissions, including **All files access**. The plugin reads its files from shared storage.
4. **Close ATAK before installing or updating the plugin.** If ATAK is running during an update, it sees the old plugin removed and stops loading it at start.
   ```bash
   adb shell am force-stop com.atakmap.app.civ
   ```
   ```bash
   adb install -r build/outputs/apk/atak590/debug/sidetone-atak-atak590-debug.apk
   ```
5. Put the codeplug where the plugin looks for it. Optionally add an external vocoder next to it, an arm64 build of `libambe.so`.
   ```bash
   adb shell mkdir -p /sdcard/atak/sidetone
   ```
   ```bash
   adb push <your-codeplug.yml> /sdcard/atak/sidetone/codeplug.yml
   ```
   ```bash
   adb push <your-arm64-libambe.so> /sdcard/atak/sidetone/libambe.so
   ```
   The codeplug holds FNE passwords. Delete it from a test device when you're done (see Cleaning up).

## Using it

1. In ATAK, go to **Settings (☰) → Plugins** and load **Sidetone**. Then open **Sidetone** from the toolbar or the overflow menu.
2. Stopped, the pane shows its menu: the codeplug path, **Start**, **Learn PTT key** and **Show log**. Tap **Start**.
3. The headline shows the connection, for example `Connected 1/1`, and `· ext. vocoder` when `libambe.so` is in use.
4. Each channel is a card:
   - tap a card to focus it: PTT talks there, and it gets an outline;
   - **ON/OFF** turns listening on or off;
   - receiving turns the card green, transmitting turns it red.
5. **PTT** at the bottom is hold-to-talk on the focused channel. **Learn PTT key** (in the ⋮ menu) teaches it the device's side key. The key works only while ATAK is on screen.
6. While the console runs, a round **PTT** button floats over the map (lower left at first), with the focused channel under it. Hold it to talk; it turns red while transmitting. In the ⋮ menu, **Map PTT: on/off** shows or hides it, and **Move map PTT** lets you drag it somewhere else (tap **Done moving** after). It remembers where you put it.
7. The console's settings, logs and the copy of `libambe.so` are kept in ATAK's private storage (`files/sidetone`).

| What you see | What it means |
|---|---|
| Sidetone isn't in Settings → Plugins after an update | ATAK's plugin list is out of date, usually because ATAK was running during the install. Sync the plugins database in the Plugins screen, then tick Sidetone. |
| `missing …/libsidetone.so` or `couldn't load the native libraries: …` | The native libraries weren't in the APK. Run `fetch-native.sh` and rebuild. |
| `warning: external vocoder not used, …` in the log | `libambe.so` couldn't be used; the message says why, and the built-in vocoder is used instead. A library that crashed ATAK is skipped until a different file is put there. |
| ATAK closes on Start | A native crash. Save the log (below) and look around `DEBUG` / `Fatal signal`. |

To save the device log:
```bash
adb logcat -d > ~/sidetone-atak-$(date +%F-%H%M).log
```

## Cleaning up a test device

```bash
adb shell rm /sdcard/atak/sidetone/codeplug.yml
```
```bash
adb shell am force-stop com.atakmap.app.civ
```
```bash
adb uninstall com.sidetone.atak
```
