# run.sh <framework> <scenario> <seconds>: makes the dump again and again and shows what is there when a frame holds what no walk of the heap finds
set -u; f=$1; s=$2; end=$((SECONDS+$3)); n=0; miss=0; T=$(cygpath -m "$RUNNER_TEMP" 2>/dev/null || echo "$RUNNER_TEMP")
dotnet build probe/cc -c Release -o "$T/l" -v q 2>&1 | grep -E " error |Elapsed" | sort -u | head -4
while [ $SECONDS -lt $end ] && [ $miss -lt 4 ]; do n=$((n+1))
  dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$T/t" --framework $f --scenario $s > "$T/g.txt" 2>&1 || head -3 "$T/g.txt" | cut -c1-200
  dotnet "$T/l/DumpMiner.Corpus.Tests.dll" "$T/t/$s.$f/dump.dmp" > "$T/c.txt" 2>&1 || { miss=$((miss+1)); echo "#### dump $n"; cut -c1-260 "$T/c.txt" | head -150; }
  [ $((n % 40)) = 0 ] && echo "$n: $(tail -1 "$T/c.txt")"; rm -r "$T/t"
done; echo "$n dumps, $miss with a miss"
