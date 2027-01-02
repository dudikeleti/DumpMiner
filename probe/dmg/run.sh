# run.sh <seconds> <framework>...: new dumps and the tests that change dumps, until the time is over
limit=$1; shift
T=tests/DumpMiner.Corpus.Tests/bin/Release/net11.0/DumpMiner.Corpus.Tests.dll
n=0
while [ $SECONDS -lt $limit ]; do
  n=$((n+1))
  for f in "$@"; do
    d="$RUNNER_TEMP/d.$n.$f"
    if [ $f = net48 ]; then s="deadlock deadlock-three-way object-headers memory-shapes event-subscribers-in-use logged-exceptions generic-static-caches"; else s="report-in-progress clock-polling finalizer-short-call deadlock deadlock-three-way large-hash-tables sync-over-async parked-threads timer-leak sleeping-pool finalizer-lock-wait batch-in-progress writer-lock-contention hot-loop generic-static-caches logged-exceptions"; fi
    dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$d" --framework $f --scenario $s > "$RUNNER_TEMP/g.txt" 2>&1 || cut -c1-200 "$RUNNER_TEMP/g.txt" | tail -5
    c=""; for t in HighCpuRuleTests BlockedFinalizerTests NativeUnwindingTests HashChainTests LibraryRepairsTests MethodTableCheckTests HashCollisionsTests ThreadWalkTests FieldRecordsTests DamagedMemoryTests; do c="$c -class *.$t"; done
    set -f
    DUMPMINER_CORPUS="$d" dotnet $T $c > "$RUNNER_TEMP/o.txt" 2>&1
    set +f
    sed 's/\x1b\[[0-9;]*m//g' "$RUNNER_TEMP/o.txt" > "$RUNNER_TEMP/p.txt"
    echo "$n $f $(grep -a 'Total:' "$RUNNER_TEMP/p.txt" | cut -c1-140)"
    grep -a -A14 '\[FAIL\]' "$RUNNER_TEMP/p.txt" | cut -c1-500 | head -60
    [ $n = 1 ] && grep -a -A1 '\[SKIP\]' "$RUNNER_TEMP/p.txt" | grep -A1 "A_thread_with_managed\|The_runtimes_own" | cut -c1-200 | head -8
    rm -r "$d"
  done
done
