# run.sh <generator> <seed> <framework>, any number of times: random crashes, and whether each named value is the null one
set -u; t=$(cygpath -m "$RUNNER_TEMP" 2>/dev/null || echo "$RUNNER_TEMP")/fz; py=$(command -v python3 || command -v python); $py probe/fuzz/patch.py
cli="dotnet src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll"
while [ $# -ge 3 ]; do g=$1; s=$2; f=$3; shift 3; rm -rf "$t"; mkdir -p "$t"; echo "== $g $s $f $SECONDS"
$py probe/fuzz/$g.py $s 300 corpus/DumpMiner.CrashPrograms/Shapes/FuzzShapes.cs "$t/k.json"
dotnet build corpus/DumpMiner.Corpus -c Release --no-restore -f $f -v q -p:TreatWarningsAsErrors=false -p:LangVersion=preview -p:RunAnalyzers=false -p:EnforceCodeStyleInBuild=false > "$t/build.txt" 2>&1 || { grep " error " "$t/build.txt" | sort -u | head -5 | cut -c1-300; continue; }
j=
for m in release debug optimized hot; do
dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$t/c" --framework $f --scenario crash-shapes-$m > "$t/gen.txt" 2>&1 || head -5 "$t/gen.txt" | cut -c1-300
for d in dump dump.mini; do c=crash-shapes-$m.$f; [ -f "$t/c/$c/$d.dmp" ] || { echo "no $d of $m"; continue; }; mkdir -p "$t/e/$c"; cp "$t/c/$c/labels.json" "$t/e/$c/"; mv "$t/c/$c/$d.dmp" "$t/e/$c/dump.dmp"
$cli eval "$t/e" --format json > "$t/$m.$d.json" 2> "$t/err.txt"; $py probe/fuzz/ev.py "$t/$m.$d.json" "$t/k.json" "$g $s $f $m $d" | cut -c1-600; j="$j $t/$m.$d.json"; rm -r "$t/e"; done; rm -r "$t/c"; done
$py probe/fuzz/samex.py "$t/k.json" $j | cut -c1-600; done; echo "end $SECONDS"
