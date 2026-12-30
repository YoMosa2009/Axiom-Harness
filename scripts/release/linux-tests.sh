#!/bin/sh
# The Linux tests of a release, on a throwaway computer with Docker:  linux-tests.sh OUTDIR
# As ordinary user in Ubuntu 24.04 with the programs that the tests use, the same way as linux-test.yml.
set -e
OUT=$1; cd "$(dirname "$0")/../.."; mkdir -p "$OUT"; chmod 777 "$OUT"
dotnet publish Axiom.Core.Tests -r linux-x64 --self-contained -o .cache/tests-linux -v q
python3 scripts/limac/python_runtime.py .cache/tests-linux linux-x64
python3 scripts/limac/speech_models.py # SpeechTests reads them; there is no package here to take them from.
sudo sysctl -w kernel.apparmor_restrict_unprivileged_userns=0
timeout -k 30 21m docker run --rm --shm-size=8g --cap-add SYS_NICE \
  --security-opt seccomp=unconfined --security-opt apparmor=unconfined --security-opt systempaths=unconfined \
  -v "$PWD:/repo" -v "$OUT:/results" ubuntu:24.04 sh /repo/scripts/limac/linux-test.sh tests /results
grep -q '^PASS core-tests' "$OUT/report.txt"
