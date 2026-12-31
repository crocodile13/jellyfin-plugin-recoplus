#!/usr/bin/env bash
# The synthetic library in media/: a tiny video file made with this Jellyfin image's ffmpeg, copied for each movie and
# each episode. Usage: library.sh <jellyfin image>
set -euo pipefail
HERE="$(dirname "$0")"
"$HERE/fetch.sh" pull "$1"
docker run --rm --entrypoint /usr/lib/jellyfin-ffmpeg/ffmpeg -v "$PWD/media:/m" "$1" -loglevel error \
  -f lavfi -i testsrc=duration=2:size=320x240:rate=10 -f lavfi -i anullsrc -shortest -c:v libx264 -c:a aac /m/sample.mkv
python "$HERE/sim.py" layout media media/sample.mkv
rm media/sample.mkv
