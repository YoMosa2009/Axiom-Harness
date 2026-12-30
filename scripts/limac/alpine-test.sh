#!/bin/sh
# Alpine (musl), as root inside a throwaway container (.github/workflows/linux-test.yml, job alpine). The repo holds
# .out/ (the musl package) and .cache/tests-musl (the published tests with the package's Python and speech engine).
OUT=$1 REPO=$(cd "$(dirname "$0")/../.." && pwd)
[ -e /.dockerenv ] || [ -e /run/.containerenv ] || { echo "refusing: this is not a container"; exit 2; }
: > "$OUT/report.txt"
report() { echo "$1 $2: $3" >> "$OUT/report.txt"; }
apk add --no-cache icu-libs libstdc++ libgcc openssl util-linux alsa-lib espeak-ng sox > "$OUT/install.txt" 2>&1 || report FAIL install "see install.txt"
adduser -D tester
chmod -R a+rwX "$REPO/.cache/tests-musl"

# The package as a person unpacks it: its Python starts and holds the modules of the standard library.
mkdir /tmp/app && tar xzf "$REPO"/.out/Axiom-v1.18.0.1-linux-musl-x64.tar.gz -C /tmp/app
if /tmp/app/Axiom/python/bin/python3.13 -I -B -c 'import ssl, sqlite3, ctypes, decimal, lzma, bz2, zlib, json; print("ok")' > "$OUT/package-python.txt" 2>&1
then report PASS package-python "$(cat "$OUT/package-python.txt")"; else report FAIL package-python "$(tail -3 "$OUT/package-python.txt" | tr '\n' ' ')"; fi

# Both variants of the speech engine load, the one for older processors too, which the tests below do not reach here.
for V in runtimes/linux-x64 runtimes/noavx/linux-x64; do
  if /tmp/app/Axiom/python/bin/python3.13 -I -B -c 'import ctypes, sys; ctypes.CDLL(sys.argv[1])' "/tmp/app/Axiom/$V/libwhisper.so" > "$OUT/load.txt" 2>&1
  then report PASS "speech-engine-loads" "$V"; else report FAIL "speech-engine-loads" "$V: $(tail -1 "$OUT/load.txt")"; fi
done

# A recording for the speech engine's test, made by a speech synthesiser, not by a person.
espeak-ng -w /tmp/spoken.wav "The quick brown fox jumps over the lazy dog." && sox /tmp/spoken.wav -r 16000 -c 1 -b 16 /tmp/spoken16.wav &&
  chmod a+r /tmp/spoken16.wav || report FAIL recording "could not be made"
su tester -c "AXIOM_SPEECH_WAV=/tmp/spoken16.wav AXIOM_SPEECH_MODELS=/tmp/app/Axiom/Assets/SpeechModels $REPO/.cache/tests-musl/Axiom.Core.Tests \
  -class Axiom.Core.Tests.CodeRunnerTests -class Axiom.Core.Tests.SpeechTests -showLiveOutput" > "$OUT/tests.txt" 2>&1; CODE=$?
SUMMARY=$(grep -E 'Total: ' "$OUT/tests.txt" | tail -1 | tr -s ' ')
# A test that was left out would prove nothing.
if [ $CODE = 0 ] && ! grep -qE 'No (included )?Python|Set AXIOM_SPEECH_WAV' "$OUT/tests.txt"; then report PASS tests "$SUMMARY"
else report FAIL tests "exit $CODE: $SUMMARY"; grep -E '\[FAIL\]|\[SKIP\]' "$OUT/tests.txt" | head -20; fi
grep -E "^ *runtime " "$OUT/tests.txt" | head -2
cat "$OUT/report.txt"
