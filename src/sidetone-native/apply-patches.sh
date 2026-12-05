#!/usr/bin/env bash
# Applies sidetone-native's patches to the submodules before a NativeAOT build (CI job atak-native, and locally).
# Idempotent: a patch that is already in place is skipped. The desktop and Android-app builds don't use these.
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
apply() {   # apply REPO PATCH
  if git -C "$1" apply --reverse --check "$2" 2>/dev/null; then
    echo "already applied: $(basename "$2")"
  else
    git -C "$1" apply "$2"
    echo "applied: $(basename "$2")"
  fi
}
# fnecore's FneUtils emits a memset with Reflection.Emit in its static constructor, which NativeAOT can't run
apply "$root/extern/dvmconsole/fnecore" "$root/src/sidetone-native/patches/fnecore-memset-without-emit.patch"
