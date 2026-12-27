# run.sh <framework> <scenario> <rule> <findings> <seconds>: makes the dump again and again, and shows what is there when a finding is missing
set -u; f=$1; s=$2; r=$3; k=$4; end=$((SECONDS+$5)); n=0; miss=0; t=$(cygpath -m "$RUNNER_TEMP" 2>/dev/null || echo "$RUNNER_TEMP")/rep
cli="dotnet src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll"
while [ $SECONDS -lt $end ] && [ $miss -lt 3 ]; do n=$((n+1)); rm -rf "$t"
dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$t" --framework $f --scenario $s > "$RUNNER_TEMP/gen.txt" 2>&1 || head -5 "$RUNNER_TEMP/gen.txt"
d=$t/$s.$f/dump.dmp; $cli analyze "$d" --rule $r --format json > "$RUNNER_TEMP/a.json"; c=$(jq '.findings|length' "$RUNNER_TEMP/a.json" | tr -d '\r')
[ "$c" = $k ] && continue; miss=$((miss+1)); echo "#### $s.$f $n: $c findings"; jq -c .facts "$t/$s.$f/labels.json" | cut -c1-900; jq -r '.findings[].message.text' "$RUNNER_TEMP/a.json" | cut -c1-600; jq -c '.rules[]?|{ruleId,outcome,message,exactMessage,notable,reasonCode}' "$RUNNER_TEMP/a.json" | cut -c1-900
if [ $r = DM0003 ]; then for i in $(jq -r '.facts.circles[-1].threads[].managedThreadId' "$t/$s.$f/labels.json" | tr -d '\r'); do echo "## thread $i"; $cli stack "$d" --thread $i | cut -c1-260 | head -40; done; $cli locks "$d" | cut -c1-260 | head -60; $cli threads "$d" | cut -c1-220 | head -120
else $cli retained "$d" --top 25 | cut -c1-260 | head -70; for x in Surveys.Fix[] Surveys.Batch Surveys.Sheet; do echo "## $x"; $cli objects "$d" --type "DumpMiner.Corpus.Scenarios.$x" --top 3 | tee "$RUNNER_TEMP/o.txt" | cut -c1-200 | head -12; for a in $(grep -oE "^\| 0x[0-9a-f]+" "$RUNNER_TEMP/o.txt" | cut -c3- | head -3); do $cli roots "$d" $a | cut -c1-240 | head -40; done; done; fi
done; echo "#### $s.$f: $n dumps, $miss with a finding less"
