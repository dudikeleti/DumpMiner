# run.sh <framework> <i/n> <seconds per dump> <seed>: a part of the corpus asked about random addresses, by 4 processes at once; what ends one is asked again under gdb
export T=$RUNNER_TEMP S=$3 E=$4 A=$RUNNER_TEMP/a/DumpMiner.Corpus.Tests.dll
dotnet build probe/ask -c Release -o "$T/a" -v q 2>&1 | grep -E " error |Warn|Elapsed" | head -3
(sudo apt-get update > /dev/null 2>&1; sudo apt-get install -y gdb 2>&1 | tail -1); dotnet tool install -g dotnet-symbol > /dev/null 2>&1; export PATH=$PATH:$HOME/.dotnet/tools
dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$T/c" --framework $1 --part $2 2>&1 | grep -c "^ok"
one() {
  d=$1; n=$(basename $(dirname $d)); o=$T/o.$n; timeout 900 dotnet $A $d $S $E > $o 2>&1; x=$?
  { echo "== $n exit $x $([ $x = 0 ] || cat $d.at) $(grep -a "^asked\|^   " $o | tr '\n' ' ' | cut -c1-300)"; [ $x = 0 ] || tail -3 $o | cut -c1-200; } >> $T/sum.txt
  [ $x = 0 ] || { echo "$d $(cat $d.at)"; } >> $T/dead.txt
}
export -f one; find $T/c -name "dump*.dmp" | xargs -P4 -I{} bash -c 'one {}'
sort $T/sum.txt | cut -c1-400
l=$(find $HOME/.dotnet /usr/share/dotnet -name libmscordaccore.so 2>/dev/null); for q in $l; do dotnet-symbol --symbols $q > /dev/null 2>&1; done
[ -f $T/dead.txt ] || exit 0
while read -r d what at rest; do echo "=== $d $what $at $rest"; dotnet $A $d show $at 2>&1 | head -40 | cut -c1-330
  for k in 1 2; do timeout 300 gdb -batch -ex "set pagination off" -ex "set print thread-events off" -ex "handle SIGSEGV stop nopass" -ex "handle SIGUSR1 SIGRTMIN SIG34 SIG35 SIG36 nostop noprint pass" -ex run -ex "bt 14" -ex "info registers rip rax rdi rsi rdx rcx" -ex "x/6i \$rip" --args dotnet $A $d $what $at 2>&1 | grep -av "^\[\|^warning\|^Reading\|debuginfod" | cut -c1-260 | tail -90; done
done < $T/dead.txt
