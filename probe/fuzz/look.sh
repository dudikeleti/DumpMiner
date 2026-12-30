# look.sh <generator> <seed> <framework> <mode> <type.method>...: what the finder saw of some crashes, whole and in a minidump
set -u; t=$(cygpath -m "$RUNNER_TEMP" 2>/dev/null || echo "$RUNNER_TEMP")/lk; py=$(command -v python3 || command -v python); $py probe/fuzz/patch.py; mkdir -p "$t"
g=$1; s=$2; f=$3; m=$4; shift 4; c=crash-shapes-$m.$f
$py probe/fuzz/$g.py $s 300 corpus/DumpMiner.CrashPrograms/Shapes/FuzzShapes.cs "$t/k.json"
dotnet build corpus/DumpMiner.Corpus -c Release --no-restore -f $f -v q -p:TreatWarningsAsErrors=false -p:LangVersion=preview -p:RunAnalyzers=false -p:EnforceCodeStyleInBuild=false > "$t/build.txt" 2>&1 || grep " error " "$t/build.txt" | sort -u | head -5 | cut -c1-300
gc=0; [ $((s % 2)) = 0 ] || gc=400000; DOTNET_GCgen0size=$gc DOTNET_DefaultStackSize=40000 dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$t/c" --framework $f --scenario crash-shapes-$m 2>&1 | cut -c1-200
cp -r probe/fuzz/dbgsrc/. src/; dotnet build src/DumpMiner.Cli -c Release --no-restore -v q -p:RunAnalyzers=false -p:EnforceCodeStyleInBuild=false -p:TreatWarningsAsErrors=false 2>&1 | grep " error " | sort -u | head -3 | cut -c1-300
h=$t/hide; dotnet build probe/hide -c Release -o "$h" -v q 2>&1 | grep " error " | head -3 | cut -c1-300; w=code; [ $f != net8.0 ] || w=code,later
for d in dump dump.mini part; do mkdir -p "$t/e/$c"; cp "$t/c/$c/labels.json" "$t/e/$c/"
if [ $d = part ]; then dotnet "$h/DumpMiner.Corpus.Tests.dll" "$t/c/$c/dump.mini.dmp" "$t/e/$c/dump.dmp" $w 2>&1 | head -3 | cut -c1-200; else cp "$t/c/$c/$d.dmp" "$t/e/$c/dump.dmp"; fi
for p in "$@"; do echo "#### $g $s $f $m $d $p"; ONLY=${p%%:*} DMDBG4=${p#*:} dotnet src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll eval "$t/e" --format json 2>&1 > "$t/o.json" | tr -d '\r' | sed "s/^crash-[a-z.0-9-]*: //;s/DumpMiner.CrashPrograms.Shapes.//g" | grep -v "Contradicts origin" | awk '!s[$0]++'  | cut -c1-1500 | head -200; $py probe/fuzz/ev.py "$t/o.json" "$t/k.json" "$g $s $f $m $d" | cut -c1-300; done; rm -r "$t/e"; done
