#!/bin/sh
# Tries a published version on a Mac that belongs to nobody, such as GitHub's: OUT VERSION [NEXT].
# Downloads it as any visitor would, installs and starts it as a person does, and with NEXT presses the update button and
# checks that the app has become exactly the published NEXT. No test build of its own, no key, no local server.
# With FEED, HOOK and NEXT_FILE the update comes from a local page instead, and NEXT is that file, which nobody has published.
OUT=$1 V=$2 NEXT=$3; mkdir -p "$OUT"; TOP=$(cd "$(mktemp -d)" && pwd -P); cd "$TOP" || exit 1
REPO=Axiom-Harness; case $V in 1.18.0.*) REPO=Axiom-LiMac ;; esac # the test versions
PAGE=https://github.com/YoMosa2009/$REPO/releases/download; APP=/Applications/Axiom.app; LOGS="$HOME/Library/Application Support/Axiom/logs"
sums() { (cd "$1" && find . -type f -exec shasum -a 256 {} + | sort -k2; find . -type f -perm +111 | sort); }
version() { grep '^# version' "$APP/Contents/Resources/AXIOM_UPDATE_MANIFEST.txt"; }
fetch() { # VERSION: the package, checked against the SHA-256 that GitHub shows to visitors
  FILE=Axiom-v$1-osx-arm64.tar.gz; curl -sSfL -o "$FILE" "$PAGE/v$1/$FILE" || exit 1
  # From the page a visitor sees: the API answers only 60 times an hour for one address, and these Macs share theirs.
  SAYS=$(curl -sSfL "https://github.com/YoMosa2009/$REPO/releases/expanded_assets/v$1" | grep -oE 'Axiom-v[^"/<]*\.(tar\.gz|axdelta)|sha256:[0-9a-f]{64}' | awk -v f="$FILE" '/^sha256/ { if (n == f) { print; exit } next } { n = $0 }')
  IS=sha256:$(shasum -a 256 "$FILE" | cut -d' ' -f1); echo "$FILE $IS"; [ "$SAYS" = "$IS" ] && echo "same as on the page" || { echo "DIFFERS from the page: $SAYS"; exit 1; }
}
# Signed out, GitHub answers 60 times an hour for one address, and these Macs share theirs with strangers. If nothing is left,
# Axiom is started just after the hour is over; when that is too far away, this Mac cannot tell anything.
limit() { curl -s https://api.github.com/rate_limit | python3 -c "import json,sys,time; r=json.load(sys.stdin)['rate']; print(r['remaining'], max(0, r['reset']-int(time.time())))"; }
WAIT=0
if [ -n "$NEXT" ] && [ -z "$FEED" ]; then
  set -- $(limit); echo "update checks left for this address: $1, new ones in $2 seconds"
  if [ "$1" -lt 5 ]; then [ "$2" -lt 420 ] || { echo "INVALID: too long to wait"; exit 1; }; WAIT=$(($(date +%s) + $2 + 1)); fi
fi
sw_vers; uname -m; fetch "$V"
xattr -w com.apple.quarantine "0083;$(printf %x "$(date +%s)");Safari;$(uuidgen)" "$FILE"; open -g "$FILE"
n=0; while [ $n -lt 90 ] && ! { [ -d Axiom.app ] && ! pgrep -x "Archive Utility" > /dev/null; }; do sleep 1; n=$((n + 1)); [ $n = 60 ] && pkill -x "Archive Utility"; done
mv Axiom.app "$APP"; echo "mark: $(xattr -p com.apple.quarantine "$APP")"; version; codesign --verify --deep --strict "$APP" && echo "signature valid"
sums "$APP" > before
# What "Open Anyway" and a move in the Finder leave behind.
find "$APP" -exec sh -c 'for F; do Q=$(xattr -p com.apple.quarantine "$F" 2> /dev/null) && xattr -w com.apple.quarantine "01c3;${Q#*;}" "$F"; done' _ {} +
while [ "$(date +%s)" -lt $WAIT ]; do sleep 1; done
open ${FEED:+--env "DOTNET_STARTUP_HOOKS=$HOOK" --env "FEED_HOOK=$FEED"} "$APP" & sleep 25; screencapture -x "$OUT/1-started.png"; ps -axo pid,command | grep "[A]xiom.app/Contents/MacOS/Axiom" || echo "NOT RUNNING"
# A test machine sends no diagnostics: off before a version with a server address starts.
sqlite3 "$HOME/Library/Application Support/Axiom/axiom_data.db" "INSERT INTO Settings (SettingKey, SettingValue) VALUES ('diagnostics_enabled', 'false') ON CONFLICT (SettingKey) DO UPDATE SET SettingValue = 'false'" && echo "diagnostics off"
if [ -n "$NEXT" ]; then
  pick() { osascript - "$1" "$2" "$3" <<'END'
property seen : ""
on walk(e, act, depth)
  tell application "System Events"
    try
      if role of e is "AXButton" then
        set t to ""
        try
          set t to t & (name of e)
        end try
        try
          set t to t & "|" & (description of e)
        end try
        set seen to seen & t & linefeed
        if act is not "" and t contains act then
          perform action "AXPress" of e
          return true
        end if
      end if
    end try
    set children to {}
    try
      set children to UI elements of e
    end try
  end tell
  if depth < 25 then
    repeat with c in children
      if walk(c, act, depth + 1) then return true
    end repeat
  end if
  return false
end walk
on run {act, x, y}
  tell application "System Events" to set all to windows of process "Axiom"
  repeat with w in all
    if walk(w, act, 0) then return "pressed " & act
  end repeat
  if act is not "" then
    tell application "System Events" to click at {x as integer, y as integer}
    return "not found among the buttons, clicked where it is: " & x & "," & y
  end if
  return seen
end run
END
  }
  pick "Skip for now" 787 668; sleep 3; screencapture -x "$OUT/1-offered.png" # the guide of a first start
  pick "" > "$OUT/buttons.txt" 2>&1; head -40 "$OUT/buttons.txt"
  pick "Update now" 803 127; sleep 5; screencapture -x "$OUT/2-updating.png"
  n=0; while [ $n -lt 150 ] && ! version | grep -q " $NEXT\$"; do sleep 1; n=$((n + 1)); [ $n = 40 ] && screencapture -x "$OUT/3-later.png"; done
  echo "after $n seconds:"; version; sleep 25; screencapture -x "$OUT/4-updated.png"; ps -axo pid,command | grep "[A]xiom.app/Contents/MacOS/Axiom" || echo "NOT RUNNING"
  if [ -n "$NEXT_FILE" ]; then FILE=$NEXT_FILE; else fetch "$NEXT"; fi; mkdir next; tar xzf "$FILE" -C next; sums next/Axiom.app > wanted; sums "$APP" > now
  cmp wanted now && echo "PASS exactly the package of $NEXT" || { diff wanted now > differ; [ "$(grep '^[<>]' differ)" = "< ./Contents/Resources/app/python/bin/python3.13" ] && echo "PASS the package of $NEXT; Python gets its permission back when it is first used"; } || { echo "FAIL not exactly the package of $NEXT"; head -20 differ; BAD=1; }; codesign --verify --deep --strict "$APP" && echo "signature valid"; ls -A /Applications | grep -i axiom
  # The next start by hand: the Dock shows the picture that macOS keeps for the app.
  pkill -f Axiom.app/Contents/MacOS/Axiom; sleep 4; open "$APP"; sleep 15; screencapture -x "$OUT/5-next-start.png"
  pkill -f Axiom.app/Contents/MacOS/Axiom; open -R "$APP"; sleep 4; screencapture -x "$OUT/6-finder.png"
fi
cat "$LOGS/backend-events.log" | tail -60; cp -r "$LOGS" "$OUT/logs"; ls ~/Library/Logs/DiagnosticReports | grep -i axiom; exit ${BAD:-0}
