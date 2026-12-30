# look2.sh <framework> <mode> <type.method:debug method>...: what the finder saw of some of the corpus's own shapes, whole, in a minidump and with little code
set -u; t=$(cygpath -m "$RUNNER_TEMP" 2>/dev/null || echo "$RUNNER_TEMP")/lk; f=$1; m=$2; shift 2; c=crash-shapes-$m.$f; mkdir -p "$t"
for i in 1 2; do dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$t/c$i" --framework $f --scenario crash-shapes-$m 2>&1 | cut -c1-200; done
cp -r probe/fuzz/dbgsrc/. src/; dotnet build src/DumpMiner.Cli -c Release --no-restore -v q -p:RunAnalyzers=false -p:EnforceCodeStyleInBuild=false -p:TreatWarningsAsErrors=false 2>&1 | grep " error " | sort -u | head -3 | cut -c1-300
for i in 1 2; do for d in dump dump.mini; do mkdir -p "$t/e/$c"; cp "$t/c$i/$c/labels.json" "$t/e/$c/"; cp "$t/c$i/$c/$d.dmp" "$t/e/$c/dump.dmp"
for p in "$@"; do echo "#### $i $f $m $d $p"; ONLY=${p%%:*} DMDBG4=${p#*:} dotnet src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll eval "$t/e" --format json 2>&1 > "$t/o.json" | tr -d '\r' | sed "s/^crash-[a-z.0-9-]*: //;s/DumpMiner.CrashPrograms.Shapes.//g" | awk '!s[$0]++' | cut -c1-1500 | head -200
python -I -c "
import json,sys
for x in json.load(open(sys.argv[1],encoding='utf-8'))['cases'][0]['crashes']:
    if x['program'].endswith(sys.argv[2]): print({k:x[k] for k in x if k in('program','verdict','expression','originFound','unexpected')})" "$t/o.json" "${p%%:*}"; done; rm -r "$t/e"; done; done
