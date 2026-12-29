# progs.sh <framework> <scenario> "<commits>" <type.method>...: what engines of several commits name in the same dump, and what the present one saw of some methods
set -u; t=$(cygpath -m "$RUNNER_TEMP" 2>/dev/null || echo "$RUNNER_TEMP")/pg; py=$(command -v python3 || command -v python); f=$1; s=$2; k=$3; shift 3; r=$PWD; mkdir -p "$t"
cli=src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll
dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$t/c" --framework $f --scenario ${SEQ:-$s} | cut -c1-200
[ -n "${SEQ:-}" ] && { mkdir -p "$t/d"; mv "$t/c/$s.$f" "$t/d/"; rm -r "$t/c"; mv "$t/d" "$t/c"; }
dotnet $cli eval "$t/c" --format json > "$t/now.json" 2> /dev/null; $py probe/fuzz/progs.py "$t/now.json" now
for c in $k; do git fetch -q --depth 1 origin $c; git worktree add -q "$t/$c" $c; cd "$t/$c"; dotnet build src/DumpMiner.Cli -c Release -v q -p:RunAnalyzers=false -p:EnforceCodeStyleInBuild=false 2>&1 | grep " error " | sort -u | head -3 | cut -c1-300
dotnet $cli eval "$t/c" --format json > "$t/$c.json" 2> /dev/null; cd "$r"; $py probe/fuzz/progs.py "$t/$c.json" $c; done
$py probe/fuzz/dbg.py; $py probe/fuzz/dbg12.py; $py probe/fuzz/dbg17.py; $py probe/fuzz/dbg18.py; dotnet build src/DumpMiner.Cli -c Release --no-restore -v q -p:RunAnalyzers=false -p:EnforceCodeStyleInBuild=false -p:TreatWarningsAsErrors=false 2>&1 | grep " error " | sort -u | head -3 | cut -c1-300
for p in "$@"; do n=${p%.*}; echo "#### $p"; DMDBG18="<Run>b__2" DMDBG17=${n##*.} DMDBG12=${n##*.} DMDBG4=$p dotnet $cli eval "$t/c" --format json 2>&1 > /dev/null | tr -d '\r' | cut -c1-3000 | grep -aE "legate|frame|type|pick|place|cand|whole|^at| at |var|passed|made|match|>|[0-9a-f]{11} " | grep -avE "delegate|^[^ ]* *of |System.Action" | awk '!s[$0]++' | head -300; done
