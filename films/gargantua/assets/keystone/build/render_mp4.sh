#!/usr/bin/env bash
# render_mp4.sh: KS_brace_charge_pulse frames 0-143 (6 s @ 24 fps), 960x540, CPU Cycles -> H.264
cd "$(dirname "$0")/.."
B=${BLENDER:-$(command -v blender || echo /Applications/Blender.app/Contents/MacOS/Blender)}
mkdir -p renders/frames_brace
$B -b keystone.blend -P build/render_still.py -- \
  '{"action":"KS_brace_charge_pulse","frame":0,"anim":[0,143],"camera":"CAM_mp4","res":[960,540],"pct":100,"samples":128,"adaptive_threshold":0.02,"out":"//renders/frames_brace/f_####"}' \
  2>&1 | grep -E "KS_RENDER|Error|Traceback"
${FFMPEG:-ffmpeg} -y -loglevel error -framerate 24 -start_number 0 -i renders/frames_brace/f_%04d.png \
  -c:v libx264 -pix_fmt yuv420p -crf 16 -preset slow -movflags +faststart renders/keystone-brace.mp4
ls -l renders/keystone-brace.mp4
