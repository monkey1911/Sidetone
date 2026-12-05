package com.sidetone.atak;

/*
 * Drives libsidetone.so the way the ATAK plugin does (same class name, same native methods), on a
 * desktop JVM. Used by CI job atak-native and locally:
 *   java -cp tools/atak-native-check com.sidetone.atak.SidetoneNative LIB CODEPLUG STATEDIR [external]
 * With "external", a vocoder library (the AMBE stub) is beside the codeplug as libambe.so, and must be in use.
 * Prints the status and ends with "ATAK NATIVE CHECK PASSED" or exits 1.
 */
public final class SidetoneNative {
    public static native String version();
    public static native String start(String codeplugPath, String stateDir);
    public static native String status();
    public static native void stop();
    public static native void ptt(boolean down);
    public static native void focus(int index);
    public static native void toggleListen(int index);
    public static native String state();

    public static void main(String[] args) throws Exception {
        System.load(args[0]);
        String v = version();
        System.out.println("version: " + v);
        String started = start(args[1], args[2]);
        System.out.println("start: " + (started.isEmpty() ? "ok" : started));
        Thread.sleep(3000);
        String st = status();
        System.out.println(st);
        // channel calls on the console thread: listening on channel 1 (loads libvocoder), PTT refused (not connected), focus moved
        toggleListen(0);
        ptt(true);
        ptt(false);
        focus(1);
        String moved = status();
        System.out.println(moved);
        String state = state();
        System.out.println(state.replace('\t', '|'));
        String[] lines = state.split("\n");
        stop();
        String after = status();
        System.out.println("after stop: " + after);
        // the settings were saved: listening and focus come back after a restart
        String again = start(args[1], args[2]);
        Thread.sleep(500);
        String restored = state();
        System.out.println("restarted: " + (again.isEmpty() ? "ok" : again) + "\n" + restored.replace('\t', '|'));
        stop();
        String bad = start(args[2] + "/no-such-codeplug.yml", args[2]);
        System.out.println("missing codeplug: " + bad);
        stop();

        boolean external = args.length > 3 && args[3].equals("external");
        boolean vocoderOk = external ? lines[0].endsWith("\texternal vocoder") && st.contains("vocoder: external (libambe.so)")
                                     : lines[0].endsWith("\tbuilt-in vocoder");
        boolean ok = vocoderOk && !v.startsWith("error") && started.isEmpty() && st.contains("Sidetone " + v)
                && st.contains("connecting to") && st.contains("> 1 [off]")
                && moved.contains("  1 [listening]") && moved.contains("> 2 ") && moved.contains("not connected to the FNE yet")
                && !moved.contains("DllNotFound")
                && lines.length == 3 && lines[0].startsWith("console\t0\t1\t1\t")
                && lines[1].startsWith("Calling\ttg 504\t1\t") && lines[2].startsWith("Secure\ttg 500\t0\t")
                && after.equals("stopped") && !bad.isEmpty()
                && again.isEmpty() && restored.contains("\nCalling\ttg 504\t1\t") && restored.startsWith("console\t0\t1\t1\t");
        System.out.println(ok ? "ATAK NATIVE CHECK PASSED" : "ATAK NATIVE CHECK FAILED");
        System.exit(ok ? 0 : 1);
    }
}
