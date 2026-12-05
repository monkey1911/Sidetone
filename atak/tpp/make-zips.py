#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
"""
Makes the source zips for TAK.gov's Third Party Pipeline (TPP), one per ATAK version.

The TPP builds `assembleCivRelease` from a zip with one root folder, using TAK's plugin template layout and the
atak-gradle-takdev Gradle plugin for the SDK. So each zip is TAK's own plugintemplate (taken from that version's SDK,
which is never committed here) with this plugin's sources and build settings put in. libsidetone and its libraries go in
prebuilt (jniLibs): the TPP has no .NET SDK to build them.

    python3 -I atak/tpp/make-zips.py --sdk 5.9.0=<ATAK-CIV-5.9.0.x-SDK folder> --sdk 4.5.1=<atak-civ folder> [--out DIR]

Run fetch-native.sh first. The zips are written to atak/build/tpp/ by default.
"""
import argparse
import re
import shutil
import sys
import zipfile
from pathlib import Path

ATAK = Path(__file__).resolve().parent.parent
ROOT_NAME = "Sidetone"      # the zip's root folder: the TPP names the APKs after it
APP_ID = "com.sidetone.atak"
NATIVE = ["libcrypto.so", "libssl.so", "libvocoder.so", "libsidetone.so"]


def plugin_version() -> str:
    m = re.search(r'versionName = "([^"]+)"', (ATAK / "build.gradle.kts").read_text())
    return m.group(1)


def kotlin_version() -> str:
    m = re.search(r'id\("org.jetbrains.kotlin.android"\) version "([^"]+)"', (ATAK / "build.gradle.kts").read_text())
    return m.group(1)


def replace(text: str, old: str, new: str, what: str, count: int = 1) -> str:
    """Replaces old exactly `count` times, or stops: a template that changed must be looked at, not guessed."""
    found = text.count(old)
    if found != count:
        sys.exit(f"template changed? expected {count}x {what}, found {found}: {old[:60]!r}")
    return text.replace(old, new)


def sub(text: str, pattern: str, new: str, what: str, count: int = 1) -> str:
    out, n = re.subn(pattern, new, text, flags=re.S)
    if n != count:
        sys.exit(f"template changed? expected {count}x {what}, found {n}")
    return out


# Per ATAK version: where the template is in that SDK, which flavor sources to add, and the build file edits.

def patch_590(app: str, root: str, proguard: str):
    app = replace(app, 'ext.PLUGIN_VERSION = "0.1"', f'ext.PLUGIN_VERSION = "{plugin_version()}"', "PLUGIN_VERSION")
    app = replace(app, 'plugins {\n    id("com.android.application")\n}',
                  'plugins {\n    id("com.android.application")\n    id("org.jetbrains.kotlin.android")\n}', "plugins")
    # only CIV: that's what the TPP builds and what has been tested
    app = sub(app, r"def supportedFlavors = \n\[.*?\n\]", "def supportedFlavors = \n[\n    [ name : 'civ', default: true ],\n]",
              "supportedFlavors")
    app = replace(app, "        gov.java.srcDirs 'src/gov/java'\n        gov.assets.srcDir 'src/gov/assets'\n        gov.res.srcDir 'src/gov/res'\n",
                  "", "gov source set")
    app = replace(app, "namespace 'com.atakmap.android.plugintemplate.plugin'", f"namespace '{APP_ID}'", "namespace")
    app = replace(app, "minSdkVersion 21", "minSdkVersion 24 // libsidetone and OpenSSL are built for API 24", "minSdk")
    # libsidetone exists for arm64 only
    app = sub(app, r'abiFilters "armeabi-v7a", "arm64-v8a"(, "x86")?', 'abiFilters "arm64-v8a"', "abiFilters", 2)
    app = replace(app, "    //kotlinOptions {\n    //    jvmTarget = JavaVersion.VERSION_17\n    //}\n", "", "kotlinOptions")
    app = replace(app, "\ndependencies {\n", """
kotlin {
    compilerOptions {
        jvmTarget = org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17
        apiVersion = org.jetbrains.kotlin.gradle.dsl.KotlinVersion.KOTLIN_2_0 // ATAK 5.9 ships its own Kotlin runtime
    }
}

dependencies {
""", "dependencies")
    root = replace(root, '    id("com.android.application") version "8.13.0" apply false\n',
                   f'    id("com.android.application") version "8.13.0" apply false\n'
                   f'    id("org.jetbrains.kotlin.android") version "{kotlin_version()}" apply false\n', "root plugins")
    return app, root, proguard


# Kotlin for the 4.5.1 zip: its Gradle 6.9.1 and AGP 4.2.2 are too old for the Kotlin the main build uses; 1.9 is the
# newest that supports them. ATAK 4.5.1 has no Kotlin runtime, so the plugin carries its own.
KOTLIN_451 = "1.9.25"


