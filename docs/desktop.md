# The desktop app

The desktop app shows DumpMiner's analysis to people: open a dump, watch the
rules run, read the verdict and the evidence behind each claim. It runs three
kinds of process, as [ADR 0017](adr/0017-desktop-shell-tauri-with-dotnet-host.md)
decided:

| Process | What it does |
|---|---|
| Shell | A small [Tauri](https://tauri.app) program in Rust. It opens the window with the operating system's web view, shows the page, offers the native file dialog and drag and drop, starts the host, and passes lines between the page and the host without changing them. It only checks that what the page sends is one line under a size limit. |
| Host | `dumpminer host`, a hidden command of the command-line tool. It serves the page over the protocol below and holds all of the app's logic outside the page: opening dumps, analyses with partial reports when an engine fails, comparisons and AI explanations. |
| Engine | `dumpminer engine`, one per open dump, as in the [engine protocol](engine.md). A dump that crashes or hangs the runtime's DAC ends only its own engine. |

The installers ship one self-contained `dumpminer`, which is the host, the
engine and the command-line tool, so one .NET runtime is on disk
([Installers and releases](#installers-and-releases)).

The host, the shell and a first page are in place: open a dump, follow its
checks, read the verdict. Where this page says what the page does beyond that,
it states what it must do. While a dump opens and its checks run, a line under
the status counts the seconds, names the check that runs now and for how long
it has run, and that check reads Running in the list, so that a slow check reads
apart from a stuck one: the engine runs the checks one at a time, those that
read the stacks first and each group in the order of their IDs, so the check
that runs is the first without a result.

The report reads from the verdict down. The verdict sentence is the report's own
text; the words in it that cite evidence open that evidence in a side panel, and
Escape returns to the word. What follows the lead's sentence, such as why a
likely cause is not proven, is a paragraph of its own below it. The line above
says which app the dump is of, when it was written, and how much of the heap the
dump holds, counting dead objects and free space, as against the live objects the
Heap tab counts and the memory the Memory tab counts. Every switch between a
graph and a list shows what it switches before it. Below it, the findings follow the report's links from
cause to effect, each with the first sentence of its rule's description, what
to do about it and when it can be wrong, from the rule catalog's `whatToDo` and
`whenItCanBeWrong`, or for a fact worth knowing from its `fact` where the rule
has one (the first finding's advice open unless it is a fact, the rest folded),
and the way into its evidence. A lead the checks could not prove is marked as one, never
as a cause. Then come the checks that could not decide, grouped by reason, since
their problems are not ruled out, and the checks that ruled their problem out,
each with its reason. Last, the report says how to use it elsewhere: the
`dumpminer analyze <dump> --json` command that writes the same report, with the
same IDs, and the MCP tools an AI agent reads it with, and copies the command or
the report itself as JSON. All text from the dump is shown as text: the page never
turns it into markup.

Every finding carries one label, whether it leads or not: a cause the checks
proved is a root cause, any other cause is a likely cause, not proven, and a
finding that is only worth knowing says so; each also gives its confidence, and
the other findings follow in the order the lead is chosen by, causes first, then
by confidence and severity. When the lead is only a fact worth knowing, the page
leads with that fact, as one to check, and its confidence is the certainty of its
measurement. The status line under the dump's name says Done only when every
check ran. Otherwise it says what ended the analysis, the user, the time limit or
the analysis engine, what was found and how many of the checks it ran did not finish; or how many
checks need a full dump, or could not decide; or that the dump could not be
analysed. An analysis the user stopped or the time limit cut off offers to
analyse the dump again with a time limit chosen from 30 minutes, the default, 1,
2, 4 or 8 hours. One whose engine stopped offers to analyse it again without the
check that ran when it stopped, and the new report names that check as left out,
whose problem is not ruled out. When DumpMiner could not read the dump's .NET
runtime, the tabs that read the dump through it are disabled, with one line that
says why, and the report says what can help.

The open screen asks for a dump by its path, or with the file dialog or drag and
drop in the app, and says which kind of dump to take: a full dump for
everything DumpMiner checks, since a minidump or triage dump can diagnose a crash
but not a hang or a memory problem. It stays while the dump opens, which can be
stopped. A path that names no dump keeps the open screen and the path as typed,
with the host's message under it: for a folder, that it is a folder, with the
dumps in it (the `dumpsIn` method) to open with one press.

Once the analysis has ended, a Memory tab sits next to the report. Its first
visit measures the dump twice, in turn, since the host runs one request at a
time on a dump: where the process's memory goes (the `memory` method), then what
keeps the managed heap's objects alive (the `retained` method, which walks the
heap and can take a while on a large dump). The first part draws the memory as
one bar split into its categories, largest first, each always in the same
color, with each share printed where it fits, then lists each category
of committed memory in the same order and colors, with what it is made of; native memory that
nothing else accounts for says how much of it holds data, since a native leak
shows up there while the .NET heap stays small, and the share of the process's
private memory the Report gives it, which the memory report computes as DM0200
does (`nativeShare`), beside its share of the committed memory, thread stacks say that they are
the room threads set aside for their calls, native threads too, about how much
each, and loaded modules that they are code loaded from files: neither grows
with the data the program keeps. A report that could measure
only part of the memory gives the sum of what it measured, never a process
total; on a minidump, which measures only the parts of the managed heap, the
status says "Partly measured." and the parts are listed, the empty ones as
empty. The second part names the owner that keeps the most alive and its share
of the live heap, then draws the owners as a treemap: each a rectangle as large
as the bytes it keeps alive, inside the owner that holds it, beside that owner's
own objects and what owners not listed keep alive through it. What the other owners
not listed keep alive has two rectangles, one for what only several roots together
keep alive, so that every live byte is drawn once. Every rectangle
is named, in it or, when it is too small, in a line under the drawing; an
owner at the top also names its root, such as a static field, or says that several
roots keep it, and a name lists the
objects of its type. When one chain of owners keeps nearly everything alive,
the drawing is only as high as the chain's names, rather than a block inside
a block. The bar's parts, the list's bars and the treemap are drawn in colors of
the data, never in the blue of what can be pressed. A switch lists each owner under the owner that
holds it instead, with the limits the list was cut at. Either part can fail without the other, and a stop
keeps what was measured.

A Compare tab compares the dump with other dumps of the same process, written
minutes apart, to find what grows (the `diff` method). It lists the other dumps
in the folder of the dump (the `dumpsBeside` method), each with when its file was
written, to add with one press; the user can also add a dump by path, or with the
file dialog in the app, which opens in that folder. Until a second dump is listed
it says only what to add, as there is no order to tell yet. When every dump records when
it was written, as Windows minidumps do, the list keeps them in that order, oldest
first, and says so when the user moves one out of it; otherwise it lists them by
when their files were written, when those tell every file apart to the second, or
else by their names, numbers counted as numbers, says which, and keeps the user's
order once they move one, saying when their file times disagree with it, as a hint
only, since copying a file changes its time. A name does not say when a dump was
taken, so dumps listed by name are compared only once the user moves one or
confirms the order. The list also says when the dumps are
of different apps. Each added dump opens in an engine of its own when it is
added, so a path that is no dump is refused at once; it closes when it is removed or the report is left.
Only an open dump says how much of its heap it holds, so a dump that `diff`
would leave out (the `notCompared` of `open`), one that does not hold the whole
managed heap, such as a minidump, or was written during a garbage collection,
is closed again at once and not listed: where the folder offers it, it says
there why it cannot be compared and what helps, in place of its button. The
result leads with the diff's verdict, gives each dump its letter and live heap,
then draws each chain of owners that grew from each dump to the next, which says
what keeps the growth alive, and then each type that did, as a small chart of its number of objects, or on a switch its bytes, in each
dump from zero, the charts of a list on one scale so that their heights compare.
Objects come first: in bytes a few large arrays flatten every other line, while
counts show what grows together. A chain is named from its root through every
step to its end, where the objects pile up, as the verdict names it, with the
types on it that grew in the heap, so the owners of one leak are one chart, not
one per step. Each chart gives its value in every dump and what changed in bytes and in
objects; a chart whose rise would look flat on the shared scale is drawn to its
own, which it says in its caption and at the top of its plot; a type's
name goes to its objects in the dump of the report. Another switch lists every
type and owner instead, with their bytes and counts in each dump. Those that changed without growing are
folded, since in a leak a few grow and many move a little. The expert view gives the SOS commands that
read the same on each dump, to compare by hand. A dump that was not compared, and dumps
of different processes, are named as such. A change to the list after a
comparison marks its result as no longer matching, and clears why the last dump
was not added.

Four more tabs explore the dump itself, as `dumpminer threads`, `locks`,
`threadpool`, `timers`, `async`,
`types`, `objects`, `object`, `roots`, `referrers`, `whatif`, `exceptions`, `finalizer`,
`handles`, `segments`, `strings`, `sync-blocks`, `verify-heap`, `out-of-memory`, `query`,
`compare-objects`, `stack`, `modules`, `method`, `decompile`, `metadata` and `usages` do. Threads draws the locks that threads wait for as
graphs of who waits for whom: an arrow from the threads that wait for a lock to
the thread that holds it, labelled with the object locked and the text of its first text field, such as a Name, each thread's box naming the locks it holds that others wait for, threads that wait for
each other in a cycle as a red loop, and the threads that wait for one lock and
hold none in one box, and in the expert view each thread's OS thread; a switch lists the same locks as a table, which
names each lock's object by that text too, and in the expert view where the runtime keeps each lock (the
object's header, a sync block or a `System.Threading.Lock`), its sync block's index and address, MonitorHeld,
recursion and waiters as SOS's `syncblk <index>` shows them, the holder's runtime Thread object and OS thread,
and the `System.Threading.Lock` behind a monitor on .NET 11. Then it lists
every live thread's stack, grouped by identical stack, with the program's own
code marked, each thread's name and what it is for (the main thread, the
finalizer, a thread-pool worker and the like), and how many threads of the
process never ran .NET code; the expert view adds a table of every thread, as
SOS's `clrthreads` lists them, sorted by any column. A thread gone to shows its
own stack, as `stack` reads it: in the expert view headed by its row of that
table, each frame's method with its parameters' types, its source line and
the call it is in, and in the expert view its IL offset, its arguments and locals with their values
there, shown under the program's own frames and a press away under the others,
and the objects each frame keeps alive, with a note under the frame the thread
runs when it stopped where the runtime does not report that frame exactly. A
thread with an exception offers Run again in a sandbox, which runs only when
the user asks, as [`reproduce`](cli.md#reproduce-dump) does: whether a frame of the
program throws the dump's exception again, and for each frame which
arguments the dump holds and which were guessed, and what its rerun did, with
its IL offset and the tier of its code in the expert view; then what the sandbox kept the reruns from, or, where
no sandbox can be made, that no frame ran and why. A rerun shows that it runs
and can be stopped. Above the threads, links lead to three more lists, which
Ctrl K reaches too. Thread pool says in one sentence how many work items wait,
how many of the workers are busy and how far the pool can grow, groups the
waiting work items by the method they run, names the pool's threads by what they
do, and lists the work items a page at a time; the expert view adds the counters
under the names SOS's `threadpool -wi` prints, the queues, and each item's
address, type, delegate, target and state. Timers groups the timers by what they
call, a `System.Timers.Timer` by its `Elapsed` handler, and says how often each
fires; the expert view lists each as `timerinfo` does, with its list, due time,
period, state and target. Async calls follows each chain of awaits that has not
completed from what is awaited out to its callers and to any thread that blocks
on it, chains that wait alike together; the expert view lists each chain as
`dumpasync` does, with each frame's method table, state, status and flags and
what it awaits, and a switch adds the chains of tasks alone, as
`dumpasync --tasks` does. The chains keep the numbers `dumpasync --tasks` gives
them either way. Every address goes to its object, every thread to its
stack, and every method the runtime names to its code. Heap lists the live objects by type,
or the dead ones or all of them, of the whole heap or one part of it, each with the
live and dead objects and the free space it holds, and why SOS's `-live` can count
fewer; the expert view lists them by method table with its module, as SOS
`dumpheap -stat` does. Queries offers the [heap queries](heap-queries.md) that come with
DumpMiner, each with what it finds and a form for what can be changed: the type is
picked from the types of the dump by any part of its name, the field from the fields
its objects have, with what each holds, on through the objects it references, and
an enum's value from its names; the form says what is still to fill in. The answer
counts the objects that match, says how many were left out because they are of a derived
type or could not be read, lists what holds them, and the objects or the values they
are grouped by, each of which lists its objects. It says so when the form was changed after it, and the expert view gives the
`dumpminer query` command that asks the same. A type's objects offer the queries that
ask about a type, with it filled in. A type lists its objects, a page at a time, with the same
choices; its other lists are the text kept more than once with the bytes its extra
copies take, the sync block table (expert view only), a check of the heap for
corruption, as SOS's `verifyheap`, and the allocations that failed for lack of
memory, as SOS's `analyzeoom`; an object shows its type's module,
the exception it is with the stack it was thrown through, which thread holds
its lock and its hash code, the methods a delegate calls, each with the object
it calls the method on or binds a static method to, or why it is not named, its
fields, with why a struct's fields are not listed, its array elements or its
text (a decimal, DateTime, DateTimeOffset, TimeSpan, Guid or nullable it holds
read as one value, its fields as the runtime keeps them only in the expert
view, and an array of structs as one table with a column for each field), and on
request the roots that keep it alive, each with the chain of references from
the root (a thread's stack counts as one root, with the slots of its frames that
lead to the object listed under it), and what it keeps alive: the bytes and objects that freeing it would
free, and the object or root that alone holds it; and from a chain, what a fix
would free: the heap measured without its root or one of its fields, as
`whatif` measures it, with what would still keep the most alive, which can be
cut too.
The same switch shows an object's memory layout: its bytes from the header
slot in front of its address, a pointer's bytes to a row, each byte colored by
what it holds (the runtime's own bytes, values, references or padding) and each
part named beside its first byte; the fields of a struct held inline are
underlined, to show that a struct lives inside what holds it, and an array or a
string shows its length, its elements or characters and what lies between. The
arrow keys walk the parts in address order, and the part reached is described
below the map: its bytes and offsets, its value and what it means. A number's
bytes are shown twice, as memory holds them and turned around as the number
reads, little-endian, each byte under its offset in both rows. The header
word is described bit by bit, each run of bits named as the runtime that wrote
the dump lays it out (.NET 7.0.11 and later, .NET Core 3.0 to 7.0.10, or .NET
Framework and .NET Core up to 2.2), with its value: the thread that holds a thin
lock and how many times it entered, the hash code, the sync block index, whether
the finalizer was suppressed, and for a string on .NET Framework what the
runtime noted of its characters. Each of its 32 bits can be chosen, with the
mouse or the arrow keys: the bit's mask, its place in its byte, the byte marked
in the map and in both rows of bytes, and its run's row in the table. A sync
block index leads to its entry, as SOS `syncblk` reads it: who holds the lock and
how many times, who waits to take it and who is in `Monitor.Wait`, the hash code
and the `System.Threading.Lock` or interop data. An
array shows its length, the 4 bytes after it that 64-bit leaves unused, and for
an array of several dimensions or one whose index starts at another number
(`T[*]`) a table of each dimension's length, lower bound and indexes, with the
formula that finds element `[a][b]` in storage. A byte of an element chooses
it, and the buttons below step through them: its indexes, its bytes, its value,
and for a struct its fields, placed from the array's address. A string's
characters step the same way, one UTF-16 code unit at a time; a surrogate pair
is explained with the character it makes. Where the heap rounds an object's size
up, the view says by how many bytes. The
expert view writes offsets in hexadecimal, as SOS does, the address of each
part, each field by the name metadata stores (`<Name>k__BackingField`), and the
names, masks and shifts `syncblk.h` gives the bits. The view opens on the details,
as before; the layout is there for whoever asks for it.
A reference that points inside an object, as a `ref` local, an `in`, `out` or
`ref` argument or a `Span<T>` does, says on the thread's stack which byte it
points to, and links there: the layout opens with that byte outlined, its part
described first, and what such an interior pointer means to the garbage
collector. An address inside an object typed in the palette (Ctrl K) opens the
same way.
What the runtime keeps of a type, which an object's details link to and its
method table's address opens from the palette, shows the method table byte by
byte, as the runtime that wrote the dump lays it out: the garbage collector's
descriptor in front of it, which says where the type's objects hold references,
each member of the fixed part with its bytes and value, and the flags bit by
bit, each bit with its mask and what its run says, as on a header word. Below
them are the tests by which the runtime tells an array, a string, a struct and an
interface, each with the bits it reads and its answer, and the base size added
up from its pieces. A struct is also drawn wherever it is stored, its first byte
in one column: in a box after the header and the method table pointer, in an
array after its length, and in a field of what holds it, with each field's
offset from each address; a ref struct only in a field or a local, and a
`Nullable<T>` never in a box of its own. The expert view names the members and
the bits as `methodtable.h` does, and gives the SOS commands `dumpmt`, `dq` and
`dumpvc`.
A switch draws an object as a graph of references instead: the object, what it
references, and on request what references it and the chains from the roots that
keep it alive, which it also says in words: each root and the objects on its way,
with what each delegate on it is to its event; a delegate's box says so too, the
event or one subscriber, in place of its address outside the expert view. Until the roots are searched, the
words above the graph say what it does not show yet: what keeps the object alive,
or, once a box shows what references it, the chain above its top box. A line under the graph says what
the fields of .NET's own delegates that label its arrows hold, and the expert view
gives the SOS commands for the box picked and its roots. Any box can show what references it and what it references, 20 at
a time, so the graph grows both ways from the object; each arrow is labelled
with the field or element that holds the reference, and each box goes to its
object's own view. A graph wider than the page's column takes the width of the
window; each gap between columns is as wide as its labels, and the boxes narrow to
fit, so a chain from a static field through four objects to what the last one
references shows whole at 1440 pixels. One wider still keeps the box picked in view,
the chains from their start once they are drawn, as far as the object, and says which boxes lie
out of view on each side, with a button that shows them. Two objects compare side by side, as `compare-objects` compares them:
their types and sizes, whether they are equal, and the fields, elements or
characters that differ; an object offers it, and Ctrl K takes two addresses.
Heap also lists the exceptions on the heap, live or garbage, with
where each was thrown; the finalizer queue, drawn as its parts lie in memory,
with why a ready object is f-reachable and the place in which the finalizer
thread takes each one; the GC handles, each of which shows its slot in the
handle table and the blocks of its segment by type; and the heap's
segments. An object saves to a file in a folder the user chooses: a string's
text, the elements of an array of numbers, or the object as the heap stores
it. Code shows a method, from any managed frame of a stack, a call in another
method's code, a throw site or a typed address, as C# made by a decompiler,
as IL with its exception handlers and local variables, as native code
grouped by the IL it was compiled from, with the frame's instruction marked
(the frame says the call it waits in, and in the expert view the IL offset and
the native address of that call),
and with what the runtime keeps of that code (the JIT tab): each version
tiered compilation made, with the one the frame runs marked, the prolog and
epilogs, also those of handlers, where the GC information is and where it
lets a garbage collection stop the code, and the exception handlers as compiled, with those whose code the frame is in marked;
a type's C# opens from its objects, and in C# the types the code uses and
the methods it calls open their own code. Code also finds the code that sets and
uses a field, a property or the result of a method, as `usages` does: what each
method stores there, which code creates an object and leaves the field null, and
which code uses the value without a check. Each place opens its method's C# with
the line marked, and says its source line. A field's name leads there from an
object, a type's members and a token, and any member can be named; the finding of a
crash on a missing value lists the first of those places. Under the C#, the assemblies the
decompiler read on this machine because the process had not loaded them are
listed with their version, the version the reference asks for, why the module
needs each, the file and the types each forwards to another assembly, among
them those the module names. Modules lists the loaded .NET assemblies
and native modules, and the modules the runtime lists without an image, and
saves their files, all of them or those a filter shows, into a folder the
user chooses; on Linux and macOS it lists the native libraries apart, with
their version and, in the Expert view, build ID. A .NET module's types list its assembly, the assemblies it
references and whether the process loaded them, and its types a page at a
time with whether the runtime loaded each; a type lists its declaration,
attributes, layout and members, and a member method opens in Code: its IL
and native code when it was compiled, its C# otherwise. Every address, type,
thread, method and module these views and
the report's evidence show goes to its own view, and back and forward (the
buttons, Alt ← and Alt →, ⌘ [ and ⌘ ] on a Mac, or the mouse's buttons)
return through the places visited. A report whose checks found nothing, or
could not decide, points to these views, since the checks find only the
problems they know. The host runs one long request at a time on a dump, such as
the analysis or a measure of the heap, so a view that waits says what it reads
and can be stopped; threads, stacks, locks, objects and code do not wait for a
long request (see [the host protocol](#the-host-protocol)). Each view's answer is
kept until the dump is closed.

The page is written for someone who has never used a debugger. The Expert view
switch in the header, which the app remembers and whose tooltip lists what it
shows, adds what a debugger user looks for: object addresses, OS
thread IDs, stack, path and owner signatures, every frame of a stack unfolded,
in each piece of evidence the SOS commands that show the same in dotnet-dump
or WinDbg, and the data as DumpMiner stores it: each finding's ID and the
finding with its evidence as the JSON the command-line tool writes, the memory's
categories to the byte with the totals and where in the dump they were read,
with `maddress -summary` and `eeheap -gc`, each owner's own objects' size, a
struct's fields beside its value, and the domains' loader heaps unfolded. A
count of objects lists the first of them, each opening its object, and a count
the explorer lists one by one, such as the thread pool's queued work items, the
timers, the async calls, the finalization queue or the large object heap's free
space, leads to that list. Each check's rule ID, such as DM0003, matters only
outside the app (`analyze --rule`, SARIF, the [rule pages](rules/README.md)), so
the plain view shows it beside the check only when "Show check IDs" is on in
Settings, which says so and remembers the choice; the expert view shows it
either way. Settings also chooses the theme: Follow Windows (Follow
macOS on a Mac, Follow the system on Linux), the default, shows Folio while the
system is light and Graphite while it is dark; or Folio, Graphite, Darkroom or
Petrol always. Folio is light: white pages on manila panels, for daylight and
screen sharing, with headings in Schibsted Grotesk. Graphite is a neutral
charcoal, the lightest of the three darks, which keeps the hues of charts true,
with white ink and headings in IBM Plex Sans. Darkroom is the darkest, a warm
brown-black with low glare for long nights, with cream ink and headings in
Newsreader. Petrol is a deep teal with ice-pale ink, on which the cause stands
out most, set wholly in Atkinson Hyperlegible Next, whose I, l and 1, and O and
0, never look alike. The three darks keep their surfaces, links, text and the
cause's card apart, so that each is known by itself on any screen. Text is IBM Plex Sans in the other three, code is always IBM
Plex Mono, and every font comes with the app. In every theme the same color
means the same thing: a blue of the theme's own what can be pressed, vermilion the cause, and a
yellow mark the names an AI answer cites, apart from a warning's colors.
DumpMiner's own failures, such as a request that failed or a path that is not
a dump, are drawn in ink with a mark before the words, never in vermilion,
which is kept for what the dump shows. Charts
take six colors of the theme's own, none near cobalt or vermilion, which stay
apart for readers who see red and green, or blue and yellow, alike. Code
takes few colors, each set by the theme and none near cobalt, vermilion or the AI's yellow:
strings, numbers and the names a declaration defines, with punctuation,
comments and addresses dimmed and keywords in the color of text. C# is read by
a small lexer of what the decompiler writes; IL and native code are colored by
the columns the engine sends, a call that opens its method is a link, and so is a name in C# that opens
its code, underlined in the color of punctuation so that the code keeps its
colors; the frame's line takes the cause's wash with a mark in the gutter, in the
IL and native code and in the C#, where it is the line the decompiler made of the
frame's IL, a lock statement for the call that takes its lock. Text
reads at 4.5:1 on every surface, and the outlines of fields and switches at
3:1; in a Windows contrast theme, a line or the system's highlight shows what a
fill shows otherwise. Each window shows the theme from its first paint, a choice reaches the key
window at once, and the title bars and the windows' background before the page
paints follow it: the shell keeps the last look in `look.json` in the app's
configuration folder for the next start.

When the dump lacks the code of the program's own assemblies and their files are
not on this computer, as for a dump that another computer wrote, the report names
the files under its verdict and offers to choose the folder that holds them; the
dump is then opened and analysed again with it
([A dump from another computer](dump-access.md#a-dump-from-another-computer)).

Settings also choose, from a closed list, where the host downloads what a dump
needs and this machine lacks, the runtime's DAC and the runtime's own module
images ([Opening dumps](dump-access.md)): Microsoft's public symbol server, the
default; the organization's server, then Microsoft's; only the organization's
server; or nothing from the network. The organization's server must have an
HTTPS address, or HTTP on this machine, with no user name in it; the page and
the shell both check it before a host starts with it. The shell passes the
choice as the command-line tool's `--symbol-server` options, in that order, or
`--offline`. Because they apply to every dump a host opens, another choice
starts the host again: at once while no dump is open, else once the dump on
screen is closed or another one opens; until then Settings say which servers
are in use and when the choice takes over. A dump not analysed because its DAC
could not be had offers to analyse it again and to choose the symbol server.

Ctrl K (⌘ K on a
Mac), or the Go to button, opens a palette: a few letters of a view, a piece of
evidence, a setting, or a thread, type or module the explorer has read, and
Enter goes there. An address or a metadata token typed or pasted there is
looked up as `whatis` does once the typing stops: the palette says what it is
(an object or a field inside one, a method table, a method descriptor, native
code, a module, a thread's stack, a GC handle, a loader heap, or what a token
names in each module), and Enter opens the view that shows it: a method's code,
a type's members, or for any other token what its row holds, a signature
decoded or a string, with links to the definitions it names. For an address it
also offers Read the memory at it: the view of the process's memory there, as
`read` reads it. That view says in one line what is at the address and how much
of the range the dump holds, and the bytes; the expert view shows the range as WinDbg's `db`,
`dw`, `dd`, `dq` or `dps` prints it, picked from that list, with the bytes as
ASCII, or one pointer a row with what it points to, which goes to the view of
that object, method, module or thread, and the bytes the dump does not hold, as
`??`, with why. Buttons move to the previous and next 256 bytes, and the range
saves to a file as an object does. An object's Raw bytes, in the expert view,
open it at the header word in front of the object, with the object's bytes
marked; a frame's stack pointer and the stack address of a frame's argument or
local open it too. In the IL of a
method, the listing opens and closes each protected block and handler as IL
assembly does, a clause's range in the list of handlers marks its blocks in the
listing, and a handler of the native code leads to the IL clause it was
compiled from. The expert view adds the method body's header and clauses as the
module stores them, each instruction's token, and the bytes of signatures. Evidence opened from it gives focus back to the dump's heading when it
closes.

AI help, off until the user turns it on in the header, is a language model that
answers questions about the dump in a panel, Ask AI. It is experimental: the
panel and the settings say so, with the
[measured results](investigate.md#measured-results). The rules still decide: the
verdict and the findings never change, and every statement of the model is
checked against the results it cites. The header says whether AI help can answer
now: on, off, checking, not answering, no key or no model, from the same check
of the chosen place that the settings show; the settings always name the model
that would answer, also while the place cannot list its models, and the Ask AI
panel says what is wrong before a question is asked, with a way to check again
and to the settings. After a failed or stopped question, the panel says how many
of the results DumpMiner read reached the model. The model is Ollama on this machine by
default, OpenAI, or, under Advanced, another server on this machine with an
OpenAI-compatible API (LM Studio, vLLM, llama.cpp). Another hosted service, or a
server on another machine, is for the command-line tool, which can name the
variable that holds its key.

Ask AI, a button beside Go to once the analysis has ended, opens a panel beside
the views, or below them in a narrow window. A question is about what is on
screen, an object, a type's objects, a thread or a module, or about the whole
dump; the panel offers a few questions for each and a field for one's own. In the
report, Explain this verdict and Explain this finding ask it about the lead
finding or that finding: what it rests on, whether it holds, and what to do. The
host's `ask` method has the model answer it as
[`dumpminer investigate --question`](investigate.md) does: from the report on
screen, with the tools the MCP server gives an agent, on the dump's own engine,
and with every statement checked against the results it cites. The panel shows
each tool call as it runs, with the model's reason for it, then the answer, the
statements grouped as facts, conclusions and suggestions, each with the results it rests on, the rejected
ones folded away, what to capture next time when the dump cannot tell, and what
was sent. What the check found in the results an accepted statement cites, an
object, a type, a thread or a module, links to its view. While the next question
follows the conversation, the latest answer leads on. Below it, Keep investigating
lists the questions the model suggests asking next, each asked at once about its
place, and up to six places the answer names, of which the one chosen is what the
next question is about. Why?, beside its summary and each accepted statement,
asks next which results support that statement, quoting it, and has the model
read more of the dump if they do not settle it. The next question
follows the conversation, with its model and privacy settings, until the user
starts a new one, the AI settings change, or a question fails or is stopped; the
panel says which it will do. When a conversation runs out of room, a question
goes on in a new one with what the evidence check accepted of the earlier
answers and the results they cite, and says so. A model on this machine reads everything the tools
show, exception messages, file paths and the text of strings, since nothing
leaves the machine. Before a conversation's first question goes to OpenAI, the
user sees exactly what the first request sends and chooses what else may go; the
results the model then asks for, and the follow-up questions, go with the same
choices without another preview, as the preview says, and What was sent lists
them all.

The settings ask the chosen place what it has and say so: whether Ollama runs and
the models it has, the chat models the other server serves, or, for OpenAI,
whether a key is set and the chat models OpenAI lists for it, or why OpenAI
refused it. The model is picked from that list, the tested one first, and never
typed. When Ollama lacks the model DumpMiner was tested with, the settings offer
to download it, with its size and the download's progress. The OpenAI key is typed
in a window of its own and kept in the system's credential store: Windows
Credential Manager, the macOS keychain, or on Linux a Secret Service keyring such
as GNOME Keyring. The settings and that window say which key the app uses: the
saved one, or else `OPENAI_API_KEY` from the app's environment, which still works.

## The host protocol

The page and the host speak [JSON-RPC 2.0](https://www.jsonrpc.org/specification),
one UTF-8 JSON object per line, on the host's standard input and output; the host
writes logs, and its engines' standard error, to its own standard error. The rules
are the engine protocol's: a reader ignores notifications and properties it does
not know, the host rejects a parameter it does not know with -32602, a request is
cancelled with `$/cancelRequest`, and a response is matched to its request by `id`,
not by order. An `id` may be used again once its response has arrived. Requests
on different dumps run at the same time; requests on one dump run one after
another, except the quick ones: `modules`, `threads`, `locks`, `sync-blocks`,
`out-of-memory`, `stack`, `handles`, `finalizer`, `segments`, `threadpool`,
`timers`, `object` without `retained`, `compare-objects`, `method`, `decompile`,
`metadata`, `usages`, `runtime`, `whatis` and `read-memory`, which read no more than the
stacks stage of an analysis. One that comes while a
long request runs on the dump, such as the heap stage of `analyze`, `types` or
`retained`, goes to a second engine of the dump, which the host starts the first
time it needs one and ends when the dump closes. On an 8.9 GB dump, `threads` sent
while `analyze` walked the heap was answered in 0.4 s instead of after the
analysis, 41 s later. A second engine reads the dump again where it needs to,
and reports in a document's `dump.symbolNotes` only the symbols it looked for
itself.

The page and the host ship together. Send `initialize` first and refuse a host
whose `protocolVersion` is not the one the page was built for.

| Method | Parameters | Result |
|---|---|---|
| `initialize` | none | `hostVersion` (the DumpMiner build), `protocolVersion` (`24`), `schemaVersion` of the documents it returns, and the `methods` it serves. |
| `rules` | none | The [rule catalog](../schemas/1.3/rule-catalog.schema.json) of `dumpminer rules --json`. |
| `open` | `path`: the full path of the dump on this machine; optionally `programFolder`, the full path of a folder on this machine with the program's files ([A dump from another computer](dump-access.md#a-dump-from-another-computer)) | `handle`, which names the dump in later requests; `info`, the [dump information](../schemas/1.3/dump-info.schema.json) of `dumpminer info --json`; and `notCompared`, why `diff` would leave the dump out, known as it opens (`reason`, as `diff`'s `reasonCode`: `no-runtime` or `heap-not-in-dump`; `because`, a clause; `remedy`, a sentence or null), or null when `diff` would compare it. Opening a dump that is open returns its handle, except with a `programFolder` that it was not opened with, which opens it again under a handle of its own. The host finds the dump's DAC as `dumpminer analyze` does, with the options it was started with; the page cannot name a DAC, because a DAC is native code that the engine loads. |
| `analyze` | `handle`, and optionally `rules` (IDs), `maxCost` (`stacks` or `heap`), `timeLimitSeconds` | The [analysis report](analysis-report.md). It is partial when the analysis was cancelled, ran out of time, or its engine crashed. Rules stopped by `$/cancelRequest` have the outcome `cancelled`; rules cut off by the time limit or a crash also say why in `reasonCode` (`time-limit` or `engine-crashed`). |
| `diff` | `handles`: two or more open dumps of one process, oldest first, each once and at most as many as the host keeps open; optionally `owners` (default `true`), `minBytes`, `minCount` and `top`, with the defaults of `dumpminer diff` | The [diff report](../schemas/1.3/diff-report.schema.json) of `dumpminer diff --json`. Each dump's engine measures its heap after that dump's earlier requests, and the engines work at the same time. |
| `explain` | `handle`; optionally `question` (at most 2,000 characters), `findingIds`, `includeExceptionMessages`, `includePaths`, `provider`, `model`, `endpoint`, with the defaults of `dumpminer explain`, and `send` (default `false`) | The [explanation](../schemas/1.3/explanation.schema.json) of `dumpminer explain --json` of the report that the dump's last `analyze` returned, a stopped or partial one too. Without `send` it is what `--dry-run` writes: what would be sent, with nothing sent. The host sends only to a model on this machine or to https://api.openai.com, and reads API keys and its AI defaults from its own environment, as the command-line tool does; no request carries a key. It needs no engine, so it does not wait for the dump's other requests. A model that cannot answer gives an explanation with the status `failed` and the reason in `error`, not a JSON-RPC error. |
| `ask` | `handle` and `question` (at most 2,000 characters); optionally `place` (`kind` and `value`, as `dumpminer investigate --about` takes them), `continue` (default `false`), `maxToolCalls` (0 to 24, default 8), `includePaths`, `includeExceptionMessages`, `includeObjectContents`, `provider`, `model`, `endpoint`, and `send` (default `false`) | The [investigation](../schemas/1.3/investigation.schema.json) of `dumpminer investigate --question --json`, with the [answer](investigate.md#questions) and the places each accepted statement mentions. The model calls the MCP server's tools on the dump's own engine, after the dump's other requests, with the privacy settings given; `analyze_dump` shows the report that the dump's last `analyze` returned, so findings and evidence keep the IDs the page shows. Without `send` it is what `--dry-run` writes, and starts nothing. With `send`, the question starts the dump's conversation, which ends the one before, or with `continue` follows it, with the model and privacy settings it started with: the model sees the earlier questions, their results and its answers. The conversation ends when the dump is closed. One question about a dump at a time; `$/cancelRequest` stops it, and its results go to the next question. The same destinations and keys as `explain`. A model that cannot answer gives an investigation with the status `failed` and the reason in `error`, `resource-limit` when a question does not fit even in a new window. |
| `models` | optionally `provider` (`ollama` or `openai`) and `endpoint`, as for `explain` | What the provider has, so the page offers names that exist: `provider`, `endpoint`, `isLocal`, `apiKeyVariable`, `apiKeyFound`, `apiKeySource` (where the key came from, such as `the key saved in DumpMiner`; never the key), and `models`, each with `name`, `sizeBytes` and `recommended`, the models DumpMiner was tested with first. For Ollama these are the models it has that complete text; for an OpenAI-compatible API, the chat models it lists, without embedding, speech, image and dated snapshot models. A provider that cannot be asked, or a key that is missing or refused, is reported in `error`, an error detail with `ai-unavailable`, `ai-not-configured` or `ai-request-failed`, not as a JSON-RPC error. The same destinations as `explain`. |
| `pullModel` | `model`: only the default Ollama model, `qwen3.5:9b` | `{}` once Ollama has it, after `pullModel/progress` notifications. It downloads into the Ollama of the host's environment; any other model is refused, so a page cannot fill the disk. Cancelled with `$/cancelRequest`; Ollama keeps what it downloaded, so a download asked again resumes. A failure is `ai-unavailable` or `ai-request-failed`, with Ollama's reason. |
| `saveModules` | `handle`, `folder`: the full path of a folder on this machine the user chose; optionally `imageBases`, the `imageBase` of each module to write as the module report lists it, or `names`, parts of the file names of the modules to write (all when both are empty; not both) | The [module report](../schemas/1.3/module-report.schema.json) of `dumpminer modules --extract --json`, whose `extractions` name the files written. They go into a new folder inside `folder`, named after the dump: `<dump>-modules`, or with `-2`, `-3` and so on, so nothing there is replaced. |
| `saveObject` | `handle`, `address`, `folder` as for `saveModules`; optionally `raw` (default `false`) | The [object report](../schemas/1.3/object-report.schema.json) of `dumpminer object --save --json`, whose `saved` names the file written: a string's text as UTF-8, an array of numbers, characters or Booleans as its elements, any other object, or any object with `raw`, as the heap stores it. The file is named after the object's address and type and goes into one folder for the dump inside `folder` (`<dump>-objects`, created on the first save), and never replaces a file. |
| `saveMemory` | `handle`, `address`, `length` (1 to 65536 bytes), `folder` as for `saveModules`; optionally `fillUnreadable` (default `false`) | The [memory read](../schemas/1.3/memory-read-report.schema.json) of `dumpminer read --save --json`, whose `saved` names the file written: the range's bytes exactly as the process held them, in the folder for the dump that `saveObject` uses, named after the address and length, and never replacing a file. A range the dump does not hold whole fails with `invalid-arguments` and writes nothing, unless `fillUnreadable` writes zeros for the missing bytes, which `saved.filledBytes` counts. |
| `dumpsBeside` | `handle` | The other dumps in the folder of the dump: `folder`; `dump`, the dump itself, and `dumps`, the others, each with `path`, `bytes` and `modifiedAt` (when the file was last written, which copying can change), the one written longest ago first; and `truncated`. A file is a dump when its first bytes are a minidump's, a 64-bit ELF core's or a Mach-O core's, whatever its name. It reads the start of at most 2,000 files and lists at most 50 dumps, those written nearest in time to the dump; `truncated` says the folder may hold more. Needs no engine, so it does not wait for the dump's other requests. |
| `dumpsIn` | `folder` (a full path on this machine) | The dumps in the folder: `folder`, `dumps`, each with `path`, `bytes` and `modifiedAt`, the one written last first, and `truncated`. Files are known as dumps as for `dumpsBeside`, and the folders inside it are not read. It reads the start of at most 2,000 files and lists at most 50 dumps, those written last; `truncated` says the folder may hold more. A folder that does not exist fails with `dump-not-found`. |
| `reproduce` | `handle`, `thread` (a managed thread ID; the crash's thread by default), `frame` (only this frame, by its position in the exception's stack trace), `program` and `fixed` (full paths of folders the user chose with builds of the program), `timeLimitSeconds` (default 20, at most 300) | The report of `dumpminer reproduce --json` ([schema](../schemas/1.3/reproduce-report.schema.json)): the program's own frames of the exception, each run again in a sandbox with the arguments, objects and static fields the dump holds, and whether one threw the dump's exception again (see [`reproduce`](cli.md#reproduce-dump)). It runs code from the dump, so the page sends it only when the user asks. Where no sandbox can be made, as on macOS in this version, the frames are read but not run, and `sandbox.unavailable` says why. Each frame's reruns can take up to `timeLimitSeconds`; `$/cancelRequest` ends the rerun that runs. |
| `queries` | none | The [heap queries](heap-queries.md#ready-made-queries) that come with DumpMiner ([schema](../schemas/1.3/query-catalog.schema.json)), as `dumpminer queries --json` lists them. Needs no dump. |
| `readyQuery` | `handle`, `ready` (a query's name), `set` (its parameters, each as `items=5000`, as `query --set` takes them), `skip`, `top`; optionally `group`, one of the groups of the query's answer, whose objects to list | The [heap query report](../schemas/1.3/heap-query-report.schema.json) of `dumpminer query --ready --json`. A parameter that is missing, or a value a field can't have, fails with `invalid-arguments`, whose message says what there is to choose from. |
| `close` | `handle` | `{}`. Ends the dump's engine and forgets its report. |
| `modules`, `threads`, `locks`, `types`, `objects`, `handles`, `finalizer`, `segments`, `strings`, `fields`, `sync-blocks`, `verify-heap`, `out-of-memory`, `exceptions`, `threadpool`, `timers`, `async`, `object`, `compare-objects`, `stack`, `method`, `decompile`, `metadata`, `usages`, `roots`, `referrers`, `retained`, `whatif`, `memory`, `runtime`, `whatis`, `read-memory` | `handle`, and the engine method's parameters | The engine method's document, as the [engine protocol](engine.md) describes it. These only read the dump: `object` and `read-memory` refuse `save`, and the engine's `extract` is not served, since the page must not name the files the host writes; `saveObject`, `saveMemory` and `saveModules` write instead. |

While `analyze` runs, the host sends `analyze/progress` notifications with the
request's `requestId` and the dump's `handle`, and either a rule that completed,
with its `run` and the `findings` it reported, or, at the end of the rules of one
cost, the `stageCost` and the `verdict` so far, so the page can show a first
verdict while the heap rules still run. These properties are parts of the
analysis report; the notification itself has no published schema, because the
page and the host ship together. While `pullModel` runs, the host sends
`pullModel/progress` notifications with the request's `requestId` and a `step`:
Ollama's `status`, and for a download the `part` (a layer), `completedBytes` and
`totalBytes`; the download is the sum of its parts. While `ask` runs, the host
sends `ask/progress` notifications with the request's `requestId`, the dump's
`handle`, and one of `calling` (a tool call that starts: `observationId`,
`origin`, `tool`, `arguments` and the model's `reason`), `called` (the step as
the investigation's `steps` list it, once its result is in) or `asking` (the
number of the request to the model being sent), with the dump's names as the
dump writes them.

The shell adds one message of its own, which the page never sends:
`$/shell/apiKey`, a notification with `token`, `key` and `error`. It gives the
host the OpenAI key saved in the app, tells it that none is saved (`key` null), or
why the saved key could not be read. The shell starts the host with a random
token in `DUMPMINER_SHELL_TOKEN`, which the host takes out of its environment so
its engines do not inherit it, and the host takes a key only from a message that
carries that token; any other such message changes nothing and gets no answer.
A saved key comes before the environment's `OPENAI_API_KEY`. The shell reads the
store only when the page is about to ask OpenAI itself (`models`, or `ask` or
`explain` with `send`), so a person who never chose OpenAI is never asked to unlock it.

The app has no console, so the shell keeps what the host writes to standard
error, its engines' included, in a log: one file per start of the app,
`host-<time>-<process>.log` in the app's log folder
([Troubleshooting](troubleshooting.md#the-apps-log) lists it for each system),
each line led by its time in UTC. The shell keeps the ten newest logs and stops
writing one at 16 MiB. It gives the host the log's path in `DUMPMINER_SHELL_LOG`,
and the host names it in the hint of an `internal-error`, the file to attach to a
report, and of an `engine-crashed`. When the host ends, the shell's exit event
carries the path as `log`, and the page names it with the exit code.

### Errors

A request that cannot be served gets a JSON-RPC error whose `data`, for -32602 and
-32000, is an [error detail](cli.md#errors) with `code`, `message` and `hint`:

| JSON-RPC code | Meaning |
|---|---|
| -32700, -32600 | The line is not JSON, or not a request, or a request with the same `id` is still running. No `data`. |
| -32601 | The host does not serve the method. No `data`. |
| -32602 | The parameters are not valid (`invalid-arguments`): unknown properties, a path that is not a full path on this machine, an engine method's own parameter checks, or an `explain` or `ask` of a dump with no analysis, of a finding the report does not have, or to a model the app does not send to, and an `ask` with a place that is not what its kind names, while another question about the dump is answered, or that continues a conversation that does not exist or with other terms. |
| -32000 | The request failed: `dump-not-found`, `dac-not-found`, `dump-unreadable`, `dump-truncated`, `unknown-handle`, `unknown-rule`, `unknown-object`, `unknown-method`, `unknown-type`, `resource-limit`, `time-limit`, `engine-crashed`, `cancelled` or `internal-error`; `output-not-writable` when `saveModules`, `saveObject` or `saveMemory` cannot write in the folder; `invalid-arguments` when `saveMemory` is asked for a range the dump does not hold whole without `fillUnreadable`; for `explain`, `ai-not-configured` when a hosted model has no name or the host has no key; for `pullModel`, `ai-unavailable` or `ai-request-failed`. |

A request on a dump may work for at most the host's `--call-time-limit`, because
the DAC can loop on a damaged dump. An analysis cut
this way returns the rules that finished. The page sends every `analyze` its
`timeLimitSeconds`, 1800 unless the user chose a longer one, and the shell starts
the host with `--call-time-limit 28800`, as the development relay does unless
`DUMPMINER_HOST_ARGS` names another, so that the longest time limit the page
offers, 8 hours, holds. When the input ends, the host cancels
the requests that still run and ends every engine.

### What the page may not do

The page shows names and messages written by the dumped program, so it must be
safe even if that text got a script into it. It therefore gets no access to files
or processes of its own: it can only ask the host to open a dump by its full path
on this machine. The host refuses network and device paths, which on Windows would
make the machine sign in to another host with the user's credentials, and takes
no DAC or other file from the page. The app's content security policy allows
scripts, styles and fonts only from the app itself and connections only to the
shell, and the page's permissions are only to start and talk to its host, show
the file dialog, learn of dropped files, take the paths of dumps the system
asked the app to open, check for and install an update, give the windows the
theme of their title bars and their background color, open the key window,
and have the shell give the host the saved key
([`capabilities/default.json`](../desktop/src-tauri/capabilities/default.json)).
The page cannot say where an update comes from or skip its signature check.

The same goes for AI help. A script in the page must not be able to send the
report, what the tools read of the dump, or a key, to a server of its choosing, so the host sends only to a model
on this machine or to api.openai.com over HTTPS, checks the endpoints of its own
environment the same way, and takes no key from the page: it sends the key saved
in the app, or else `OPENAI_API_KEY` from its environment, only to
api.openai.com. The page never has the saved key either. It is typed in the key
window, a page of its own ([`key.html`](../desktop/key.html)) that shows nothing
from a dump, and only that window may read whether a key is saved and how it ends,
save it or remove it
([`capabilities/key.json`](../desktop/src-tauri/capabilities/key.json)); the main
window's page is refused those commands. The shell then gives the key to the
host with the token the page never learns, so a script in the page can neither
read the key nor put its own key in its place, which would send what the user
explains to an account the script's author can read. A script could still have
the report sent to OpenAI under the user's key, or posted to a server on this
machine, so turn AI help on only for a model you would send the report and the
dump's contents to anyway.

## Building and running the app

The page is in `desktop/` (React and [React Aria Components](https://react-spectrum.adobe.com/react-aria/),
built with [Vite](https://vite.dev); see [ADR 0019](adr/0019-desktop-page-stack.md)),
and the shell in `desktop/src-tauri/`. The page's types for DumpMiner's documents
are generated from the [published schemas](../schemas) on every build, so the
page reads the same contract as every other consumer.

You need Node.js 22, Rust, and on Linux the
[packages Tauri needs](https://tauri.app/start/prerequisites/#linux)
(`libwebkit2gtk-4.1-dev` and others). Build the host first, then point the app
at it with `DUMPMINER_HOST`; development builds also take host options from
`DUMPMINER_HOST_ARGS`:

```console
$ dotnet build src/DumpMiner.Cli --configuration Release
$ cd desktop
$ npm ci
$ export DUMPMINER_HOST=$PWD/../src/DumpMiner.Cli/bin/Release/net11.0/dumpminer
$ npm run tauri dev
```

`npm run dev` serves the same page to a normal browser at
http://127.0.0.1:5173, where a development relay passes its lines to a host
over HTTP instead of the shell, started with the symbol options the page asks
for, as the shell passes them, and then `DUMPMINER_HOST_ARGS`; the relay serves
only that page and is never part of a build. Released builds take the host only from the app's own files.
`npm run tauri dev` loads the page from that development server without the
content security policy, so check anything the policy affects with a build:
`npm run tauri build -- --debug --no-bundle`.

| Command, in `desktop/` | What it checks |
|---|---|
| `npm run lint`, `npm run typecheck`, `npm run format:check` | ESLint with type information, TypeScript, Prettier. ESLint also fails on a color written anywhere but a theme in `src/themes/`: a hex color, a color function such as `rgb()`, `oklch()`, `color-mix()` or `light-dark()`, or a color's name, in a stylesheet or a string of the page's code. |
| `npm test` | Unit tests of the page's host client and state, with a host played by the test, of the report screen on the golden report: the verdict sentence unchanged, the claims, the order from cause to effect, the source line of the lead's threads in the verdict and of a group of threads in its drawer, with the way to the C# that marks it, or why there is none, and for a lead not about threads the program's methods and fields it names and the handler an event on its path calls, each finding's advice and limits rendered from the catalog's Markdown, and markup in dump text shown as text; and of the memory view on the golden memory and retained reports: the parts in order, the share of the private memory the Report gives native memory, in the expert view every category to the byte with the SOS commands, and each owner's own objects' size, the bar's parts in the list's order, each in its own color in the bar, the legend and the list, a chain of owners that keeps nearly everything drawn as high as the chain, what a partial report could not measure, the owner tree, the treemap's tiles (areas in proportion to their bytes, inside their holders, which they fill, never overlapping, each named in its box or under the drawing), and the measuring order, failures and stops; and of the comparison on the golden diff report (what grew first, drawn as charts of objects or bytes or listed, charts from zero on one scale for a list, a chart that would look flat on it drawn to its own and saying so, one per chain of owners named down to its end with the types on it that grew, with gaps where a dump was not compared, every value and the change in both measures, what only changed folded, dumps not compared, different processes) of the list of dumps (order by the time each dump records, or the user's, dumps listed against that time, different apps, duplicates, a dump the comparison would leave out for its heap or runtime, limit, removal, stops, closing); and of the words for each kind of verdict in the status line, which says Done only when every check ran and otherwise what ended the analysis and how many checks did not finish or need a full dump, one label and confidence for every finding, led or not, in the lead's order, analysing again with a longer time limit or without the check that ran when the engine stopped, and the open screen: the dump to take said once, the path kept while the dump opens, and a path that names no dump, or a folder with the dumps in it, the seconds the dump and the check that runs now have taken, which check runs, the command that writes the same report, quoted for the dump's path, a check that found only an unproven lead, a check that cites another check's finding, what each ruled-out check looks for, and the key to the checks' words, each word shown once, with what the verdict's "not proven" is about, a key to the verdict's kind and the findings' labels and confidence that the page shows, and where a caught exception was caught, with its clause's IL only in the expert view; and of the expert view, off at first, then with addresses, OS thread IDs, signatures, SOS commands, every frame, check and finding IDs and each finding as the report stores it, and the check IDs in the plain view only with their own setting; and of AI help: the settings kept and checked, and the report's Explain buttons only when AI help is on; and of Ask AI: the place on screen a question is about and its suggested questions, a model on this machine asked at once with everything the tools show and one on the internet only after a preview of the latest choices, each tool call as it runs, a follow-up only with the conversation's model and after an answer, failures and stops that end the conversation, and the answer first, with the names it mentions linked, its statements grouped, the rejected ones apart, what to capture when the dump cannot tell, and the model's text shown as text; going on from the latest answer only, and only while the next question follows its conversation, with Why? on its accepted statements, the questions the model suggests asking next, each asked at once about its place, and the places it names to ask about next, a question that went on in a new window with what came along and what can no longer be cited; and of the explorer: the places it goes to and back and forward between them, each query asked once with the page's limits and kept, its failures and stops, the threads in a cycle of locks, the wait-for graphs' cycles, trees and boxes, which never overlap, the reference graph's columns, labels and boxes left out of a chain, and the columns out of view on each side, each view on the golden documents (threads and locks, each thread's roles and name, the expert view's table of every thread and its sorting, a thread's own stack headed by its row of that table, with its IL offsets, source lines, each frame's arguments and locals with their values or why they were not read, and the objects its frames keep alive, its frames run again in a sandbox (the frame that threw the exception again, each frame's arguments held or guessed and its rerun, the sandbox, and a machine with no sandbox said plainly), types, a type's objects, an object's fields, a struct of the base library read as one value from its fields as .NET 11 lays them out, and an array of structs as one table, header, the methods a delegate calls, what keeps it alive and what it keeps alive, saving it, two objects compared, what a fix would free, the exceptions, finalizer queue, handles and segments, the types counted live, dead, by part of the heap and by method table with the SOS commands that count the same, the duplicate strings, the sync block table, the heap check, the allocations that failed for lack of memory and the locks' raw state, the heap queries (a control for every parameter each can take, the comparisons and values each kind of field can have, what is still to fill in, each kind of value in an answer, what an answer left out, and the command that asks the same, quoted for the shell or left out where no quoting is safe), a range of memory in one line and as the expert's grid, with its pointers named and the bytes the dump lacks, modules and saving them, a module's types and a type's members, the thread pool, timers and async calls in words and as SOS lists them, a method's C#, with the names in it that open their code and the line its frame is on marked, or why none is, also a method named by its token, IL, native code and what the runtime keeps of that code), the cuts a chain of references offers, a type's name as the decompiler names it, the palette's views, heap lists, threads, types, modules and addresses, and names that link to their views only inside the views of a dump; and of the themes: each gives a value to every token the page's rules read, and every theme the same tokens, each of the setting's themes given its colors; each theme's colors inside sRGB, its text at 4.5:1 on every surface, wash, highlight and selection it is drawn on, the outlines of controls, the focus ring and the line under what the AI cited at 3:1 on every surface, a warning's wash and what the AI cited 5 apart in OKLab from every surface, the cause's, a warning's and the AI's washes 5 apart from each other, DumpMiner's own errors apart from the cause's colors, and what the AI cited apart from a warning's colors, with each name an accepted answer cites marked, a chart's six colors 25 apart in OKLab from the page, 12 from cobalt and vermilion, with their labels at 4.5:1, and 8 apart from each other, 5 as protanopia, deuteranopia and tritanopia show them, and the colors of code at 4.5:1 on every surface and on the frame's line, 12 apart in OKLab from cobalt, vermilion and the AI's yellow, and strings, numbers and definitions 10 apart from each other, the treemap's steps under ink at 4.5:1, the first 10 apart in OKLab from the page, each 4 from the one before and 12 from cobalt and vermilion, and the three dark themes' surfaces, links, text and washes of links and of the cause 5 apart in OKLab from each other's; and of the C# lexer: the code given back piece by piece, no keyword colored, the names declarations define and none in code, numbers in every form, strings with escapes, verbatim, raw and UTF-8 strings, characters, the code in the holes of interpolated strings apart from their text and format, comments and preprocessor lines; and of the theme setting: the system followed until a theme is chosen, a stored value that is no choice following it, the title bar and background each window gets, also from a background written in OKLCH, and the script before the first paint, the same in both windows and choosing as the page does; and of the symbol server setting: the four choices, the addresses the host takes (HTTPS, or HTTP on this machine, no user name, no spaces, the scheme as the shell compares it), the options each choice passes in order, which servers are in use and when another choice takes over, a stored value that is no choice meaning Microsoft's server, and the options the development relay accepts. |
| `npm run e2e` | The built page in Chromium against a real host: path checks, errors, and with `DUMPMINER_CORPUS` the verdict and every check of corpus dumps, also from an engine that crashes mid-analysis, analysed again without the check that ran then, within the time limit and the grace period from one that hangs, while it hangs the check it waits for marked as running and the seconds on it counted, analysed again with a longer time limit, and from a dump cut short, which is not analysed and says why, with the tabs that read its runtime disabled, as the command-line tool reports them, each with a status line that does not say Done; a folder named as a dump, which keeps the open screen and offers the dumps in it; a host that ends mid-analysis, which the page reports before it starts another; claims that open their evidence and give focus back, a lead that is not shown as a cause, a verdict that says what one dump cannot show and a check that cites another check's finding in its own words, a memory view that names the owner the command-line tool names and whose treemap goes to that owner's objects, read well in both color schemes and by keyboard, the expert view's tooltip, SOS commands, check and finding IDs and a finding as the report stores it, kept after a restart, the check IDs from Settings, with what they are for, the report copied as the JSON the command-line tool writes and the command that writes it, the Ctrl K palette going to a view, to evidence and to a theme, with the theme in use marked, and a comparison of three dumps of a growing process, added out of order and put in order by the times they record or by the user, that shows the command-line tool's `diff` verdict and growing types and owners, drawn with the tool's bytes and counts in every dump and listed, read well in both color schemes and by keyboard, a type drawn going to its objects, and a minidump the folder offers, which the tool's `diff` leaves out, not added and saying why; AI help turned on in the settings, which say what Ask AI reads, after which Explain this verdict asks Ask AI about the lead finding, with a model played by the test that reads the finding and answers with an accepted and a rejected statement; Ask AI with a model played by the test: the panel's place, questions and destination, focus into the panel and back to its button, no sideways scrolling with it open at every width, the model's tool call with its reason after the opening calls, an answer whose threads link to the threads view, a rejected statement, what was sent, a follow-up about the thread on screen that goes after everything the conversation sent, a place the answer names chosen for the next question, Why? on a statement, which quotes it and goes after everything the conversation sent, a question the model suggests asking next, asked at once about the thread it names, while one that names a thread no result shows is dropped, and a stop, after which the next question starts a new conversation; and the preview before a first question goes to OpenAI, here from Explain this verdict, which names the finding, says what leaves this machine, follows the choices, and sends nothing when cancelled; the settings' state of each place, Ollama that does not run and OpenAI without a key, with the steps that set one; and the key window, with the shell played by the test: whether a key is saved, how it ends and which key the app uses, a key with spaces refused, a saved key that closes the window, removal, and a store out of reach; the symbol server chosen in Settings from a closed list, an address the host would refuse refused there without starting the host again, the host started again with the chosen options at once while no dump is open and only after the dump is closed while one is open, with the options the relay passed checked, and the choice kept after a restart; the theme, which follows the system until one is chosen in Settings, which marks it, read well in both color schemes, kept after a restart, set in both windows before the page's scripts run, and reaching the key window at once; each theme's own fonts loaded, and no other theme's, and code in IBM Plex Mono 0.6em a character wide, which the reference graph lays out its labels by. With `DUMPMINER_E2E_EVERY_DUMP=1` it also checks every dump of the corpus, as CI does on Linux and Windows: the command-line tool's report, with its app and the time the dump was written, axe in light and dark with every rule's advice and limits open, no sideways scrolling at 1440, 720 and 400 px, no line of the verdict or of the drawer's heading ending inside a .NET name, every piece of evidence the report cites, opened in its panel and closed again, and the memory view: the command-line tool's `memory` categories as the bar draws them, and the list lists them, and its `retained` owners as the treemap draws them (each with its bytes, inside its holder, whose tiles fill it, each named in its box or under the drawing, and the owners at the top far enough in color from the page to read as fills) and the list lists them, every label of the bar and the treemap fitting, axe in light and dark with every part open, and no sideways scrolling; and the explorer: the command-line tool's `threads`, `locks` (each lock's waiting threads and holder as the wait-for graph draws them, and as its table lists them), `types`, `modules`, and the `objects`, `object` and `roots` of the type with the most bytes, each view checked with axe and for sideways scrolling at every width. The explorer's own tests follow a thread and a lock's object from the evidence and come back with the back and forward keys, go from the types to an object, what keeps it alive and what a fix that cuts its root would free (the tool's `whatif`), open a thread and a module with Ctrl K, and say there what an object's address, a method descriptor and a method's token are and go to them, and read the memory at an address, open a frame's method as the tool's `method` and `decompile` read it, with the names `decompile` links in its C#, a type among them opening its C#, its C# and IL also read well in Darkroom and Petrol, with the frame's line marked in the cause's color, the C#'s on the lock statement whose lock the thread waits for, and follow a call, show a thread's own stack, its source lines and calls without IL offsets outside the expert view, its frames' arguments and locals and the objects its frames keep alive as the tool's `stack` reads them, run the crash thread's frames again only when asked, with the tool's `reproduce` frames, verdict and sandbox, and a delegate's method as `object` reads it, list every thread in the expert view as the tool's `threads` does, sort the list by a column, head a thread's stack with its row and list the stack slots that keep a lock's object alive as the tool's `roots` does, show which thread holds a lock's object, measure what it keeps alive and save it as the tool's `object --retained --save` does, byte for byte, open its raw bytes and show them as bytes and as named pointers as the tool's `read` reads them, saved as `read --save` saves them, byte for byte, read well in both color schemes, at every width and by keyboard, compare the two locked objects as `compare-objects` does, list the exceptions, finalizer queue, handles and segments as the tool's commands do, count the objects of one part of the heap live, dead and by method table, list the duplicate strings, the sync block table, the heap check and the locks' raw state in the expert view, and an allocation that failed for lack of memory, as the tool's `types`, `strings`, `sync-blocks`, `verify-heap`, `locks` and `out-of-memory` report them, follow a crash on a missing value to the code that leaves it null, with the line marked in its C#, and list the code that sets and uses another field as the tool's `usages` finds it, fill in a heap query from the dump's own types, fields and enum names, by a click, by typing and by keyboard, go through two objects to a field, run the command the expert view gives in this system's shell, list the objects of one value, and get the answer the tool's `query` gives each time, with a value the field can't hold told apart from no match, list the thread pool, timers and async calls as the tool's `threadpool`, `timers` and `async` do, a page at a time, a call that many chains lead to counted once, with the SOS commands in the expert view, open each object a count of timers lists, as the tool's `analyze` lists them, and go from that count to the timers, save the modules a filter shows into a new folder, and one module by itself, list a module's types and a type's members as the tool's `metadata` reads them and open a compiled method's code, check every view in both color schemes on two dumps, and on every dump with locks check that the wait-for graph's loop is the deadlock the analysis finds (none for a lock convoy), in both color schemes, by keyboard, and from a thread drawn to its stack, and on two leaks that the reference graph draws the references of the leaking object, what references it and the chains from its roots as the tool's `object`, `referrers` and `roots` report them, with the chains in view from their start as far as the object, and the object in view and the roots a press away when it lies beyond the window, in both color schemes and by keyboard. Every screen gets an accessibility check (axe, and Chrome's own accessibility tree for .NET names read in pieces), and any error in the page's console fails the test. With `DUMPMINER_E2E_SCREENSHOTS` naming an empty folder, each state checked with axe is also saved there as a picture in light and in dark, at every width where the test checks the width, so that the pictures of two builds can be compared pixel by pixel; they show what the dumps hold, so they stay on the machine. |
| `dotnet test tests/DumpMiner.Desktop.Tests`, from the repository root | The host through a real `dumpminer host` process: the protocol, and with `DUMPMINER_CORPUS` the command-line tool's analyses, comparisons and explanation and question previews equal to the command-line tool's, a model on this machine played by the test, questions with their progress and conversations, and stops while a model answers, engines that crash or hang, and 58 truncated or corrupted copies of corpus dumps, on which every request the page sends answers with a result or a structured error and the host outlives them all; the models each place lists, a download of the default Ollama model with its progress and only that model, and the shell's key: used instead of the environment's until it is removed, for `models` and `explain`, taken only with the token, never from a host no shell started, and a store that could not be read reported as the shell says. |
| `cargo clippy`, `cargo test`, in `src-tauri/` | The shell's relay: lines pass both ways unchanged, the page cannot send more than one line or more than 1 MiB at a time, a new page stops the previous host, the key goes to the host with the token it was started with, the page's symbol settings become the command-line tool's options, and a symbol server the host would refuse is refused before it starts. The host's log: its standard error kept line by line with the time, the path in the host's environment and in its exit, one last line once a log is full, and only the ten newest logs kept. The look the page sends, read as the page sends it and kept for the next start, and a kept file that is not one ignored. The key store, on a store played by the test: a key saved, read back and removed, what cannot be a key refused, and failures that name the store and not the key. With `DUMPMINER_TEST_KEY_STORE=1`, as CI sets on Windows and macOS, a key also goes through the system's own store; on Linux that needs a Secret Service, such as GNOME Keyring unlocked in a D-Bus session. |

CI also launches the app on Linux, Windows and macOS, built with the
`smoke-test` feature, which prints what the page shows and exits. The first
launch ends once the page has rendered the open screen, which it does only after
the host answered it through the shell; the second, with
`DUMPMINER_LAUNCH_TEST_DUMP` naming a corpus dump, ends once the page has
analysed that dump, and its verdict and number of checks must match the
command-line tool's report. This shows that the window, the content security
policy, the shell's commands, the host and its engine work together in each
system's web view.

Then [`scripts/measure-launch.py`](../desktop/scripts/measure-launch.py)
launches the same build a few more times and reports, in the job's summary, how
long the page takes to paint after the launch, how much memory the app's
processes hold once idle after an analysis (USS, or the footprint on macOS),
and how long each rule's progress takes from the host to the screen. The page
prints these measurements on the way, and stays idle after the analysis for
`DUMPMINER_LAUNCH_TEST_IDLE_MS` so the script can sample its memory. The
numbers come from a debug build of the shell on a shared runner, so the limits
in [`scripts/launch-budgets.json`](../desktop/scripts/launch-budgets.json) catch
regressions rather than set targets: each is the highest median seen in CI, plus
15% for memory and 30% for time. The job fails when the median memory or the
fastest run's time passes its limit. Idle memory varies by less than 3% between
runs on every system, so it is limited everywhere. Launch times are limited only
on Linux, where the fastest run stayed within 16% in 27 CI jobs. On Windows and
macOS they depend on the machine that runs the job: the same Windows build
launched in 614 ms in one job and 860 ms in the next, whose runner also built the
host over 30% slower, and macOS times vary fourfold. There, times are reported,
not limited, and so is progress everywhere.

## Trying the host

```console
$ dumpminer host
{"jsonrpc":"2.0","id":1,"method":"initialize"}
{"jsonrpc":"2.0","id":1,"result":{"hostVersion":"2.0.0-dev+...","protocolVersion":"24","schemaVersion":"1.3","methods":["initialize","rules","open","analyze","diff","explain","ask","models","pullModel","saveModules","saveObject","saveMemory","dumpsBeside","dumpsIn","reproduce","queries","readyQuery","close","modules","threads","locks","types","objects","handles","finalizer","segments","exceptions","object","compare-objects","stack","method","decompile","metadata","usages","roots","referrers","retained","whatif","memory","runtime","whatis","read-memory","threadpool","timers","async","strings","fields","sync-blocks","verify-heap","out-of-memory"]}}
{"jsonrpc":"2.0","id":2,"method":"open","params":{"path":"/dumps/app.dmp"}}
{"jsonrpc":"2.0","id":2,"result":{"handle":"k2xq-1","info":{"schemaVersion":"1.3","dump":{...}},"notCompared":null}}
```

`dumpminer host` takes the command-line tool's `--offline`, `--symbol-server`,
`--symbol-cache` and `--no-verify-dac-signature`, which apply to every dump it
opens (the app passes `--offline` or `--symbol-server` as Settings say), and:

| Option | Meaning |
|---|---|
| `--max-open-dumps <n>` | How many dumps may be open at once, from 1 to 64; 8 by default. Opening one more closes the dump used least recently that is not busy, and a later request on it fails with `unknown-handle`. |
| `--call-time-limit <seconds>` | How long a request on a dump may work, from 1 to 86400 seconds; 1800 (30 minutes) by default. |

## Opening dumps from the system

The app opens a dump the system hands it as it opens one the person chose: a
path on its command line, as "Open with" passes it on Windows and Linux, or a
file that macOS sends to the app, also while it runs. The shell keeps such paths
until the page takes them (`opened_paths`), and the page opens the first one in
place of the dump it shows. Each window shows one dump, so on Windows and Linux
opening another dump starts another window.

The installers make DumpMiner one of the programs that open dumps, without
taking dumps over from the program that opens them now, such as Visual Studio
or WinDbg:

| System | Files | How |
|---|---|---|
| Windows | `.dmp` | `OpenWithProgids` of the current user ([`installer-hooks.nsh`](../desktop/src-tauri/packaging/installer-hooks.nsh)); the uninstaller removes it. |
| macOS | `.dmp` | A document type with the rank `Alternate`. |
| Linux | ELF core dumps (`application/x-core`) | The desktop entry's `MimeType`. `.dmp` files are packet captures to the shared MIME database, so Linux associates core dumps, the format `createdump` and `dotnet-dump` write there. |

## Installers and releases

[Installing DumpMiner](install.md) tells a person how to install the app on each
system, and what the system asks the first time the app opens.

`npm run package`, in `desktop/`, builds the installers for the system it runs
on ([`scripts/package.mjs`](../desktop/scripts/package.mjs)): it publishes a
self-contained `dumpminer` into `src-tauri/host/`, builds the app with
[`tauri.release.conf.json`](../desktop/src-tauri/tauri.release.conf.json),
which ships that folder as the app's `host` resource, and fails when an
installer is larger than its budget. Next to the host, the app ships DumpMiner's
`LICENSE.txt` and `NOTICE.txt`, and `THIRD-PARTY-NOTICES.txt`, which
[`scripts/notices.mjs`](../desktop/scripts/notices.mjs) writes from what that
build ships: the host's NuGet packages and .NET runtime, the Rust crates linked
into the shell, and the npm packages and fonts bundled into the page, each with
its license text.

| System | Installer | Budget | Signing |
|---|---|---|---|
| Windows x64 | NSIS `.exe`, for the current user, without administrator rights | 45 MiB | None yet: SmartScreen asks the person to confirm. |
| macOS on Apple silicon | `.dmg` | 45 MiB | Ad hoc, not notarized: on first open, the person allows the app in System Settings > Privacy & Security. |
| Linux x64 | `.deb` and `.rpm` | 50 MiB each | None; the release's checksums and provenance identify the files. |

The `.dmg` is compressed with LZMA. Tauri's bundler writes it with zlib, which
took 50.0 MiB for the files of version 2.1.0, so the script converts it with
`hdiutil`; macOS mounts such an image since version 10.15.

The host is not trimmed and not compiled ahead of time. On Linux, trimming made
it 40 instead of 99 MiB (10 instead of 29 MiB compressed), but the trimmer warns
about code that DumpMiner and its libraries reach by reflection, and the trimmed
host answered its first request later (385 against 150 ms), because trimmed
framework assemblies lose their precompiled code. Compiling DumpMiner's own
assemblies ahead of time saved 45 ms of that start for 7 MiB more per
installer.

The [release workflow](../.github/workflows/release.yml) builds the installers
on each system for every pull request that changes the app or its build, then
installs each one as a person would and checks the installed app
([`scripts/smoke-installed.mjs`](../desktop/scripts/smoke-installed.mjs)): its
`dumpminer` analyses a corpus dump from the app's folder; the app, given that
dump as "Open with" gives it (on macOS through Launch Services), starts its host
and an engine for it; once the app is killed, its host and engines end; the file
association is in place; the license files are there; and uninstalling removes
the app and the association.
The `.rpm` is installed on Fedora in a container, where its `dumpminer` analyses
the same dump.

Each run also makes the [practice dump](practice.md)
([`practice_dump.py`](../.github/scripts/practice_dump.py)), and answers its
questions with the archives, on Windows and on Linux. Then it puts the three
systems' files and the dump side by side, as a release holds them, checks that
every installer is there, writes `latest.json`, copies each
installer to a name without the version and writes the release notes' Download
section from them
([`release_downloads.py`](../.github/scripts/release_downloads.py)), then
`SHA256SUMS`. A tag `vX.Y.Z` or `vX.Y.Z-pre`, whose `X.Y.Z` must be the
`VersionPrefix` in [`Directory.Build.props`](../Directory.Build.props), builds
the same installers with that version, attests where each file was built
([artifact attestations](https://docs.github.com/actions/security-for-github-actions/using-artifact-attestations)),
and creates a draft release for a maintainer to review and publish. Check a
download with `gh attestation verify <file> --repo dudikeleti/DumpMiner`.

### Updates

The app updates itself only when the person asks: "Check for updates" in its
title bar asks the latest published release for its `latest.json`, and
"Install and restart" downloads the installer for the system, checks its
signature against the public key built into the app, installs it and starts the
app again ([`update.rs`](../desktop/src-tauri/src/update.rs), with
[Tauri's updater](https://v2.tauri.app/plugin/updater/)). The app never checks by
itself, in line with [ADR 0003](adr/0003-local-first.md). On Windows the
installer runs with a progress window; on Linux, installing the `.deb` or `.rpm`
asks for the administrator password; on macOS, the new app replaces the old one
in place. Builds that do not come from the release workflow, such as
`npm run tauri dev`, do not update. Nor do test builds, which the release
workflow makes of a commit rather than a release tag, versioned `X.Y.Z-dev.N`:
they are signed with a throwaway key, so they say so and point to the latest
release instead of checking.

| Updater target | File |
|---|---|
| `windows-x86_64-nsis` | the NSIS `.exe` |
| `darwin-aarch64-app` | `DumpMiner.app.tar.gz`, the app bundle |
| `linux-x86_64-deb`, `linux-x86_64-rpm` | the `.deb` and the `.rpm` |

A release signs each of these with the key whose public half is in
[`tauri.release.conf.json`](../desktop/src-tauri/tauri.release.conf.json), kept
in the repository's `TAURI_SIGNING_PRIVATE_KEY` and
`TAURI_SIGNING_PRIVATE_KEY_PASSWORD` secrets, and fails without them.
[`scripts/latest-json.mjs`](../desktop/scripts/latest-json.mjs) then checks every
signature against that public key before it writes `latest.json` into the
release, so a release signed with another key fails rather than reaching apps
that would refuse it. Outside a release, each system signs with a throwaway key
of its own, and `latest.json` is checked against those keys' public halves, so
pull requests run the same steps. On Linux, the workflow then updates an installed app as a person
would ([`scripts/smoke-update.mjs`](../desktop/scripts/smoke-update.mjs)): it
installs a first version, serves a second one and its `latest.json` from the
runner, presses "Check for updates" and "Install and restart" in the app through
WebDriver, and checks that the second version is installed and running with its
host. The updater reads `releases/latest`, which is the latest release
that is published and not a prerelease: publishing the draft is what offers the
update.
