# throws.sh: whether each thread that throws gets its registers from ThrowRegisters, in the dumps of crash programs
cli=src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll
tests=tests/DumpMiner.Corpus.Tests/bin/Release/net11.0/DumpMiner.Corpus.Tests.dll
for round in 1 2 3 4; do
  out="$RUNNER_TEMP/c$round"
  a=(); for s in crash-programs crash-comparisons crash-usages crash-shapes; do for k in debug release optimized hot; do a+=(--scenario $s-$k); done; done
  for s in crashed-debug-order-discount crashed-optimized-report-mailer-guard crashed-release-batch-number; do a+=(--scenario $s); done
  dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$out" --framework net10.0 "${a[@]}" > "$RUNNER_TEMP/gen.txt" 2>&1 || tail -5 "$RUNNER_TEMP/gen.txt" | cut -c1-200
  for d in "$out"/*/dump.dmp; do
    n=$(basename "$(dirname "$d")")
    THROWDIAG=1 dotnet $cli analyze "$d" --rule DM0003 --json > "$RUNNER_TEMP/r.json" 2> "$RUNNER_TEMP/r.err"; x=$?
    echo "R$round $n exit $x before $(grep -c 'THROW before' "$RUNNER_TEMP/r.err") onlynow $(grep -c 'THROW ONLY' "$RUNNER_TEMP/r.err") $(grep 'THROW frames' "$RUNNER_TEMP/r.err" | tail -1) $(grep -oE 'analysis engine[^.]*' "$RUNNER_TEMP/r.json" "$RUNNER_TEMP/r.err" | head -1 | cut -c1-120)"
    grep -E 'THROW ONLY|now False|context-equal False' "$RUNNER_TEMP/r.err" | sort -u | head -6 | cut -c1-400
    [ $round = 1 ] && grep 'THROW before' "$RUNNER_TEMP/r.err" | head -1 | cut -c1-400
  done
  DUMPMINER_CORPUS="$out" dotnet $tests -class "*.ThreadWalkTests" > "$RUNNER_TEMP/t.txt" 2>&1; echo "R$round tests exit $? $(grep -E 'Total:' "$RUNNER_TEMP/t.txt" | tail -1 | cut -c1-200)"
  dotnet $cli eval "$out" --json > "$RUNNER_TEMP/e.json" 2> "$RUNNER_TEMP/e.err"; echo "R$round eval exit $? $(grep -c 'analysis engine' "$RUNNER_TEMP/e.json") engine errors"
  rm -r "$out"
done
ls ~/Library/Logs/DiagnosticReports 2>/dev/null | head
