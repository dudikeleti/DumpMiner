#!/bin/bash
# hold.sh <framework> <seconds> <scenario>: makes one dump again and again and runs the tests that say what its threads run
f=$1; T=$RUNNER_TEMP; end=$((SECONDS+$2)); n=0; failed=0
while [ $SECONDS -lt $end ] && [ $failed -lt 6 ]; do n=$((n+1))
  dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$T/t" --framework $f --scenario $3 > /dev/null
  DUMPMINER_CORPUS="$T/t" dotnet test --project tests/DumpMiner.Corpus.Tests --no-build --configuration Release --filter-class "*.StackReportTests" --filter-class "*.HashCollisionsTests" --filter-class "*.CorpusLabelTests" --filter-class "*.GcStopPointTests" > "$T/c0.txt" 2>&1 || { failed=$((failed+1)); echo "## round $n"; sed 's/\x1b\[[0-9;]*m//g' "$T/c0.txt" | grep -a -A9 "^failed " | cut -c1-900
    dotnet "$T/l/DumpMiner.Corpus.Tests.dll" run "$T/t/$3.$f/dump.dmp" 0 2>&1 | cut -c1-600 | head -30
    dotnet src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll stack "$T/t/$3.$f/dump.dmp" -t 4 2>&1 | cut -c1-300 | head -60; }
  rm -r "$T/t"
done
echo "$n rounds, $failed failed"; tail -8 "$T/c0.txt" | cut -c1-200
