# luck.sh <framework> <scenario> <times> <program> <type.method>: dump after dump, which programs the engine does not name, and what the finder saw of one of them when it was not named
set -u; t=$(cygpath -m "$RUNNER_TEMP" 2>/dev/null || echo "$RUNNER_TEMP")/lk; py=$(command -v python3 || command -v python); mkdir -p "$t"
cp -r src/DumpMiner.Cli/bin/Release/net11.0 "$t/cli"
$py probe/fuzz/dbg.py; $py probe/fuzz/dbg12.py; $py probe/fuzz/dbg17.py; $py probe/fuzz/dbg18.py; dotnet build src/DumpMiner.Cli -c Release --no-restore -v q -p:RunAnalyzers=false -p:EnforceCodeStyleInBuild=false -p:TreatWarningsAsErrors=false 2>&1 | grep " error " | sort -u | head -3 | cut -c1-300
seen=0; ok=0
for i in $(seq $3); do dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$t/c" --framework $1 --scenario $2 | grep -i error | cut -c1-200
dotnet "$t/cli/dumpminer.dll" eval "$t/c" --format json > "$t/$i.json" 2> /dev/null; $py probe/fuzz/progs.py "$t/$i.json" $i
if $py -c "import json,sys; sys.exit(not any(x['program']==sys.argv[2] and x['verdict']!='right' for c in json.load(open(sys.argv[1],encoding='utf-8'))['cases'] for x in c['crashes']))" "$t/$i.json" $4; then w=missed; seen=$((seen+1)); n=$seen; else w=named; ok=$((ok+1)); n=$ok; fi
if [ $n -le 2 ]; then p=$5; m=${p%.*}; echo "#### $w $p"; DMDBG17=${m##*.} DMDBG12=${m##*.} DMDBG11=$p DMDBG4=$p dotnet src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll eval "$t/c" --format json 2>&1 > /dev/null | tr -d '\r' | cut -c1-600 | grep -avE "delegate|^ *of |type System.Action" | awk '!s[$0]++' | head -260; fi
rm -r "$t/c"; done
