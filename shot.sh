#!/usr/bin/env bash
# usage: shot.sh out.png [dialog] [theme] [lang]
OUT=$1; DLG=${2:-}; TH=${3:-light}; LG=${4:-nl}
export DISPLAY=:${SCR_D:-77}
pgrep -f "Xvfb :${SCR_D:-77} " >/dev/null || (Xvfb :${SCR_D:-77} -screen 0 ${SCR:-1320x860x24} >/dev/null 2>&1 &) ; sleep 1
ARGS="--shot x --theme $TH --lang $LG"; [ -n "$DLG" ] && ARGS="$ARGS --dialog $DLG"
mono out/stack42-PartitionManager.exe $ARGS >/tmp/mono-run.log 2>&1 &
PID=$!; sleep ${WAIT:-6}
import -window root "$OUT"; kill $PID 2>/dev/null; sleep 0.5; kill -9 $PID 2>/dev/null
true
