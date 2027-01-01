#!/bin/bash
# two.sh <rounds>: dumps of .NET 8 on Windows that do not tell who called native code, or which method a slot leads to
T=$RUNNER_TEMP; export PROBEDIAG=1 DUMPMINER_CORPUS="$T/t"; bad=0
for n in $(seq $1); do
  dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$T/t" --framework net8.0 --scenario finalizer-short-call --scenario colliding-struct-keys > "$T/g.txt" 2>&1 || tail -3 "$T/g.txt"
  dotnet tests/DumpMiner.Corpus.Tests/bin/Release/net11.0/DumpMiner.Corpus.Tests.dll -method "*.The_caller_of_native_code_is_not_said*" -method "*.Each_slot_of_a_type*" > "$T/c0.txt" 2>&1; r=$?
  sed 's/\x1b\[[0-9;]*m//g' "$T/c0.txt" > "$T/c.txt"
  echo "## round $n exit $r $(grep -a 'Total:' "$T/c.txt" | cut -c1-160)"
  if [ $r != 0 ] || [ $n = 1 ]; then grep -a -E "DIAG|FAIL|Failure|Expected|Actual|Value:|Item:" "$T/c.txt" | cut -c1-900 | head -40; fi
  [ $r = 0 ] || bad=$((bad+1))
  rm -r "$T/t"
done
echo "$bad of $1 rounds failed"
