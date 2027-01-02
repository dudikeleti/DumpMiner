D="dotnet src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll"
for x in large-hash-tables:net10.0 large-hash-tables:net8.0 generic-static-caches:net48 logged-exceptions:net48 deadlock:net48 report-in-progress:net10.0; do
  s=${x%:*}; f=${x#*:}
  dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$RUNNER_TEMP/s" --framework $f --scenario $s > "$RUNNER_TEMP/g.txt" 2>&1 || cut -c1-200 "$RUNNER_TEMP/g.txt" | tail -5
  P="$RUNNER_TEMP/s/$s.$f/dump.dmp"
  echo "######## $x"
  $D threads "$P" --offline 2>/dev/null | cut -c1-200 | head -40
  for t in $($D threads "$P" --offline --format json 2>/dev/null | jq -r '.threadList[]|select(.managedThreadId!=null)|.managedThreadId'); do $D stack "$P" --thread $t --offline 2>/dev/null | cut -c1-180 | grep -v "^$" | head -45; done
done
