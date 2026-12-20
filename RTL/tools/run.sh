#!/bin/bash
# Run a command so that it cannot hurt the Julia job that shares this machine (PID 979047, 16 threads, ~35 GB):
#   - in its own cgroup with a hard memory cap (MEM, default 8G) and no swap (SWAP, default 0G: swap it may use on top,
#     only for a run that cannot fit, such as the full chip's placement), so it is killed, not the job;
#   - its OOM score raised to the maximum, so if memory still runs out the kernel picks it first;
#   - at most CPUS cores (default 4): the job keeps 16 of the 32, and other people's runs (e.g. mograph/runs/t3-suites.sh,
#     12 threads) may hold more; check `ps` and lower CPUS if needed;
#   - not started at all if MemAvailable is below MEM plus a 4 GB margin, so that its cap is real headroom, not a
#     promise the machine cannot keep;
#   - its output filtered of anything that looks like a secret before it reaches a log (README rule).
# Usage: tools/run.sh <logfile> <command...>   (never prints the environment)
set -u
log=$1; shift
MEM=${MEM:-8G}; CPUS=${CPUS:-4}; SWAP=${SWAP:-0G}
mkdir -p "$(dirname "$log")"
avail_gb=$(( $(awk '/MemAvailable/ {print $2}' /proc/meminfo) / 1048576 ))
need_gb=$(( ${MEM%G} + 4 ))
if [ "$avail_gb" -lt "$need_gb" ]; then
  echo "run.sh: only ${avail_gb} GB available, need ${need_gb} GB (MEM=$MEM + 4); not starting" | tee "$log" >&2; exit 75
fi
systemd-run --user --scope -q -p MemoryMax=$MEM -p MemorySwapMax=$SWAP -p CPUQuota=$((CPUS*100))% \
  bash -c 'echo 1000 > /proc/self/oom_score_adj; exec "$@"' _ "$@" 2>&1 | grep --line-buffered -v "_KEY\|TOKEN\|setenv\|SECRET\|PASSWORD" > "$log"
exit ${PIPESTATUS[0]}
