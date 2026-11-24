#!/bin/bash
# Where is the player on the phone: the client's own log (adb, no screenshots needed from the user).
#   tools/where.sh [shot.png]      last position (server z, geodata z, drawn z and the way it was found), the last taps, the NPC
#                                  created lately with their heights, and, with a file name, a screenshot of the phone.
# The log is files/packets.log of the app: lines "me server x,y,z dest ... | geodata g -> drawn d via <way>", "tap -> x,y,z via ...",
# "npc <name> server x,y,z geodata g -> drawn d via <way>" (written by GameView on Android, every 2 s while the player moves).
ADB="$(dirname "$0")/android-sdk/platform-tools/adb.exe"
LOG=$("$ADB" shell "run-as org.l2mobile.client tail -c 60000 files/packets.log" | tr -d '\r')
echo "== last position"
echo "$LOG" | grep -E "^[0-9:]+ me server" | tail -3 | cut -c1-230
echo "== last taps"
echo "$LOG" | grep -E "^[0-9:]+ tap" | tail -5 | cut -c1-200
echo "== NPC created lately"
echo "$LOG" | grep -E "^[0-9:]+ npc" | tail -12 | cut -c1-200
if [ -n "$1" ]; then "$ADB" exec-out screencap -p > "$1" && echo "screenshot: $1"; fi