# Gradle for the 4.5.1 zip: the TPP runs Gradle on JDK 17, which the template's Gradle 6.9.1 can't run on ("Unsupported
# class file major version 61"). 7.3 is the first that runs on 17; AGP 4.2.2 and takdev 2.x still work with it.
GRADLE_451 = "7.3.3"


def patch_451(app: str, root: str, proguard: str):
    # Gradle 7 refuses http:// repositories; the template's placeholder takrepo URL (overridden on the TPP) was one
    app = replace(app, "getProperty(urlKey, 'http://localhost/')", "getProperty(urlKey, 'https://localhost/')", "takrepo default")
    app = replace(app, 'ext.PLUGIN_VERSION = "1.0"', f'ext.PLUGIN_VERSION = "{plugin_version()}"', "PLUGIN_VERSION")
    app = replace(app, "        classpath 'com.android.tools.build:gradle:4.2.2'\n",
                  "        classpath 'com.android.tools.build:gradle:4.2.2'\n"
                  f"        classpath 'org.jetbrains.kotlin:kotlin-gradle-plugin:{KOTLIN_451}'\n", "app classpath")
    app = replace(app, "apply plugin: 'com.android.application'\n",
                  "apply plugin: 'com.android.application'\napply plugin: 'kotlin-android'\n", "apply plugin")
    # the template's signingConfigs call getValueFromPropertiesFile, which it defines only inside buildscript {}, where
    # android {} can't see it (TAK's own template fails to configure without this)
    app = replace(app, "apply plugin: 'atak-takdev-plugin'\n", """apply plugin: 'atak-takdev-plugin'

def getValueFromPropertiesFile = { propFile, key ->
    if (!propFile.isFile() || !propFile.canRead())
        return null
    def prop = new Properties()
    propFile.withReader { prop.load(it) }
    return prop.get(key)
}
""", "takdev apply")
    # the template stops when local.properties has no signing key, and the TPP gives it none (it signs the APK itself
    # afterwards): without one, sign the release with the debug key instead, like the 5.9 template's built-in key
    app = replace(app, '                 throw new GradleException("No signing key configured!")\n', "                 return\n",
                  "signing throws (debug and release)", 2)
    app = replace(app, "            signingConfig signingConfigs.release\n",
                  "            signingConfig signingConfigs.release.storeFile != null ? signingConfigs.release : signingConfigs.debug\n",
                  "release signingConfig")
    app = replace(app, "compileSdkVersion 26", "compileSdkVersion 30", "compileSdk")
    # only CIV: that's what the TPP builds and what has been tested
    app = sub(app, r"    productFlavors \{\n.*?\n    \}\n\n    packagingOptions",
              "    productFlavors {\n        civ {\n            getIsDefault().set(true)\n            dimension \"application\"\n"
              "            manifestPlaceholders = [atakApiVersion: \"com.atakmap.app@\" + ATAK_VERSION + \".CIV\"]\n        }\n"
              "    }\n\n    packagingOptions", "productFlavors")
    app = replace(app, "        gov.java.srcDirs 'src/gov/java'\n        gov.assets.srcDir 'src/gov/assets'\n        gov.res.srcDir 'src/gov/res'\n",
                  "", "gov source set")
    app = replace(app, "minSdkVersion 21", "minSdkVersion 24 // libsidetone and OpenSSL are built for API 24", "minSdk")
    app = replace(app, 'abiFilters "armeabi-v7a", "arm64-v8a", "x86"', 'abiFilters "arm64-v8a" // libsidetone exists for arm64 only',
                  "abiFilters")
    proguard = replace(proguard, "-repackageclasses atakplugin.PluginTemplate", f"-repackageclasses atakplugin.{ROOT_NAME}",
                       "repackageclasses")
    # this ProGuard can't read the Java 9 module-info in Kotlin's stdlib jar (unused on Android)
    proguard += "\n-dontwarn module-info\n"
    root = replace(root, "        classpath 'com.android.tools.build:gradle:4.2.2'\n",
                   "        classpath 'com.android.tools.build:gradle:4.2.2'\n"
                   f"        classpath 'org.jetbrains.kotlin:kotlin-gradle-plugin:{KOTLIN_451}'\n", "root classpath")
    return app, root, proguard


VERSIONS = {
    "5.9.0": dict(template="samples/plugintemplate", flavor="atak590", patch=patch_590),
    # AGP 4.2 takes the package from the manifest, not a namespace
    "4.5.1": dict(template="plugin-examples/plugintemplate", flavor="atak451", patch=patch_451, manifest_package=True,
                  gradle=GRADLE_451,
                  # AGP 4.2 reaches into JDK internals that JDK 17 closes off ("does not opens java.io")
                  gradle_properties="org.gradle.jvmargs=-Xmx4096m " + " ".join(
                      f"--add-opens=java.base/{pkg}=ALL-UNNAMED" for pkg in ["java.io", "java.lang", "java.util", "java.lang.reflect"]) + "\n"),
}


