# look.sh <generator> <seed> <framework> <mode> <type>...: what the finder saw of some crashes in a minidump
set -u; t=$(cygpath -m "$RUNNER_TEMP" 2>/dev/null || echo "$RUNNER_TEMP")/lk; py=$(command -v python3 || command -v python); $py probe/fuzz/patch.py; mkdir -p "$t"
g=$1; s=$2; f=$3; m=$4; shift 4
$py probe/fuzz/$g.py $s 300 corpus/DumpMiner.CrashPrograms/Shapes/FuzzShapes.cs "$t/k.json"
dotnet build corpus/DumpMiner.Corpus -c Release --no-restore -f $f -v q -p:TreatWarningsAsErrors=false -p:LangVersion=preview -p:RunAnalyzers=false -p:EnforceCodeStyleInBuild=false > "$t/build.txt" 2>&1 || grep " error " "$t/build.txt" | sort -u | head -5 | cut -c1-300
gc=0; [ $((s % 2)) = 0 ] || gc=400000; DOTNET_GCgen0size=$gc DOTNET_DefaultStackSize=40000 dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$t/c" --framework $f --scenario crash-shapes-$m 2>&1 | cut -c1-200
dotnet build probe/values -c Release -o "$t/v" -v q
for p in "$@"; do for d in dump dump.mini; do echo "#### $g $s $f $m $d $p"; ONLY=$p dotnet "$t/v/DumpMiner.Corpus.Tests.dll" "$t/c/crash-shapes-$m.$f/$d.dmp" 2>&1 | tr -d '\r' | cut -c1-900; done; done
rm -r "$t/c"
