# run.sh <generator> <seed> <framework>, any number of times: random crashes, and whether each named value is the null one.
# On Linux also of copies without what the dumps of Windows lack.
set -u; t=$(cygpath -m "$RUNNER_TEMP" 2>/dev/null || echo "$RUNNER_TEMP")/fz; py=$(command -v python3 || command -v python); $py probe/fuzz/patch.py
cli="dotnet src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll"; h=$t.hide
[ "$RUNNER_OS" != Linux ] || dotnet build probe/hide -c Release -o "$h" -v q 2>&1 | grep -E " error |rror\(s\)" | sort -u | head -5
why() { # <dump> <what the evaluation printed> <its errors>: why the rule failed
if grep -q '^!! ' "$2"; then $cli analyze "$1" --rule DM0001 --format json > "$2.json" 2> "$2.err" || true; $py -c "import json,sys; j=json.load(open(sys.argv[1],encoding='utf-8')); print('!! ', j['status'], [(q['ruleId'],q['outcome'],q.get('reasonCode'),q.get('message')) for q in j['rules']], [f.get('confidence') for f in j['findings']][:3])" "$2.json" 2>&1 | tail -1 | cut -c1-900 | sed '/^!! /!s/^/!! /'
{ head -14 "$2.err"; tail -3 "$2.err"; } | cut -c1-300 | sed 's/^/!! err: /'; grep -ah RULEEX "$3" "$2.err" | sort -u | head -3 | cut -c1-2500 | sed 's/^/!! /'; fi; }
saw() { # <folder of one dump> <what the evaluation printed>: what the finder saw where it gave a wrong name, eight times a job and once a round
local w; for w in $(sed -n 's/^ *\(F[0-9]*\) named.*/\1/p' "$2" | head -2); do mkdir -p "$t.saw"; [ "$(ls "$t.saw" | wc -l)" -lt 9 ] && mkdir "$t.saw/$g.$s.$f.$m.$w" 2> /dev/null || continue
while ! mkdir "$t.lock" 2> /dev/null; do sleep 1; done
if [ ! -d "$t.dbg" ]; then git worktree add --detach "$t.dbg" HEAD > /dev/null 2>&1; cp -r probe/fuzz/dbgsrc/. "$t.dbg/src/"; (cd "$t.dbg" && dotnet build src/DumpMiner.Cli -c Release -v q -p:RunAnalyzers=false -p:EnforceCodeStyleInBuild=false -p:TreatWarningsAsErrors=false 2>&1 | grep " error " | sort -u | head -3 | cut -c1-300); fi
rmdir "$t.lock"; echo "SAW $(basename "$1") $g $s $f $m $w"; ONLY=$w DMDBG4= dotnet "$t.dbg/src/DumpMiner.Cli/bin/Release/net11.0/dumpminer.dll" eval "$1" --format json 2>&1 > /dev/null | tr -d '\r' | sed "s/^crash-[a-z.0-9-]*: //;s/DumpMiner.CrashPrograms.Shapes.//g" | awk '!s[$0]++' | cut -c1-900 | head -90 | sed 's/^/SAW /'; done; }
one() { # <dump of the round> <options or none> <tag> [nofile]
d=$t/e_$3; mkdir -p "$d/$c"; cp "$t/c/$c/labels.json" "$d/$c/"
if [ "$2 ${4:-}" = "none " ]; then ln -s "$t/c/$c/$1.dmp" "$d/$c/dump.dmp"; elif [ "$2" = none ]; then cp "$t/c/$c/$1.dmp" "$d/$c/dump.dmp"
elif [ "$2" = mix ]; then cp "$t/c/$c/$1.dmp" "$d/$c/dump.dmp"; p=(2 8 20 45 70 90); o=0; [ $3 = mix ] || o=3; $py probe/fuzz/hr.py "$d/$c/dump.dmp" - plus "$t/c/$c/dump.mini.dmp" $((s + 1000 * o)) ${p[$(((s + o + ${#m} / 2) % 6))]} > "$d.txt" 2>&1 || tail -2 "$d.txt" | cut -c1-300
else dotnet "$h/DumpMiner.Corpus.Tests.dll" "$t/c/$c/$1.dmp" "$d/$c/dump.dmp" $2 > "$d.txt" 2>&1 || tail -5 "$d.txt" | cut -c1-300; fi
[ -z "${4:-}" ] || $py probe/fuzz/nofile.py "$d/$c/dump.dmp"
$cli eval "$d" --format json > "$t/$m.$3.json" 2> "$d.err"; $py probe/fuzz/ev.py "$t/$m.$3.json" "$t/k.json" "$g $s $f $m $3" | cut -c1-600 > "$d.ev"; cat "$d.ev"
why "$d/$c/dump.dmp" "$d.ev" "$d.err"; [ -n "${4:-}" ] || saw "$d" "$d.ev"; rm -r "$d"; }
while [ $# -ge 3 ]; do g=$1; s=$2; f=$3; shift 3; rm -rf "$t"; mkdir -p "$t"; echo "== $g $s $f $SECONDS"
rt=; [ $f != net9.0 ] || { f=net8.0; rt=9; } # the build for .NET 8 on the runtime of .NET 9
gc=0; [ $((s % 2)) = 0 ] || gc=400000 # an odd round collects garbage between the crashes and the dump, also where the processor's cache is large
$py probe/fuzz/$g.py $s 300 corpus/DumpMiner.CrashPrograms/Shapes/FuzzShapes.cs "$t/k.json"
b="-f $f"; [ $f != net11.0-runtime-async ] || b="-f net11.0 -p:RuntimeAsyncBuild=true"; dotnet build corpus/DumpMiner.Corpus -c Release --no-restore $b -v q -p:TreatWarningsAsErrors=false -p:LangVersion=preview -p:RunAnalyzers=false -p:EnforceCodeStyleInBuild=false > "$t/build.txt" 2>&1 || { grep " error " "$t/build.txt" | sort -u | head -5 | cut -c1-300; continue; }
[ -z "$rt" ] || sed -i 's/"version": "8.0.0"/"version": "9.0.0"/' corpus/DumpMiner.Corpus/bin/Release/net8.0/*.runtimeconfig.json
j=
for m in release debug optimized hot; do c=crash-shapes-$m.$f
DOTNET_GCgen0size=$gc DOTNET_DefaultStackSize=40000 dotnet corpus/DumpMiner.Corpus/bin/Release/net11.0/DumpMiner.Corpus.dll generate --out "$t/c" --framework $f --scenario crash-shapes-$m > "$t/gen.txt" 2>&1 || head -5 "$t/gen.txt" | cut -c1-300
[ -z "$rt" ] || echo "runtime $($cli analyze "$t/c/$c/dump.dmp" --rule DM0013 --format json 2> /dev/null | grep '"version"' | sed -n 2p)"
if [ "$RUNNER_OS" = Linux ]; then
[ -f "$t/c/$c/dump.mini.dmp" ] || { echo "no dump of $m"; continue; }
case $f$rt in net8.0) w=code,later;; *) w=code;; esac
one dump none dump > "$t/o1" & one dump.mini none dump.mini > "$t/o2" & one dump $w dump-part > "$t/o3" & wait
one dump.mini $w mini-part > "$t/o4" & one dump.mini $w,cells,fields mini-fields > "$t/o5" & one dump.mini $w,basics mini-basics > "$t/o6" & one dump mix mix > "$t/ob" & wait
one dump $w,il dump-nofile nofile > "$t/o7" & one dump il whole-nofile nofile > "$t/o8" & one dump.mini none mini-nofile nofile > "$t/o9" & one dump.mini $w,maps mini-maps > "$t/oa" & wait
one dump odd dump-odd > "$t/oc" & one dump even dump-even > "$t/od" & one dump.mini odd mini-odd > "$t/oe" & one dump.mini even mini-even > "$t/of" & wait
one dump metaall dump-meta > "$t/og" & one dump.mini metaall mini-meta > "$t/oh" & one dump structs dump-structs > "$t/oi" & one dump mix mix-other > "$t/oj" & wait
case $m in release) n=60;; debug) n=120;; optimized) n=200;; *) n=400;; esac
one dump ${w/code/w:$s:$n} dump-win > "$t/ok" & one dump.mini ${w/code/w:$s:$n} mini-win > "$t/ol" & one dump.mini il mini-il nofile > "$t/om" & one dump.mini $w,il mini-il-part nofile > "$t/on" & wait
b=$((s * 7 + n / 7)); near() { echo "${w/code/f:$((16 + (b + $1 * 14) % 56)):$((8 + b % 52))}"; } # windows that all start as many bytes before the stop
one dump.mini $(near 0) mini-near0 > "$t/op" & one dump.mini $(near 1) mini-near1 > "$t/oq" & one dump.mini $(near 2) mini-near2 > "$t/or" & one dump $(near 3) dump-near > "$t/os" & wait
one dump.mini structs mini-structs > "$t/ot" & one dump.mini todd mini-todd > "$t/ou" & one dump.mini teven mini-teven > "$t/ov" & one dump todd dump-todd > "$t/ow" & wait # without some of the program's types
one dump $(near 1) dump-near1 > "$t/ox" & one dump $(near 2) dump-near2 > "$t/oy" & one dump ${w/code/w:$((s + 5000)):$n} dump-win2 > "$t/oz" & one dump.mini ${w/code/w:$((s + 5000)):$n} mini-win2 > "$t/oza" & wait
tiny=${w/code/f:$((1 + (s * 3 + n / 60) % 15)):$((8 + b % 52))} # hardly any code before the stop
one dump.mini inner mini-inner > "$t/ozj" & one dump inner dump-inner > "$t/ozk" & one dump.mini $w,inner mini-inner-part > "$t/ozl" & wait # without what the code called last before it failed
one dump texts dump-texts > "$t/ozb" & one dump.mini texts mini-texts > "$t/ozc" & one dump $tiny dump-tiny > "$t/ozd" & one dump.mini $tiny mini-tiny > "$t/oze" & wait
one dump maps dump-maps > "$t/ozf" & one dump.mini maps mini-map > "$t/ozg" & one dump basics dump-basics > "$t/ozh" & one dump $w,maps,basics dump-least > "$t/ozi" & wait # all of the code without what tells the statement, or without the table of the basic types
cat "$t"/o[1-9a-z] "$t"/oz[a-l]; for d in mini-inner dump-inner mini-inner-part dump-maps mini-map dump-basics dump-least dump-texts mini-texts dump-tiny mini-tiny dump-near1 dump-near2 dump-win2 mini-win2 mini-structs mini-todd mini-teven dump-todd mini-near0 mini-near1 mini-near2 dump-near mini-il mini-il-part dump-win mini-win dump-meta mini-meta dump-structs mix-other dump-odd dump-even mini-odd mini-even dump mix dump.mini dump-part mini-part mini-fields mini-basics mini-maps dump-nofile whole-nofile mini-nofile; do j="$j $t/$m.$d.json"; done; rm -r "$t/c"; continue; fi
for d in dump dump.mini; do [ -f "$t/c/$c/$d.dmp" ] || { echo "no $d of $m"; continue; }; mkdir -p "$t/e/$c"; cp "$t/c/$c/labels.json" "$t/e/$c/"; mv "$t/c/$c/$d.dmp" "$t/e/$c/dump.dmp"
$cli eval "$t/e" --format json > "$t/$m.$d.json" 2> "$t/err.txt"; $py probe/fuzz/ev.py "$t/$m.$d.json" "$t/k.json" "$g $s $f $m $d" | cut -c1-600 > "$t/ev.txt"; cat "$t/ev.txt"; why "$t/e/$c/dump.dmp" "$t/ev.txt" "$t/err.txt"; saw "$t/e" "$t/ev.txt"; j="$j $t/$m.$d.json"
$py probe/fuzz/nofile.py "$t/e/$c/dump.dmp"; $cli eval "$t/e" --format json > "$t/$m.$d-nofile.json" 2> "$t/err.txt"; $py probe/fuzz/ev.py "$t/$m.$d-nofile.json" "$t/k.json" "$g $s $f $m $d-nofile" | cut -c1-600; j="$j $t/$m.$d-nofile.json"; rm -r "$t/e"; done; rm -r "$t/c"; done
$py probe/fuzz/samex.py "$t/k.json" $j | cut -c1-600; [ ! -f "$t/debug.dump.json" ] || $py probe/fuzz/chainx.py "$t/k.json" "$t/debug.dump.json" $j | cut -c1-500 | head -30; done; echo "end $SECONDS"
