#!/usr/bin/env bash
# render_finals.sh: final stills, CPU Cycles, 1920x1080, 384 spp adaptive + OIDN (CPU)
cd "$(dirname "$0")/.."
B=${BLENDER:-$(command -v blender || echo /Applications/Blender.app/Contents/MacOS/Blender)}
r() { echo "== $1"; $B -b keystone.blend -P build/render_still.py -- "$2" 2>&1 | grep -E "KS_RENDER|Error|Traceback"; }
r hero   '{"action":"KS_idle","frame":0,"camera":"CAM_hero","out":"//renders/keystone-hero.png"}'
r brace  '{"action":"KS_brace_charge_pulse","frame":100,"camera":"CAM_brace","out":"//renders/keystone-brace.png"}'
r pulse  '{"action":"KS_brace_charge_pulse","frame":110,"camera":"CAM_pulse","out":"//renders/keystone-pulse.png"}'
r escape '{"action":"KS_escape_burn","frame":72,"camera":"CAM_escape","out":"//renders/keystone-escape.png"}'
r detail '{"action":"KS_brace_charge_pulse","frame":100,"camera":"CAM_detail","out":"//renders/keystone-detail.png","pose":{"shoulder_1":[-55,0,-8],"forearm_1":[-5,0,0],"wrist_1":[55,0,-10],"upper_1":[0,-20,0]},"props":{"burn":0.45}}'
