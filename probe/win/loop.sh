#!/bin/bash
# loop.sh <framework> <seconds>: makes the same two dumps again and again, and shows those that lack what names an inner exception's cause or the method that a thread runs
f=$1; T=$RUNNER_TEMP; end=$((SECONDS+$2)); n=0; unnamed=0; empty=0; lost=0; diffs=0
g() { dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$T/t" --framework $f --scenario "$@" > /dev/null; }
w() { echo "## round $n: $1 $2"; dotnet "$T/l/DumpMiner.Corpus.Tests.dll" $1 "$T/t/$2.$f/dump.dmp" $3 2>&1 | cut -c1-2500; }
# The tests that say what a thread runs, on a dump that lacks what tells it.
checks=0; failed=0
c() { checks=$((checks+1)); DUMPMINER_CORPUS="$T/t" dotnet test --project tests/DumpMiner.Corpus.Tests --no-build --configuration Release --filter-class "*.HashCollisionsTests" --filter-class "*.CorpusLabelTests" --filter-class "*.StackReportTests" --filter-class "*.ThreadRuleTests" --filter-class "*.GcStopPointTests" > "$T/c0.txt" 2>&1; r=$?; sed 's/\x1b\[[0-9;]*m//g' "$T/c0.txt" > "$T/c.txt"; [ $r = 0 ] || { failed=$((failed+1)); grep -a -A9 "^failed " "$T/c.txt" | cut -c1-400 | head -60; tail -5 "$T/c.txt" | cut -c1-300; }; grep -a "^ *\(total\|failed\|succeeded\|skipped\):" "$T/c.txt" | tr '\n' ' '; echo; }
while [ $SECONDS -lt $end ] && [ $lost -lt 4 ] && [ $checks -lt ${3:-12} ]; do n=$((n+1))
  if [ $unnamed -lt 3 ]; then g failed-tasks-crash
    dotnet src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll analyze "$T/t/failed-tasks-crash.$f/dump.dmp" --rule DM0001 2>/dev/null | grep -q "Label: invoice.Payer was null" || { unnamed=$((unnamed+1)); w inner failed-tasks-crash; }
  fi
  g colliding-struct-keys; w run colliding-struct-keys 0 > "$T/x.txt"
  if grep -q LOST "$T/x.txt"; then lost=$((lost+1)); cat "$T/x.txt"; elif grep -q EMPTY "$T/x.txt"; then empty=$((empty+1)); [ $empty -gt 4 ] || cat "$T/x.txt"; fi
  if [ $checks -lt 12 ] && grep -q "LOST\|EMPTY" "$T/x.txt"; then c; fi
  [ $diffs -ge 4 ] || { w maps colliding-struct-keys > "$T/m.txt"; ! grep -q DIFF "$T/m.txt" || { diffs=$((diffs+1)); cat "$T/m.txt"; }; }
  rm -r "$T/t"
done
echo "$n rounds: $unnamed without a name, $empty empty, $lost lost, $diffs with another map, $failed of $checks failed the tests"
[ $failed = 0 ]
