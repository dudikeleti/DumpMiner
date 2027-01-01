# left.sh: which throw has no registers from ThrowRegisters in the dumps of the crash shapes
cli=src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll
export THROWDIAG=1
for round in 1 2 3; do
  out="$RUNNER_TEMP/c$round"
  a=(); for k in debug release optimized hot; do a+=(--scenario crash-shapes-$k --scenario crash-shapes-$k-moved); done
  dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$out" --framework net10.0 "${a[@]}" > "$RUNNER_TEMP/gen.txt" 2>&1 || tail -5 "$RUNNER_TEMP/gen.txt" | cut -c1-200
  for d in "$out"/*/dump.dmp; do
    n=$(basename "$(dirname "$d")"); e="$RUNNER_TEMP/r.err"
    dotnet $cli analyze "$d" --json > "$RUNNER_TEMP/r.json" 2> "$e"; x=$?
    echo "R$round $n exit $x $(grep -c 'THROW LEFT' "$e") left, $(grep -c 'THROW SHORT' "$e") short, $(grep -c '^ROOTS' "$e") roots $(grep -oE 'analysis engine[^.]*' "$RUNNER_TEMP/r.json" "$e" | head -1 | cut -c1-120)"
    grep -E 'THROW (threads|first)' "$e" | cut -c1-900 | head -4
    grep -E 'THROW (LEFT|SHORT)' "$e" | sort -u | head -4 | cut -c1-500
    grep -n '^ROOTS.*:False' "$e" | head -3 | cut -c1-300
    grep -E '^ROOTS' "$e" | tail -3 | cut -c1-400
  done
  dotnet $cli eval "$out" --json > "$RUNNER_TEMP/e.json" 2> "$RUNNER_TEMP/e.err"; echo "R$round eval exit $? $(grep -c 'analysis engine' "$RUNNER_TEMP/e.json") engine errors"
  grep -E 'THROW (LEFT|SHORT|threads)' "$RUNNER_TEMP/e.err" | sort | uniq -c | head -20 | cut -c1-400
  rm -r "$out"
done
sleep 15
python3 .github/scripts/crash_reports.py ~/Library/Logs/DiagnosticReports | head -60 | cut -c1-240
