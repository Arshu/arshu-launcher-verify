#!/bin/sh
# Double-click in Finder: runs runArshuLauncherVerify.sh beside this file.
cd "$(dirname "$0")" || exit 1
exec sh ./runArshuLauncherVerify.sh "$@"
