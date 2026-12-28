# rept.sh <framework> <scenario> <times>: which crash programs the engine does not name, in dump after dump
set -u; t=$(cygpath -m "$RUNNER_TEMP" 2>/dev/null || echo "$RUNNER_TEMP")/rp; py=$(command -v python3 || command -v python); mkdir -p "$t"
for i in $(seq $3); do dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$t/c" --framework $1 --scenario $2 | grep -i error | cut -c1-200
dotnet src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll eval "$t/c" --format json > "$t/$i.json" 2> /dev/null; $py probe/fuzz/progs.py "$t/$i.json" $i; rm -r "$t/c"; done
