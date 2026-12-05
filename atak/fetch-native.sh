#!/usr/bin/env bash
# Puts libsidetone and the libraries it needs (OpenSSL, libvocoder) into the plugin, from CI job atak-native:
# the newest successful Build run of the current commit, or of RUN_ID. Needs the GitHub CLI (gh), signed in.
#   atak/fetch-native.sh            # this commit's run (push first)
#   atak/fetch-native.sh RUN_ID     # a given run
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
cd "$here/.."
run="${1:-}"
if [ -z "$run" ]; then
  sha="$(git rev-parse HEAD)"
  run="$(gh run list --workflow Build --commit "$sha" --json databaseId,conclusion,status \
         --jq '[.[] | select(.status == "completed")][0].databaseId // empty')"
  [ -n "$run" ] || { echo "no finished Build run for $sha yet (push, then wait for job atak-native)" >&2; exit 1; }
fi
out="$here/src/main/jniLibs/arm64-v8a"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
gh run download "$run" -n sidetone-atak-native-arm64 -D "$tmp"
mkdir -p "$out"
rm -f "$out"/*.so
cp "$tmp"/*.so "$out/"
echo "from run $run:"
ls -l "$out"