def make(version: str, sdk: Path, out: Path) -> Path:
    v = VERSIONS[version]
    template = sdk / v["template"]
    if not (template / "app" / "build.gradle").is_file():
        sys.exit(f"no plugintemplate at {template}")
    for lib in NATIVE:
        if not (ATAK / "src/main/jniLibs/arm64-v8a" / lib).is_file():
            sys.exit(f"missing jniLibs/arm64-v8a/{lib}: run atak/fetch-native.sh first")

    stage = out / version
    shutil.rmtree(stage, ignore_errors=True)
    dst = stage / ROOT_NAME
    # the template's Gradle setup, without its sample code, docs and test
    shutil.copytree(template, dst, ignore=shutil.ignore_patterns("src", "docs", "README.md", "build", ".gradle", "local.properties"))
    (dst / "template.local.properties").unlink(missing_ok=True)

    if v.get("gradle"):
        wrapper = dst / "gradle/wrapper/gradle-wrapper.properties"
        wrapper.write_text(sub(wrapper.read_text(), r"gradle-[0-9.]+-all\.zip", f"gradle-{v['gradle']}-all.zip", "wrapper"))
    if v.get("gradle_properties"):
        props = dst / "gradle.properties"
        props.write_text(props.read_text().rstrip("\n") + "\n" + v["gradle_properties"])

    app_gradle, root_gradle, proguard = dst / "app/build.gradle", dst / "build.gradle", dst / "app/proguard-gradle.txt"
    a, r, p = v["patch"](app_gradle.read_text(), root_gradle.read_text(), proguard.read_text())
    app_gradle.write_text(a)
    root_gradle.write_text(r)
    proguard.write_text(p)

    main = dst / "app/src/main"
    main.mkdir(parents=True)
    for part in ["AndroidManifest.xml", "kotlin", "res", "jniLibs"]:
        src = ATAK / "src/main" / part
        (shutil.copy2 if src.is_file() else shutil.copytree)(src, main / part)
    # this version's entry point and plugin.xml go into main: the zip has only the civ flavor
    if v.get("manifest_package"):
        manifest = main / "AndroidManifest.xml"
        manifest.write_text(replace(manifest.read_text(), "<manifest ", f'<manifest package="{APP_ID}" ', "<manifest"))
    flavor = ATAK / "src" / v["flavor"]
    shutil.copytree(flavor / "kotlin", main / "kotlin", dirs_exist_ok=True)
    shutil.copytree(flavor / "assets", main / "assets", dirs_exist_ok=True)

    shutil.copy2(ATAK.parent / "LICENSE", dst / "LICENSE")
    (dst / "README.md").write_text(
        f"# Sidetone for ATAK {version}\n\n"
        "Source for TAK.gov's Third Party Pipeline, generated by atak/tpp/make-zips.py in the Sidetone repository "
        "(AGPL-3.0, see LICENSE). Build: `./gradlew assembleCivRelease`.\n\n"
        "`app/src/main/jniLibs/arm64-v8a/` holds prebuilt libraries: libsidetone.so (Sidetone's C# core, compiled "
        "ahead of time with .NET NativeAOT, which this pipeline can't run), libvocoder.so, and OpenSSL's libcrypto.so "
        "and libssl.so. They are built by the Sidetone repository's CI job `atak-native` from the same commit.\n")

    zip_path = out / f"{ROOT_NAME}-ATAK-{version}-{plugin_version()}.zip"
    zip_path.unlink(missing_ok=True)
    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED) as z:
        for f in sorted(dst.rglob("*")):
            info = zipfile.ZipInfo.from_file(f, f.relative_to(stage).as_posix())
            if f.is_dir():
                z.writestr(info, b"")
            else:
                info.compress_type = zipfile.ZIP_DEFLATED
                z.writestr(info, f.read_bytes())       # keeps gradlew's executable bit
    return zip_path


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--sdk", action="append", required=True, metavar="VERSION=DIR",
                    help=f"an ATAK SDK folder, for versions {', '.join(VERSIONS)}")
    ap.add_argument("--out", type=Path, default=ATAK / "build/tpp")
    args = ap.parse_args()
    for item in args.sdk:
        version, _, sdk = item.partition("=")
        if version not in VERSIONS:
            sys.exit(f"unknown ATAK version {version}; known: {', '.join(VERSIONS)}")
        print(make(version, Path(sdk).expanduser().resolve(), args.out))


if __name__ == "__main__":
    main()
