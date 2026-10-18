#!/bin/bash
cd "$(dirname "$0")/.." || exit 1
./server/stop-local.sh
ball_result=$?
echo
read -r -p 'Press Return to close this window. ' ball_reply
exit "$ball_result"
