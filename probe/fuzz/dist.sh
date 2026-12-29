# dist.sh <framework> <minutes> <kinds> <scenario>...: dump after dump, how many crashes of each kind the engine names in the heap dump (heap) and the minidump (mini)
set -u; t=$(cygpath -m "$RUNNER_TEMP" 2>/dev/null || echo "$RUNNER_TEMP")/ds; py=$(command -v python3 || command -v python); mkdir -p "$t"; f=$1; end=$((SECONDS+$2*60)); kinds=$3; shift 3
[ "$RUNNER_OS" = Windows ] && o=w || o=u; n=0
while [ $SECONDS -lt $end ]; do n=$((n+1)); for s in "$@"; do [ $SECONDS -lt $end ] || break
dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$t/c" --framework $f --scenario $s | grep -i error | cut -c1-200
for k in $kinds; do d=$t/$k/$s.$f; mkdir -p "$d"; cp "$t/c/$s.$f/labels.json" "$d/"; [ $k = mini ] && mv "$t/c/$s.$f/dump.mini.dmp" "$d/dump.dmp" || mv "$t/c/$s.$f/dump.dmp" "$d/dump.dmp"
dotnet src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll eval "$t/$k" --format json > "$t/e.json" 2> /dev/null; $py probe/fuzz/dist.py "$t/e.json" $f $k $o | tee -a "$t/all.txt"; rm -r "$t/$k"; done; rm -r "$t/c"; done; done
echo "#### rounds $n"; $py - "$t/all.txt" <<'P'
import sys
r = {}
for l in open(sys.argv[1]):
    w = l.split(); r.setdefault((w[1], w[2], w[3]), []).append((int(w[5]), int(w[7]), int(w[9]), float(w[11]), float(w[12])))
for k, v in sorted(r.items()):
    a, b, n = sorted(x[0] for x in v), sorted(x[1] for x in v), v[0][2]
    print('sum', *k, 'dumps', len(v), 'of', n, 'right', a[0], a[len(a)//2], a[-1], 'origin', b[0], b[len(b)//2], b[-1], 'floor', v[0][3], v[0][4], 'least %.2f %.2f' % (a[0]/n, b[0]/n), 'BELOW' if a[0] < v[0][3]*n or b[0] < v[0][4]*n else '')
P
