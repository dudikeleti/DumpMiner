# throws.sh: whether each thread that throws gets its registers from ThrowRegisters, in the dumps of crash programs
export THROWDIAG=1
cli=src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll
for round in 1 2 3; do
  for f in net10.0 net11.0; do
    out="$RUNNER_TEMP/c$round.$f"
    a=(); for s in crash-programs crash-comparisons crash-usages; do for k in debug release optimized hot; do a+=(--scenario $s-$k); done; done
    for s in crashed-debug-order-discount crashed-optimized-report-mailer-guard crashed-release-batch-number; do a+=(--scenario $s); done
    [ $round = 1 ] && for k in debug release; do a+=(--scenario crash-shapes-$k); done
    dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$out" --framework $f "${a[@]}" > "$RUNNER_TEMP/gen.txt" 2>&1 || tail -5 "$RUNNER_TEMP/gen.txt" | cut -c1-200
    for d in "$out"/*/dump.dmp; do
      n=$(basename "$(dirname "$d")")
      dotnet $cli analyze "$d" --rule DM0003 --json > "$RUNNER_TEMP/r.json" 2> "$RUNNER_TEMP/r.err"; x=$?
      echo "$round $n exit $x kept $(grep -c 'THROW kept' "$RUNNER_TEMP/r.err") left $(grep -c 'THROW LEFT' "$RUNNER_TEMP/r.err") $(grep 'THROW frames' "$RUNNER_TEMP/r.err" | tail -1) $(grep -oE 'analysis engine[^.]*' "$RUNNER_TEMP/r.json" "$RUNNER_TEMP/r.err" | head -1 | cut -c1-120)"
      grep 'THROW LEFT' "$RUNNER_TEMP/r.err" | sort -u | head -6 | cut -c1-400
    done
    rm -r "$out"
  done
done
ls ~/Library/Logs/DiagnosticReports 2>/dev/null | head
