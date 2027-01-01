# Changelog

All notable changes to DumpMiner are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [2.3.0] - 2026-12-24

DumpMiner 2.3 says what was null or zero at a crash, how many other objects are
without the same value and what sets them apart, which code left it out, and
which other code will fail the same way. Each release now has a dump to practise
on. The JSON formats are at `schemaVersion` 1.3, which only adds to 1.2.

### Added

- What was null at a crash. A `NullReferenceException` does not say which
  reference was null, and a statement often has several. DM0001 and DM0002 now
  name the expression, as in `order.Customer was null`, the statement that used
  it, and where the null came from: the field, the element of an array or a
  collection, the argument or the method that returned it, back through the
  callers as far as the dump tells. The same goes for a zero that a
  `DivideByZeroException` stands for, for the argument of an
  `ArgumentNullException`, and for an empty `T?`. It is read from the values, the
  IL and the machine code in the dump, so optimized code is read too. Where the
  dump leaves more than one value possible, none is named, and that is most often so
  in dumps of Arm64 processes, whose machine code is not read yet
  ([what was null or zero](docs/analysis-report.md#what-was-null-or-zero)).
- `faultingValue` of an exception in the JSON reports and in MCP's results, with
  what in the dump shows it. MCP withholds the text of a string in the expression,
  such as a dictionary's key, without `--include-object-contents`. The desktop app
  shows it with the finding and with the exception, and each object that held the
  value opens from there.
- DM0015, a new rule: how many other objects are without that value. It reads the
  same field of every live object of the type and says, for example, that 38 of 420
  orders have no `Customer`, and that `Source` is the same in all 38 and in 5 of
  the others. That tells a field that nothing ever sets from a case that the code
  does not handle and from one odd object. It names only what chance would give in
  fewer than one comparison of 200, and says that things go together, never that one
  caused the other. Its evidence has the heap query that lists the objects, and MCP
  withholds the texts that they share without `--include-object-contents`.
- DM0016, a new rule: which code sets the field that had no value, and which other
  code will fail the same way. It reads the IL of the program's modules, so it works
  without a heap, and says for example that `Order.Customer` is set to null in
  `Orders.Detach` and is used in 4 other places without a check for null. It follows
  every way through a method, sees through property setters, object initializers and
  constructors, and lists a use only when some way to it has no check. For a method
  that returned null, it lists the other places that use its result.
- `dumpminer usages <dump> <member>` answers the same for any field, property or
  method, in every module of the dump, .NET's own included. The MCP server has it as
  `find_usages`.
- A crash to practise on. Each release has a dump of a small, made-up program that
  crashed, with the program's files, and [a page](docs/practice.md) that leads from
  "what was null?" to the code to fix, with the answers. CI makes the dump, checks that
  it holds nothing of the computer it was made on, and follows the page with the
  release's own files, on Windows and Linux.
- `eval` measures all three: against cases that label what was null or zero, it gives
  the share of crashes where the right place was named, a wrong one, and where the
  value was followed back to its origin, the share where the numbers of the
  comparison are right and what the objects have in common was found, and how much of
  the code that fails without the value was found, and how much of what was found does
  not ([eval](docs/cli.md#eval-corpus)). The corpus has such cases for 117 programs and
  506 more kinds of statement, each compiled in four ways.

- DM0003 finds deadlocks that do not pass through locks alone. It now follows a
  thread that waits for a `ReaderWriterLockSlim`, for a task that another thread runs
  or that continues such a task, for `Thread.Join`, or for a cancellation callback
  when its registration is disposed, and says what each thread of the cycle waits
  for. So `Task.WaitAll` under a lock that the tasks need is a deadlock in the
  report, where it was lock contention before. It also follows a thread that waits for a
  static constructor that another one runs, and a task that waits for its child tasks.
  A deadlock through an event or a semaphore is found when the program's code shows that
  only a thread of the cycle can give the signal, with medium confidence
  ([DM0003](docs/rules/DM0003.md)).
- DM0100 finds leaks through subscriptions that are not events: callbacks registered
  with a cancellation token and never disposed, linked cancellation token sources
  among them, observers of an Rx subject, recipients of the MVVM Toolkit's
  `StrongReferenceMessenger`, and collections of handlers, such as the one behind
  `NetworkChange.NetworkAddressChanged` or that of an event aggregator. It also finds
  those that a library keeps an object of its own for: waits registered with the thread
  pool, the observable instruments of a `Meter`, and the listeners of
  `IOptionsMonitor<T>.OnChange`. Finished
  requests that are still registered with `ApplicationStopping` were "No known problem
  was found" before.
- DM0004 also reports threads that wait for the writer of a `ReaderWriterLockSlim`,
  threads that wait for a `System.Threading.Lock` so busy that the dump caught it
  between two owners, threads that wait for a `Mutex`, with a name or without
  one, and threads that wait for a `SemaphoreSlim` that the program uses as a lock. It
  reported none of them, and said of the last two that no thread waits for a lock. The
  writer of a `ReaderWriterLockSlim` can be a thread in upgradeable mode, and the dump can
  catch that lock too between two owners ([DM0004](docs/rules/DM0004.md)).
- DM0105 finds leaks through more than periodic timers of `System.Threading` and
  `System.Timers`: timers of `TimeProvider` and of Rx, `DispatcherTimer` of WPF and
  Avalonia, `System.Windows.Forms.Timer`, timers that fire once and whose method
  starts them again, and async methods that await a `PeriodicTimer` or a `Task.Delay`
  in a loop that nothing awaits. It asks whether an object would be garbage without
  its timers, as DM0100 does for events, so an object that two timers call, or whose
  children point back at it, is found as well
  ([DM0105](docs/rules/DM0105.md)).
- DM0105 also reports `CancellationTokenSource` objects with a time-out that nothing
  disposed, when they keep much memory alive until it goes off, and objects that the
  program dropped while the threads they started still work on them, when it keeps others
  of their type ([DM0105](docs/rules/DM0105.md)).
- DM0105 also finds objects that the program is done with and that only a timer which goes off
  later still keeps, such as the time limits of orders that were paid long ago, and web
  requests whose clients have left while a loop with a delay still serves them
  ([DM0105](docs/rules/DM0105.md#requests-whose-clients-have-gone)).
- DM0110, a new rule: many items that wait in a queue without a limit, such as an
  unbounded channel, a dataflow block without a `BoundedCapacity` or a
  `BlockingCollection` without a capacity, and keep much of the heap alive. DM0101 does
  not see them, since something is removed all the time, only too slowly
  ([DM0110](docs/rules/DM0110.md)).
- DM0100 also finds channels that a table of the program still fills though nothing reads
  them any more, such as those of browsers that listened to a stream of events and left
  ([DM0100](docs/rules/DM0100.md#channels-whose-readers-have-left)).
- DM0100 finds leaks of few objects per event: it counts the handlers of an event that many
  objects have together, and 10 subscribers are enough when they hold much of the heap. It
  also finds objects that only a `GCHandle` keeps alive, which nothing freed
  ([DM0100](docs/rules/DM0100.md#objects-behind-gc-handles)).
- DM0101 also finds large tables whose entries no look-up finds again, since their keys
  are compared by reference: a class without `Equals`, or a record with an array in it,
  that is made anew for each request. It reads the keys and says how many different
  contents they have. It covers `ConcurrentDictionary`, and tables that entries are
  removed from. `PriorityQueue` and the sorted collections are now looked at too
  ([DM0101](docs/rules/DM0101.md#entries-that-no-look-up-finds-again)).
- DM0101 also finds what only grows and is no collection: a chain of objects that each keep
  the one before them, a `StringBuilder` that is only appended to, and a table of
  `TaskCompletionSource` objects that nobody completed and nothing awaits
  ([DM0101](docs/rules/DM0101.md#structures-without-a-count-of-changes)).
- DM0101 also finds collections that do not count their changes, such as a
  `ConcurrentDictionary`, an immutable collection or a `DataTable`: it reads the program's
  code and reports a large one that code adds to and that none takes anything out of
  ([DM0101](docs/rules/DM0101.md#collections-that-do-not-count-their-changes)).
- DM0102 says why memory that a root keeps is not needed, as a cause and no longer as a note,
  in four cases: a collection that was emptied and kept its arrays, an `AsyncLocal` value in
  the execution context of a timer or a loop, an exception kept in a field, and one element
  whose parent leads to its whole document
  ([DM0102](docs/rules/DM0102.md#memory-that-nothing-uses)).
- DM0106 finds a table that keeps `HttpClient`s to use them again but never does, for
  the same reason ([DM0106](docs/rules/DM0106.md#clients-in-a-table-whose-keys-never-match)).
- DM0106 also finds an `HttpClient` for each use when nothing dropped them, as when finished
  jobs keep them: each opened a connection, used it for a moment and left it idle since
  ([DM0106](docs/rules/DM0106.md#clients-that-were-used-once)).
- What a variable of `Main` holds counts as kept by the program, as what a static field
  holds does: DM0100, DM0101, DM0106 and DM0110 took it for work in progress and left it
  out.
- DM0108 also reports Entity Framework Core contexts that a scope or a thread still
  uses, when what they track is thousands of entities with hardly a change to save: a
  job that keeps one context for all its batches, or a context per thread. The
  confidence is low, as the code may still work with what it loaded. They were "No
  known problem was found" before ([DM0108](docs/rules/DM0108.md)).
- DM0107 also reports large caches of `System.Runtime.Caching`, such as
  `MemoryCache.Default`, whose entries never expire. On .NET their
  `cacheMemoryLimitMegabytes` has no effect, and the finding says so when one is set
  ([DM0107](docs/rules/DM0107.md)).
- DM0010 finds async calls that await each other in a circle, such as cached loads that
  derive from each other or a loop that awaits its own stop, and says how many more calls
  wait for them. They were "No known problem was found" before
  ([DM0010](docs/rules/DM0010.md)).
- DM0010 finds async calls that wait to write to a full `Channel` that nothing reads any
  more, as when the loop that read it, or a `BackgroundService`, failed and nobody looked.
  It names the channel, the call that read it and the exception that ended it, and links
  DM0009's finding on that exception as the cause. `async` gives such calls the verdict
  `unread-channel`. They counted as calls that can still end before
  ([DM0010](docs/rules/DM0010.md)).
- DM0010 finds an application that never starts because a hosted service waits in
  `StartAsync` for `ApplicationStarted`, which the host signals only once every
  `StartAsync` has returned. It names the service and the call that waits. In `async`,
  such a chain waits for `application-start`. "No known problem was found" before
  ([DM0010](docs/rules/DM0010.md)).
- DM0010 finds calls that wait for an HTTP connection, when every connection that the
  handler allows to a server is held by a response that nothing reads or disposes, and
  names what keeps the responses. It also finds calls and threads that wait for a process
  to end whose redirected output nothing reads, with low confidence
  ([DM0010](docs/rules/DM0010.md)).
- DM0010 finds calls that wait behind an item that no linked Dataflow block takes, and calls
  that wait for an answer while the question is still in a `StreamWriter` that nothing
  flushed ([DM0010](docs/rules/DM0010.md)).
- DM0005 finds two waits of the finalizer thread that do not look like one: for a
  lock inside a native library, such as the one SQLite holds for a connection
  while a query runs, and for a socket that it closes and another thread still
  uses. It also reports a finalizer that waits for another program's answer on a socket or
  a pipe. On Linux with glibc it names the thread that holds the native lock. It
  also names the thread that a finalizer joins or whose task it waits for, the
  threads that wait for a lock the finalizer holds, and the type of an object
  that inherits its finalizer ([DM0005](docs/rules/DM0005.md)).
- DM0006 also finds two or more threads that the program started itself and that a
  method blocks until its own async form completes, such as a `Dispose` that waits for
  `DisposeAsync`, also when a helper of the program does the waiting. A loop over
  `ToBlockingEnumerable` counts as a blocked thread too. Threads that are there to wait, as the main thread of a console app
  or one that runs an async loop, are still not reported
  ([DM0006](docs/rules/DM0006.md)).
- DM0008 also finds 50 or more threads of the thread pool that one method blocks at
  the same time, such as a `Parallel.ForEach` without a limit over synchronous HTTP
  calls with the pool's minimum raised. It names the call and the method that holds
  the loop ([DM0008](docs/rules/DM0008.md)).
- DM0008 also finds 20 or more threads of a library's objects that the program forgot to
  dispose, such as an `EventLoopScheduler` of Rx for each call: only the thread still knows
  its object, so nothing can end it
  ([DM0008](docs/rules/DM0008.md#threads-of-objects-that-were-dropped)).
- DM0011 also finds threads that work in native code: in .NET's compression and
  cryptography, in the allocation of objects, and in the socket calls of async methods,
  where a loop that ignores a closed connection spends its time. A thread that the runtime
  stops for a moment to count the calls of a new method counts too. When the threads are
  in a library, it also names the method that called it, and it names an async method as
  the source does. When no rule reports a problem and one thread alone kept a processor
  busy, "No known problem was found" now names the thread and its method
  ([DM0011](docs/rules/DM0011.md)).
- DM0106 finds a new `GrpcChannel` for each call. The HTTP/2 connection of a channel
  that nothing disposed keeps the channel live, so the rule took each for one in
  use. It now asks whether anything but its own idle connections keeps a handler,
  which also finds `HttpClient` handlers over HTTP/2, and handlers with a
  `ConnectCallback` or another callback that leads back to them
  ([DM0106](docs/rules/DM0106.md)).
- DM0201, a new rule: the same assembly loaded or generated again and again. It finds
  the assembly that `XmlSerializer` generates at each call of a constructor with an
  `XmlRootAttribute`, copies that `Assembly.Load` makes of the same bytes, and load
  contexts that were unloaded but that something still holds. It names the method
  that makes the call, and what holds the contexts. Nearly all of what such copies
  take is outside the managed heap, so DM0200 at best said that native memory was
  large ([DM0201](docs/rules/DM0201.md)).
- DM0109, a new rule: a dictionary or a set whose keys share a few hash codes, so that
  each look-up compares hundreds of keys. The usual source is a struct without a
  `GetHashCode` of its own, which .NET hashes by its first field alone. The rule reads
  the hash codes that `Dictionary`, `HashSet` and `ConcurrentDictionary` keep, and names
  the type of the keys, the `GetHashCode` of the program that makes the codes, the field
  that holds the table, and the thread that is in the middle of a look-up. A process that
  spent a whole processor so was "No known problem was found" before
  ([DM0109](docs/rules/DM0109.md)).
- "No known problem was found" now says where most of the memory is, when more than
  half of the live heap, and at least 16 MiB, is in one place that no rule reports,
  because several roots share it or only a thread's stack holds it: what the objects
  are, how much they keep alive and through which field, such as 98.4 of 98.8 MiB
  in `System.Char[]` held through `ScaleSession._transcript`
  ([DM0102](docs/rules/DM0102.md#memory-that-no-single-root-holds)).
- It also says when 50 or more `HttpClient` handlers in use each have their own
  connections to one origin, and which field of the program keeps them
  ([DM0106](docs/rules/DM0106.md#many-clients-in-use)).
- And it names the program's async calls that wait, and what they wait for: often
  normal, but the place to look first when the program hangs. Before, it named only
  50 or more calls of one method
  ([DM0010](docs/rules/DM0010.md#async-calls-that-wait-when-nothing-is-found)).
- Dumps of .NET 8, on Linux and Windows, are tested with the scenarios of .NET 10 and .NET 11.
  What that found is under Fixed ([what is tested](README.md#supported-dumps)).

### Changed

- DM0001 and DM0002 say what an exception that wraps another one comes down to: "caused by
  System.FormatException thrown in Shop.Settings.Read". Before, the sentence of a static
  constructor that failed or of a failed `Task.WaitAll` named only the
  `TypeInitializationException` or the `AggregateException`, and the reason stood in the
  evidence. What was null or zero for the inner exception is in the sentence too, and how
  many exceptions there are: "caused by 3 exceptions, the first ...".
- An exception shows the part of its stack that .NET keeps as text, in every report and in
  the desktop app (`keptStack`). .NET 11 keeps the whole stack of a static constructor's
  exception so, and it was shown with no stack at all. An `AggregateException` says how many
  exceptions it holds (`innerExceptionCount`), and `exceptions` names the method of the kept
  text (`keptThrowSite`).
- The JSON documents are at `schemaVersion` 1.3, which only adds to 1.2; the
  schemas of 1.2 stay as 2.2.0 released them, in `schemas/1.2/`. The documents of
  `eval` are at 0.3.

### Fixed

- A thread that has not started, or that the operating system had yet to run, was shown as
  ended in the thread table and above its stack. It says "not started" now.
- DM0101 missed each `Queue<T>` that had grown: the queue counts a change when it moves to
  a larger array, which the rule took for a removed item.
- DM0101 reported a collection that a program replaces with a new one from time to time,
  such as a snapshot that a timer builds again or one of a cache's two generations. It
  reads the program's code now, and says that the collection starts again
  ([DM0101](docs/rules/DM0101.md#collections-that-are-replaced)).
- DM0101 reported the list behind a collection expression for a read-only interface, such as
  `IReadOnlyList<T>`, to which nothing can be added.
- Memory that a static field of a generic class holds, such as `Cache<Order>.Items`, was
  shown as held by a handle to an `Object[]`, on .NET 9 and later. The findings and the
  graphs name the field.
- DM0101 and the verdict name the place in the program that holds a collection, also when
  objects of libraries are in between.
- DM0004, DM0006 and DM0007 named a method of .NET's `Parallel` as the one that blocks
  when the compiler had put the program's method into it.
- DM0001 took an exception for one that nothing had caught when the catch block that
  caught it has a filter (`when`), or when the thread was still in a `finally` block or
  in the `Dispose` of a `using` statement on the way to the catch block. A thread that
  waits there before a retry, or cleans up slowly, was reported as a likely cause. It is
  a fact worth knowing now, which names the block
  ([DM0001](docs/rules/DM0001.md)).
- DM0001 said that a catch block "caught" an exception that it had thrown again with
  `throw;` and that then ended the process, on .NET 10 and earlier. It said the same of a
  catch block that called the method that throws now, as a retry does. DM0002 said "before
  any handler ran" of such an exception in a dump that records no crash.
- DM0002 said "no thread is stopped at the throw" of a process that ended by an exception
  that the runtime itself raised in a call, for a DLL or an assembly that is not there, a
  cast that cannot be done or a static constructor that threw, on .NET 10 and earlier on
  Windows and macOS, whose dumps record no crash.
- DM0200 and `dumpminer memory` counted a file that the program or a library maps as
  native memory, in a dump that .NET wrote on Linux or macOS: such a dump names only
  the files of the modules. A process that read a large file through a
  `MemoryMappedFile`, or a database or a model that a library maps, was reported as
  holding native memory that nothing accounts for. They count as mapped files now, and
  no longer as private memory ([memory composition](docs/memory.md#what-is-counted)).
- DM0008 asked for 50 threads with the same stack, outside the thread pool, and so
  reported programs that keep a thread for each of some tens of devices or consumers.
  It asks for 100 now; from 50 on, the verdict of a dump with no problem says that the
  threads are there. It also counted threads by their stacks, and so missed a thread for
  each client when the clients waited in different places, and it left out threads that
  a library runs with none of the program's methods on them, such as those of Rx's
  `TaskPoolScheduler`. It counts them by the method they run now
  ([DM0008](docs/rules/DM0008.md)).
- DM0100 found an event leak only when a single handler was all that referenced each
  leaked object. It said "ruled out" of objects that listened to two events, that
  subscribed twice, that kept their handler in a field, or whose own children point
  back at them, as a window's controls do. It now looks for objects that would be
  garbage if the events did not call them, names every event that holds them, and
  counts all the memory that goes with them
  ([DM0100](docs/rules/DM0100.md)). Its message says "kept alive only by" instead of
  "referenced only by".
- DM0100 reported a leak where objects in use had subscribed with lambdas: it took the
  object that the compiler makes for a lambda's captured variables for the subscriber.
  The lambda now stands for the object it runs for, and a real leak through lambdas
  names that object's type. Lambdas that an async call waits for, such as one that
  completes a `TaskCompletionSource` at the next event, were reported too.
- An exception that went through a method that the program made as it ran, such as a
  compiled expression, was shown without a stack on .NET 9 and later. Many frameworks call
  the program's code through such methods. A heap dump from Windows could have `?.?` for
  one; its name is now read from the exception.
- `stack` could show the line of the statement before the one that failed, or no line,
  for a `NullReferenceException` in optimized code: in 25 of 153 such crashes in the test
  programs. It took the method for one that waits for a call to return.
- `stack` could show the line after the one that failed, in an x64 dump of Linux or macOS,
  for a `NullReferenceException` of a call through an interface. Such a call goes through a
  stub of the runtime once it has run a few times, and outside of Windows the runtime
  records a failure there as one of the instruction after the call.
- In a Linux dump, reading near address 0 gave bytes of the dump's list of threads
  instead of nothing: ClrMD's memory-mapped reader takes that list for memory. `stack`
  could show such bytes as the fields of a struct.
- `async`, the desktop app's list of async calls and some rules could end with a
  segmentation fault on a dump of .NET 10 or earlier in which a thread throws an
  exception. The runtime's data access library reads the thread's registers there at
  addresses of the dump, as if they were its own.
- `async`, `list_async` and the desktop app left out calls that await each other in a
  circle, and every call that waits for them, since they listed each chain from a task
  that waits for no other. They are listed now, as calls that wait forever.
- The runtime's weak handles to the types and statics of an assembly in a collectible
  `AssemblyLoadContext` counted as strong ones. `roots` then named "strong handle to
  System.RuntimeType" as what kept a context alive that nothing held, and everything
  that such a context keeps counted as live. What the static fields of its types hold is
  now live only as long as something else holds the context, as for the garbage
  collector.
- DM0014 took most of the time of an analysis when a process had generated thousands of
  assemblies: 12 of 14 seconds with 2,800.
- `modules --image` could not read the headers of an assembly's file smaller than 4 KiB.
- `modules --image`, the MCP tool `list_modules` with `image`, and **About its file** in
  the desktop app never ended for about one assembly of 500 that the C# compiler built for
  any CPU: the one whose import entry lies across the end of a page. The
  `System.Transactions.dll` of .NET 10.0.16 and 11.0.1 on Linux is such an assembly.
- `programFiles` called an assembly that the program had loaded from a byte array a
  missing file, and the desktop app asked for the folder that holds it. No file has it. It
  is now said to be loaded from memory (`loadedFromMemory`), whose code only a full dump
  holds on Windows, and each name is listed once, with how many assemblies have it (`count`).
- `modules`, `list_modules` and the desktop app list a file that several load contexts
  loaded once, as it is in memory once, and did not say that there are more. They now
  give how many times it is loaded (`timesLoaded`).
- `stack`, `get_stack` and the desktop app showed neither arguments nor locals of
  a frame with an `int`, a `bool` or another number among them, when the dump was a
  heap dump that .NET 10 wrote on Windows. Such a dump lacks the runtime's table of
  these types. DumpMiner completes it from the types, which the dump does have, and
  shows all of them. SOS stops at the first one. ClrMD, which DumpMiner reads objects
  with, needs the table too: without it, no `string` field was known as one, and a field
  of a structure over numbers, such as an `int?`, had no type. It gets the same table now.
- The frames of a minidump that .NET 8 or .NET 10 wrote on Windows said nothing of their
  arguments and local variables when one of them was a number, a character or a truth
  value. Such a dump holds nothing of those types, so DumpMiner now goes by the types that
  the method declares.
- On Linux, where the program or .NET was in a folder with a symbolic link in its path,
  `modules` listed most assemblies twice, the second time where they are not. What a dump
  lacks of such an assembly was then read from the wrong place of its file, which could
  stop the analysis of a minidump.
- In a heap dump that .NET 10 writes on Windows, a word that a method had left on its stack
  could take an object from the static field that holds it: the field then kept less alive
  alone in `retained` and `whatif`, and DM0102 could miss it.
- In a damaged dump that lacks the runtime's record of a type, no object of the type can be
  read, nor what only such objects hold. The reports of the heap were still called complete,
  so a leak of such objects was ruled out. They are partial now, as with other damage.
- In a damaged dump that lacks one type of the runtime's own library, ClrMD did not find the
  types that the library lists behind it, such as that of the thread pool. DM0007 then said
  that no work item waits, `threadpool` showed empty queues, and `timers` no timer. The types
  behind it are now found, and where the lost type is one that a check needs, the check says
  that it cannot decide.
- In a damaged dump that lacks the type that all structs derive from, DumpMiner read an array
  of structs as one of references, and only its first part. What the rest held looked like
  garbage, so DM0101 and DM0102 could rule out what they find in the whole dump.
- In a damaged dump that lacks one of the garbage collector's records, most of the heap could
  be missing, or one of the heaps of a server GC, and the reports called themselves complete.
  They are partial now.
- In a damaged dump that lacks the runtime's record of the finalizer thread, of the first
  managed thread or of a locked object's monitor, no managed thread or no lock was found at
  all, and DM0003 ruled a deadlock out that was there. The checks now say that they cannot
  decide, and `threads` and `locks` are partial.
- In a damaged dump, a lost page of the runtime's table of GC handles left `handles` empty,
  and one of its queue of objects with finalizers made `finalizer` count too few, both in
  a report called complete. What only these keep alive looked like garbage. Both reports are
  partial now, and the checks that need them say that they cannot decide.
- In a damaged dump that lacks the runtime's record of a module, its types and methods are
  listed without names, so checks that look for one by name did not find it: DM0105 ruled
  out a leak of timers, and DM0005 a finalizer that was blocked. DM0008 took threads whose
  methods had lost their names for threads of one dynamic method. DM0105 also ruled the leak
  out without a part of the runtime's lists of its stubs, by which the methods that delegates
  call are found. These checks now say that they cannot decide.
- When a damaged dump lost the exception that ended the process, DM0013 blamed native code
  for the abort, with high confidence. It now says that it cannot decide and that the thread
  held an exception which the dump lost, and so does DM0002.
- When a damaged dump lost the cause of an exception or the array that holds its stack, every
  check that reads exceptions failed, and so did `exceptions`. They now show the rest of it.
  DM0015 and DM0016 no longer rule out a null whose exception lost either: they say that they
  cannot decide. So does DM0002 about a dump that records no crash, as many of Windows do not,
  when it lost the stack by which a thread is known to have stopped at a throw.
- When a damaged dump lost a part of the thread pool's queues, `threadpool` counted the rest
  and called the report complete, or listed no queue, and DM0007 could say that no work item
  waits. The report is partial now, and DM0007 finds a starved pool from what is left or says
  that it cannot decide.
- The analysis of some damaged dumps of .NET 8 and later ran until the time limit or ended
  half way, and other commands ran for ever: where a part of the runtime's hash table of types
  or the record of a type is lost, its data access library looks for a type without an end or
  ends the process. DumpMiner gives it what belongs there. Where the lost record is that of
  objects on the heap, the walk of the heap could take minutes. The same happened where the
  ends of the finalization queue, the handle tables or the records of a module's methods were
  damaged. DumpMiner reads what is left of them, and DM0014 says that it cannot decide.
- In a damaged dump, an array or a string whose length was overwritten hid every object behind
  it in its part of the heap, and the reports of the heap called themselves complete. They are
  partial now.
- When a list of timers in a damaged dump led to anything but a timer, DM0105 could rule a
  leak out from the timers before that point. It now says that it cannot decide.
- DM0010, DM0105 and DM0106 report calls, timers and clients that nothing uses or completes.
  In a damaged dump, what does may be among what is lost, as a thread that holds the lock
  that async calls wait for. Their findings now have low confidence there and say what is lost.
- When only a GC handle led to a collection, DM0101 named the collection's type in its
  message but not among the finding's subjects. DumpMiner looks there for the names that
  it hides from a model when they read like instructions.
- DM0102 said that no static field keeps 16 MiB alive when it was a field of a generic
  class that did, in a dump of .NET Framework or of .NET 8 and earlier, and in many of .NET 10
  on Windows. Such a dump does not name the field, and neither does a damaged one that lost
  its type. The finding now says so, with the way to what the field holds
  ([DM0102](docs/rules/DM0102.md#when-it-can-be-wrong)).
- The desktop app's Async calls, in the plain view, counts a call that many
  chains lead to once, and names a thread that blocks on it once. With 100 calls
  under one `Task.WhenAll`, it said "100 of them" of the `Task.WhenAll` and of
  the method that awaits it, and named the thread that blocks 100 times.
- The desktop app's Memory page drew what several roots together keep alive twice
  in the graph of what keeps the objects alive: in the owners listed for it, and
  again in a rectangle of its own. So every other rectangle was too small, and the
  one for owners not listed could be missing. That rectangle now stands only for
  what is not listed, and an owner that several roots keep says so. The list, the
  command-line tool and the MCP server were right.
- A word that earlier work left on a thread's stack could hide what keeps an object
  alive. Such a word made the object look shared, so what `retained` and the memory rules
  said of its owner was too little, and a finding could be missed: in a test on Windows,
  one word hid that a reused `DbContext` kept 29 MiB. On .NET 5 and later, DumpMiner now
  asks the runtime which words of the stack of a thread that waits are references. Any
  other word there counts only for an object that nothing else keeps alive
  ([what is measured](docs/retained-report.md#what-is-measured)).
- An object that only a `ConditionalWeakTable` keeps alive counted as garbage when
  its key's type has no reference fields, such as a plain `new object()`. So
  `roots` said that a collection would free it, and it was missing from the live
  heap and from what every command that measures it reports: `types`, `retained`,
  `whatif`, `referrers`, `diff` and the memory rules. A listener of an event that
  such an entry keeps alive could be reported as leaked. The same goes for any
  other dependent handle.
- What only a thread that started while a Windows dump was being written holds counted
  as garbage. Such a dump does not list the thread, and DumpMiner took it for one that
  had ended. A starved thread pool adds a worker about twice a second, and in ASP.NET
  Core a whole request could be missing from the live heap. It is counted now, and where
  what such a thread holds cannot be told, `unscannedThreadStacks` counts the thread.
- `async` could name another thread than the one that blocks on a task, when the dump has
  no registers for a thread, such as one that started while a Windows dump was being
  written. .NET's own library, which reads what a stack holds, then starts from whatever
  registers it read last, those of another thread among them. It now starts from none.
- The number of threads that the report's summary, `info` and the JSON documents give
  for the dump (`threads` of a runtime) counted threads that had already ended. It
  now counts the live .NET threads, as `threads` does, and the desktop app says so.
- A symbol download that failed for a moment, because the connection was refused
  or cut or the server was busy, is tried a second time. Until now the report
  went on without that file, and could miss what only the file tells.
- `analyze` lists in `symbolNotes` also the files it looked for while its rules
  ran, as every other report does, and so says which download failed. A file that is
  looked for more than once, such as the program's own, is noted once.
- `method` names the IL clause of the `finally` that a `foreach` compiles to in a
  release build, which it left empty in the table of native exception clauses.
- `stack` showed one native frame of a thread that stopped where Control Flow Guard
  checks an indirect call, on Windows 11 24H2, Windows Server 2025 and later: they
  keep the check in a page that belongs to no module. It now shows the caller, and
  all the frames after it.
- A thread that ran the program's code could show none of it. .NET calls some short
  native functions without a mark on the stack, such as the one that reads the clock,
  and .NET's own walk of a thread that a dump stopped in there, or in the code that
  stores a reference in an object, finds no managed code. SOS shows none either.
  A third of the threads that waited by reading the clock in a loop were there: DM0011
  did not count them, and DM0005 said "The finalizer thread is idle" of one that a
  finalizer blocked. A thread that crashed in the runtime's own code, as on a damaged
  reference, had an empty stack too. In x64 dumps of Windows and Linux, DumpMiner now
  finds the method from the native frames, and every view and rule goes on from there. In
  other dumps the two rules say that they did not see what the thread runs
  ([`stack`](docs/cli.md#stack-dump---thread-id)), as they do in a dump with the heap that
  .NET 10 wrote on Windows without what names the method, which a full dump holds. The
  same goes for a thread that a dump stopped in a stub of the runtime, such as the one
  that a call to an interface's method goes through.
- DM0011 named a step that all work goes through as what kept a processor busy: in a web
  application under load, a middleware that only calls the next one was on the stack of
  each request, so three requests at work of their own were reported as three threads in
  that middleware. A method that only passes a thread on, through a delegate that it calls
  once, now does not count, and the rule looks further out. Nor do two endpoints of a web
  application count as one method any more because lambdas of one method hold both
  ([DM0011](docs/rules/DM0011.md#what-it-finds)).
- In a dump of Linux, `whatis` said of objects and of other memory that they were in the
  image of an assembly that lies before them. The runtime maps an assembly as its file is,
  and DumpMiner took it for as large as one that is laid out by its sections. In 182 of 234
  test dumps, an assembly reached into the managed heap or the runtime's own memory like
  this. Where a dump lacks memory of an assembly mapped like this, DumpMiner also read
  other bytes of its file than those that belong there.
- `modules --image` and `modules --extract` could take memory behind such an assembly for a
  part of it, when no .NET module list has it and the dump holds that memory: they gave
  zeros for its metadata, and a file that could not be opened, without a note.
- `stack` listed the managed code that a crash in the runtime's own code came from as a
  native frame without a name, in a heap dump that .NET 10 wrote on Windows. Such a dump
  lacks what names the method. It now says that managed code called the runtime there.
- A thread that runs no managed code could show a method of another thread, such as
  `Main`, or `System.Environment.CallEntryPoint` on .NET 11, wherever its stack was
  shown. Whether it did could change from one run to the next. It now shows none.
- A thread that waited in `WaitHandle.WaitOne` could be taken for one that runs
  native code: from .NET 10 on, the compiler can put all of that call into the
  method that makes it, so that no frame of it is left on the stack. A thread-pool
  thread that waited like this did not count as blocked in DM0007.
- On .NET 11, a thread that waits counts as blocked also when the runtime has optimized
  the code of the wait, as it does in a process that has run for a while. Every frame
  between the call that waits, such as `Task.Wait`, and the operating system can be gone
  then, so outside Windows DM0006 missed all such threads and DM0007 did not count them. On
  Windows, a thread in such a wait or in `Thread.Sleep` could count as one that works.
- DM0004 said "The dump shows no deadlock" of threads that were deadlocked, when the
  thread that held the lock waited for something other than a lock: for tasks that
  needed the lock, for a `ReaderWriterLockSlim`, or for a cancellation callback. It
  now says so only when that thread waits for nothing. Otherwise, unless DM0003 finds
  the deadlock, it says what that thread waits for, in which method, and that the
  threads are deadlocked if that needs the lock. DM0003 then says the same, and so
  does the verdict when no rule reports a problem.
- A Linux process that ended with a signal in a part of the runtime that managed
  code calls directly, as on a reference that native code had damaged, was reported
  as "No known problem was found". DM0013 now reports the crash, with the address.
- A process that ended inside a catch block was reported with the wrong cause. On .NET
  10, a native crash there was "an unhandled" exception of the type that the block had
  caught; on .NET 11, neither that crash nor a call to `Environment.FailFast` in a
  catch block was reported at all. DM0013 now reports both.
- DM0013 could say of a crash on Linux that the memory "allows this access" and "changed
  after the fault", when the program had called memory that may not be run as code, or
  written memory that it may only read. The runtime's dump writer gives the memory around
  the code that a thread runs the access of the page before it. DM0013 now goes by what
  the kernel's signal says and by the headers of the module that the address is in, and
  gives no `protection` where neither tells it.
- A crash on a call through a null function pointer, from managed or native code, was not
  explained: `stack` showed neither address 0 nor the native code that made the call, and
  DM0013 said only which P/Invoke led there. Both now go on to the code that made the
  call, and DM0013 names it, the instruction, and the memory that the pointer was read
  from. The same holds for a pointer to memory that is no code, for which `stack` left out
  the native callers.
- `stack` said "native code called it" of the last frame it could show where the dump
  lacks what the runtime keeps about that frame's caller. It now says that the thread did
  not start there, and why the rest is missing (`caller-memory-missing`). A heap dump that
  .NET 10 writes on Windows can lack this for generic methods, and one that .NET 8 writes
  there, for a method that called native code without leaving the runtime's cooperative
  mode, such as one marked `SuppressGCTransition`.
- DM0013 names the jump that went to an address that holds no code when the compiler put
  it at the end of a function in place of a call, which leaves that function off the
  stack. For Control Flow Guard's check of such a jump, it named the call before it.
- `analyze` could report a leak that is not there, or rule a problem out, in a dump that is
  damaged but opens, such as a file of which a part was not copied and reads as zeros: the
  objects that the lost part held looked like garbage. The checks now find that objects
  or managed threads are lost. One that finds nothing says that it cannot decide, and why
  (`dump-damaged`); a leak that the rest of the heap shows is still reported, with less
  confidence and with what the dump lost.
  DM0013 no longer says that a thread which the damaged dump does not list "runs no
  managed code".
- On such a dump, `types`, `retained`, `whatif`, `strings`, `objects`, `query`, `fields`,
  `roots`, `referrers`, `exceptions` and `async` gave the numbers of what was left of the
  heap as `complete`. They now give them as `partial` with the reason `dump-damaged`, and
  `diff` does not compare the dump, where it reported growth or a drop that never happened.
  Of an object that no root reaches there, `roots`, `referrers`, `object --retained` and the
  desktop app said that it is garbage; they now say that it is not known (`live` null), and
  `async` no longer says that a call waits forever.
- A dump that lost only the threads' stacks, as a Linux core does first when a copy of it
  stopped early: where their memory is missing, `analyze` ruled out deadlocks and other
  problems that the whole dump shows, and where it reads as zeros, the engine crashed. The
  checks now say that they cannot decide (`dump-damaged`), and `stack` says that the
  thread's stack is lost (`stack-not-in-dump`).
- DM0010 ruled out an async hang when calls wait for a lock that nothing holds and neither
  the dump nor this machine has the code that would show whether it is a lock. It now says
  that it cannot decide, and which file is missing (`image-not-found`). A finding of DM0001
  says when it lacks the code that would show whether a catch block already runs.
- A Windows heap dump holds neither the code nor the names in the program's files. On a
  computer without those files, the program's types had no names and no fields, so
  references between its objects were lost, `types` counted all of its types as one, and
  the checks ruled out leaks and async hangs that they find with the files. Types, fields,
  static values and references are now read from the runtime's own records in the dump and
  are the same as with the files. What has no name there is shown by its token, such as
  `Shop.dll!0x02000005`. A check that needs a name to decide says so, and which file is
  missing (`image-not-found`)
  ([a dump from another computer](docs/dump-access.md#a-dump-from-another-computer)).
- A dump did not open when it lacked the page in which the runtime keeps the record of its
  first assembly, also when it lacked a part of its heap besides.
- `stack` said of a stub that .NET makes, such as the one that resumes an async method on
  .NET 11, that the thread is in the method's prolog, or that its map could not be read.
  It now says that no IL belongs to the instruction (`no-map`). The same goes for the stub
  that calls a P/Invoke method, for which `stack` and `method` gave IL offsets although such
  a method has no IL.
- A type had only some of its fields, without a word, when the dump lacks what the runtime
  keeps about the type that one of its fields is declared with: that one and those after it
  were left out. They are now read from the runtime's own record of each field.
- On .NET 11, DM0013 named the P/Invoke method itself as the code that called into
  native code. It now names the method that called it, and the P/Invoke beside it, as on
  .NET 10.
- The same share could read differently in two places, such as 98% in the report and
  99% on the desktop app's Memory page, and a part of less than half a percent read
  as 0%. Every share of memory is now rounded down, in the desktop app and on the
  command line, and one too small for a figure reads as `<1%`, or as `<0.1%` where
  shares have a decimal. A dump that holds next to nothing of the heap no longer says
  that 0.0% of it was read.
- The desktop app gave the times of timers and timeouts to a decimal of the largest
  unit, so that `HttpClient`'s timeout of 100 s read 1.7 min. It now gives the exact
  time.
- The desktop app's Exceptions view counted the exception of a stack overflow twice in
  the sentence over the list: as being thrown, and as one that the runtime made at
  start and never threw.
- `roots`, and the list of what keeps the memory alive, could name a thread's stack
  for a value that a thread-static field of a generic type or a struct holds, on .NET
  9 and later, and say that a garbage collection can free it. The runtime keeps such
  values in arrays, and the address of one is often left on a stack. That address now
  counts for nothing, and the field is named.
- The desktop app's Memory page said that an owner's size counts everything only the
  owner keeps alive. An owner of several objects can free more, since what only
  several of them together keep alive is not in its size. The page now says so.
- On macOS and Arm64 Linux, `memory`, and the desktop app's Memory page, counted
  whatever memory lay right above a thread's stack as part of the stack, such as a file
  that the program maps. A stack ends now where the runtime recorded its end.
- On macOS, a command with `--output` could fail and say that it found no file at the
  output path. The system had not found the file with the text, which had just been
  written beside it. DumpMiner now tries again for up to a second.
- `memory`, and the desktop app's Memory page, left the code that the JIT compiler made
  out of a Linux dump of .NET 10, and counted it as native memory that nothing explains,
  which DM0200 reads. `runtime` had it right.
- `stack`, the desktop app's Threads view, DM0013 and `reproduce` said that optimized
  code no longer keeps an argument or a local whose value they could not read. All that
  is known is that the JIT compiler recorded no location for it: the code can still have
  it, such as a `decimal` whose parts are in several registers. They now say that.
- A field that holds a parameter of a primary constructor was shown by the name the
  compiler gives it, `<name>P`. It is now `name` everywhere, as a property's field already
  had the property's name, and `usages` finds it by that name. The name in the metadata
  stays in `storedName` and in the app's Expert view.
- The field of an F# record or property was shown by the name the compiler gives it,
  `Customer@`. It is now `Customer`, as a C# property's field, in every report and query.
- Sizes read `1 byte` and `1.0 MiB`, no longer `1 bytes` and `1024.0 KiB`.
- In a Linux dump of a crash in native code, or of a stack overflow, what only the stack
  of the crashed thread holds counted as garbage: `roots` said that a collection would free
  it, and it was missing from the live heap. The runtime handles such a crash on another
  stack, and writes the dump from there. The thread's own stack is now read too, from where
  the crash interrupted it.
- In a .NET 11 dump of Linux or macOS, an object that only a thread's stack holds counted as
  garbage when it has a sync block, as the object of a `lock` that threads compete for or
  one that a thread waits for with `Monitor.Wait` has. What only that object holds was
  missing from the live heap with it. ClrMD reads no sync blocks from such dumps, and
  DumpMiner took its word that the object is damaged.
- An object that only a thread's stack holds also counted as garbage when one of its
  references is wrong, as after native code wrote over it: `roots` said so of the very object
  whose damage crashed the program. It is live now when the runtime reports it too.
- `stack` did not say that what a frame holds may be inexact (`stopped-outside-safe-point`) when
  the thread stopped in it between a call of native code and the end of that call's bookkeeping.
- The MCP server could leave a request without an answer that the client could read, when
  the client had cancelled the one before it as its answer was being written: both answers
  came on one line. A client that connects with the newest version of the protocol does
  that when the server takes more than a few seconds to start, and then could not connect.
- An open dump kept memory that nothing used. In the desktop app and the MCP server, the
  process that analysed it held on to what the analysis had left behind for as long as it
  waited for the next request: 7 GB in all for a dump of 4.3 GB. It gives that back after a
  second now, and keeps the 3 GB that make the next questions fast.
- A command could hang after it had printed its result, once in thousands of runs:
  it waited twice at the same time for the engine process to end, and .NET can lose
  one of two such waits.
- In a heap dump of Linux, a page of compiled code that a thread was running could count as
  memory that is only reserved. It was then missing from `memory`'s total and from its code.
  The runtime's dump writer gives such a page the access of the page before it, which can be
  one that is not in use.
- A process with hundreds of threads in exceptions gave a model more than it reads:
  `explain` sent 700,000 characters, and MCP's `analyze_dump` returned 370,000. Of such a
  report both now give the most important findings and say how many more there are.
  `get_finding` and `get_evidence` return the others by ID, and `explain --finding` explains
  them ([what is sent](docs/ai.md#what-is-sent), [tools](docs/mcp.md)). Reports of a usual
  length are given whole, as before.
- The Markdown report of such a process had thousands of lines, and its first heading was
  a list of 400 thread numbers. A sentence now names at most ten threads, and of more the
  first five and how many others there are; the report shows ten pieces of evidence of a
  kind for a finding and says how many more the JSON report has. The desktop app lists ten
  at first too, with a button for the rest.
- When thousands of async calls wait for a `SemaphoreSlim` or a `TaskCompletionSource` that
  can still let them go on, the verdict said only that no known problem was found. It now
  adds which method's calls wait, how many there are, and for what
  ([DM0010](docs/rules/DM0010.md#many-calls-whose-wait-can-end)).
- In a Windows minidump, a method of an assembly that the program loaded from memory was
  shown without its type, as `?.Stretch`, and was not taken for the program's own. Such a
  dump has the whole name of each method on its stacks, which is now shown.
- `method` showed `0x00000000` for the exception that the precompiled wrapper of an async
  method catches on .NET 11, where the runtime keeps no token for it. It is
  `System.Exception`.
- DM0014 and `method` failed on a dump of .NET 10 or earlier when a profiler had
  given a method a `catch` of a type it added to the module. They now show such a
  type by its token. On these dumps DM0014 also finds a branch that leaves a `try`
  or a handler without `leave`, and no longer reports a method that works as broken
  because its local variables' signature, or a method it calls, was added too.
- DM0106 reads the HTTP handlers of .NET 5 to 8. On .NET 5 to 7 it failed or
  missed most dropped handlers, and on .NET 8 the ones that only idle connections
  kept. On all four it could count a handler as dropped while a response was still
  read from it.
- On Linux, a dump of .NET 8 or an earlier runtime could end the engine that reads it, so
  most rules said nothing: always when the program uses Entity Framework Core and a rule
  read its thread-static fields, and now and then in any other program. The runtime's data access
  library follows null pointers there: for the thread-static fields of a module that keeps
  no object in one, for the heap's free space, and for some addresses that are no objects.
  It is no longer asked for these.
- A program's own class named `System.Threading.Lock`, which packages bring for .NET 8, was
  taken for the one that .NET has since version 9, so that `locks` and the checks could not
  always tell which lock a thread waits for.
- No static field was read in a heap dump that .NET 7 or 8 writes on Windows, since such a
  dump lacks the runtime's record of which types it has made. What a static field keeps was
  then shown as held by a GC handle alone, and `threadpool` showed no pool.
- On .NET 8 and earlier, the queues of the thread pool's workers were left out of
  `threadpool` and of the work items that DM0007 counts, which could then rule out a
  starved pool. The runtime's list of these queues has another name there.
- On .NET 8 and earlier, `runtime` could show the value of another type's field for a
  static field of a generic type, or of a type made while the program ran. The runtime
  keeps those elsewhere, so they are now shown as not read, and a note says why.
- In dumps of .NET 8 and earlier, DM0013 called `Environment.FailFast` a crash in native
  code, without its message, and DM0001 took an exception for a handled one while the catch
  block that threw it again with `throw;` still ran. The runtime of these versions does both
  in code of its own, which leaves other frames on the stack.
- On Linux, `memory` counted all that .NET 8 and earlier reserve for compiled code as
  committed, up to 750 KiB more than was in use.
- In a Windows heap dump, `disasm` and `method` lacked the machine code of a generic method,
  or of the stub that resumes an async method on .NET 11, when it was compiled ahead of time
  into the file of another module.
- A generic type with an array of another generic type among its arguments could be shown
  with a part of its name twice, as in `Table<Pool<Item[]>[], Shop>Order, Shop`. ClrMD loses
  its place in such a name, so it is read from the metadata now.
- `object` and `runtime --type` showed a field as an empty struct of type `System.Void`
  when the process had never loaded the field's class, such as the `EventHandler<T>` of an
  event that nothing subscribed to. It is a reference, and null. For a class
  of the same module `object` said that the field is of type `Object`; now it gives no type.
- `reproduce` gave a field of a type such as `int?` the value 0 when it had none, and noted
  for one with a value that `System.Int32` has no field `hasValue`. The field now gets what
  it had.
- In a minidump, most types that the process had loaded counted as not loaded: the
  runtime's library stops listing the types of a module at the first one that the dump
  lacks. `metadata` and `whatis` give the method tables of the others now, and `decompile`
  links the methods that the process had loaded.
- On Linux and macOS, `method`, `disasm` and what else takes a method's address could
  end without a word when no method is there: at a method table, inside an object, on a
  thread's stack, in memory that the garbage collector keeps free, at an object of the
  runtime itself, in the file of an assembly, at a `DynamicMethod` that the program has
  let go of, or next to one of the types that .NET 11 makes for async methods. The
  runtime's data access library follows null pointers there, on .NET 6 to 11. In a few
  heap dumps of .NET 8, DM0001 gave it such an address for a call of the runtime's own
  code, and then decided nothing about the dump's exceptions. What an address holds is
  checked first now.
- On Linux and macOS, `method` could end without a word at the code that the runtime
  writes to call the handlers of an event that has several. The runtime's data access
  library looks for a map to IL there as if the code were a method of the program.
- `runtime --type` and the desktop app's view of a type named no method for the slots of a
  method table on .NET 8 and earlier: the runtime's library says there only which method
  compiled code is of, and most slots lead to a stub.
- Where a Linux or macOS dump lacks a page that the runtime needs to walk a thread's stack or
  to describe the methods on it, the thread looked like one that waits for nothing, and
  DM0003 ruled a deadlock out that was there. The checks now say that the dump is damaged and
  what cannot be found, and `locks` is `partial` instead of a complete list without them. When
  only the type of the locked objects is lost, the deadlock is found.
- Where a dump lacks what the runtime keeps of a type's base type, the type got fields of
  another type next to its own. On Linux, the analysis of such a dump of .NET 8 could end
  without a result. A dump of .NET Framework has such types too: those that the process
  never loaded from a precompiled assembly.
- An object whose fields all hold the object itself looks like a type that is its own
  base type. A command that came to one as a type, as the walk through a heap of which the
  dump lacks parts can, ended without a word. It is no type now.
- With the desktop app's window zoomed far in, a long type name in what keeps an object
  alive could make the whole page scroll sideways. Such a name now wraps.

## [2.2.0] - 2026-12-23

DumpMiner 2.2 answers questions about the objects on the heap by the values of
their fields, opens Linux dumps on Windows with the reports that DumpMiner on
Linux gives, and follows async calls that .NET 11 runs without a state machine.
The JSON formats are at `schemaVersion` 1.2, which only adds to 1.1.

### Added

- Heap queries: `dumpminer query` finds the objects of a type, or of the whole
  heap, by the values of their fields, or counts them by those values, and says
  what holds them. Ten queries come with it, whose numbers can be changed:
  objects by the value of a field, how many objects have each value, a key
  loaded again and again, the biggest collections, collections that are nearly
  empty, objects that were disposed and are still alive, a text in strings,
  events with many subscribers, and the web requests that an ASP.NET Core app has
  not finished, one by one or by endpoint. `dumpminer queries` lists them, and
  `dumpminer fields` lists the fields that a query can use for a type. A query
  is a JSON file that can be saved, changed and kept with the code
  ([heap queries](docs/heap-queries.md)).
- Queries in the desktop app, under Heap: the same ones, each a form whose types,
  fields and enum names are picked from what the dump holds, so that no name has
  to be known. Each value of a field leads to the objects that have it, and the
  expert view gives the command that asks the same.
- MCP tools for the same: `query_heap`, `list_fields` and `list_queries`. What is
  in strings stays withheld, and a query that compares it is refused, unless the
  server runs with `--include-object-contents`. A model that answers a question
  about a dump (`dumpminer investigate --question`, Ask AI) can use `query_heap` and
  `list_fields` too.
- `--program <folder>` in every command that opens a dump, which only `reproduce`
  had: the folder with the program's files, such as its publish folder, for the
  code a dump leaves to them. A dump read on a computer that did not write it now
  gives the report of the one that did. The folder is searched with its
  subfolders, and only files of the builds the dump records are used. MCP's
  `open_dump` takes it as `programFolder`, and `mcp --program` sets it for every
  dump. The desktop app names the files that are missing under the verdict and
  offers to choose their folder.
- Linux dumps open on Windows, in the desktop app, the command line and MCP, with
  nothing to set up: the DAC that Microsoft builds for this is downloaded from its
  symbol server. The reports are the ones DumpMiner on Linux gives. Dumps from
  Alpine and Arm64 Linux open there too. It needs a .NET that Microsoft built, not
  one from a distribution's own packages.
- `programFiles` in the JSON of every report about a dump, in `info` and in
  `open_dump`'s result: how many of the program's assemblies there are, how many
  can be read, and which files are missing or are another build.
- Async calls that .NET 11 runs without a state machine (runtime async), as its
  own libraries and ASP.NET Core do. `async`, `list_async` and the desktop app
  list each suspended method by name inside its chain, so one chain runs from a
  socket through `HttpClient` and the program's methods to the server's request,
  and say for each call whether it can still go on. SOS's `dumpasync` ends the
  chain where such a call starts and names no method.
- DM0010 (async hang) follows these calls, and also calls that await a
  `ValueTask` with no task behind it, such as a read of a channel, a pipe or a
  socket. DM0006, DM0009 and DM0106 follow calls through runtime async too, and
  `threadpool` names the method that a queued one resumes. A program built with
  state machines and the same program built with runtime async give the same
  findings, which the tests check on every scenario with async methods.
- The MCP server is in the [MCP Registry](https://registry.modelcontextprotocol.io)
  as `io.github.dudikeleti/dumpminer`, and nuget.org lists its package among MCP
  servers. A client that adds servers from either starts it without installing
  DumpMiner first; it needs the .NET SDK 10 or later
  ([setting up](docs/mcp.md#setting-up)).

### Changed

- An async lambda or local function is named as the compiler names it, such as
  `Shop.Orders+<>c.<Load>b__0_0`, in findings and lists: it was named
  after its state machine.
- An async method of a generic type has one name whatever the type arguments,
  such as `Shop.Cache.LoadAsync` rather than `Shop.Cache<System.String>.LoadAsync`,
  so DM0010 counts its calls together. `async` still lists each state machine's
  type.
- DM0010 reports up to 20 methods, not 5, and says how many it left out: with 5,
  a lock that was never released could be missing from the report without a word.
- The JSON documents are at `schemaVersion` 1.2, which only adds to 1.1; the
  schemas of 1.1 stay as 2.1.0 released them, in `schemas/1.1/`.
- The macOS disk image is about a fifth smaller, with the same app in it: it is
  compressed with LZMA instead of zlib.
- The app, the release archives and the .NET tool no longer carry the XML
  documentation files of DumpMiner's own assemblies.

### Fixed

- On a computer without the dump's .NET, the machine code of some of .NET's own
  methods could be that of another system's build, and stack frames in them could
  lose their names. About a fifth of .NET's assemblies have the same timestamp and
  size for Linux and macOS, and Microsoft's symbol server keeps one file for both.
  DumpMiner now recognizes the other one and takes the right file out of
  Microsoft's package of the runtime on nuget.org.
- On Windows, DumpMiner processes that downloaded the same file at the same time
  into one symbol cache could fail to read it, so that a report lacked what the
  file holds. They now take turns, and a file is downloaded once.
- `modules --image` could show the checksum and the signature size of another copy
  of a file than the one the process loaded, when it read parts the dump lacks from
  a copy that is signed on its own, as those on Microsoft's symbol server are. It
  now shows the dump's, and says that the file is another copy.
- The native stack of a Linux thread that was reading the clock, as `Stopwatch`
  and `DateTime.UtcNow` do, ended at its first frame, with no module or function.
  That code is in a shared object the kernel maps into every process and no list
  of files names (`linux-vdso.so.1`); DumpMiner now reads it from the dump.
- An `int?` field, or another nullable number, in a Windows dump of .NET 10 is
  shown with its value in an object's fields, its memory layout and a comparison
  of two objects, and not as a struct that the dump does not describe. The
  runtime's library does not name such a type, so DumpMiner reads it from the
  metadata.
- The stack an exception was thrown through could lack frames, with nothing to say
  so, when the dump did not hold what describes their methods, as a Linux heap dump
  often does not for .NET's own precompiled methods, or when a dynamic method threw.
  `exceptions`, `object` and the findings now give every frame that the runtime
  recorded, each with the name the runtime gives its method. SOS's `pe` leaves some
  of them out of Windows dumps of .NET 10.
- What DumpMiner shows of a generic struct in a field, such as a
  `KeyValuePair<string, T>`, could depend on what it had read from the dump
  before: its fields, or that the dump does not describe the type. It is now the
  same every time. Where the runtime's library gives only the struct's generic
  definition, the fields are shown only if every instantiation has them at the
  same places; before, a struct with fields of several sizes and no references
  could be read at the wrong ones.
- On Windows, `reproduce` could fail when two ran at the same time, saying that
  the program's files could not be read: each could drop the other's permission to
  read a folder that both use. They now take turns to give and take it back.
- An async method that .NET 11 runs without a state machine can stand in two
  frames of a stack in a row: its own code, and a wrapper the runtime writes
  around it. `stack` gave the wrapper an IL offset that is not the method's, and
  so could show a wrong source line, and listed the wrapper's own locals under the
  method's names and types. It now says that the frame is the wrapper, and
  `method` no longer maps the wrapper's machine code to the method's IL.
- In a Windows dump of .NET 10, `async` could name an await that was already over
  as the one a call waits at, and no object that it waits for, and DM0010 did not
  report such a call that waits forever. This happened after an await of a
  `ValueTask` of a number or a `bool`, as in `HttpClient`'s own methods, because
  the runtime's library gives no type for its awaiter.

## [2.1.0] - 2026-12-19

DumpMiner 2.1 shows, byte by byte, how the runtime lays out what it keeps in
memory: an object's header word and its sync block, arrays and strings, GC
handles and the finalization queue, a type's method table, and a struct in a
box, an array and a field, each read as the dump's own runtime version defines
it. The JSON formats are at `schemaVersion` 1.1, which only adds to 1.0.

### Added

- The memory layout teaches the object header word: a number's bytes are shown
  as memory holds them and turned around as the number reads (little-endian);
  each of the header word's 32 bits can be chosen, which marks its byte and its
  row and gives its mask; and a sync block index leads to its entry, as SOS
  `syncblk` reads it: holder and recursion, the threads waiting to take the lock
  and those in `Monitor.Wait`, the hash code, the `System.Threading.Lock` and
  interop data. The expert view gives the names, masks and shifts of
  `syncblk.h`.
- `object` reports the sync block entry an object's header names
  (`header.syncBlock`) and, for a string on .NET Framework or .NET Core up to
  3.1, what the runtime noted of its characters (`header.stringChars`).
  `sync-blocks` lists the threads in `Monitor.Wait` on each object and its hash
  code.
- The memory layout explains arrays and strings byte by byte: an array's length
  and the 4 bytes after it, and for an array of several dimensions or a `T[*]`
  each dimension's length, lower bound and indexes, with the formula that puts
  an element in storage; each element or UTF-16 code unit can be chosen or
  stepped through, with its indexes, bytes and value, a struct element's fields
  and a surrogate pair's character. `object` reports the size the heap rounds an
  object up to (`layout.alignedSize`).
- `handles` reports where each handle's slot lies in the handle table
  (`slot`: segment, slot number, block, the block's type byte, and the data
  block of a dependent handle) and each segment's blocks by type (`segments`).
  The desktop app shows a handle's slot and its segment's blocks.
- `finalizer` reports where the queue holds each object (`part`, `slot`,
  `heap`), each queued object's place in the order the finalizer thread takes
  them (`order`), and each heap's queue as its parts lie in memory (`queues`).
  The desktop app draws the parts, says why a ready object is f-reachable and
  gives each its place in that order.
- `runtime --type` lays a type's method table out byte by byte (`layout`) as
  each runtime from .NET Framework 4 and .NET Core 1.0 to .NET 11 defines it:
  the garbage collector's descriptor in front of it, the fixed part's members,
  the flags bit by bit and the optional members; and gives a struct's bytes as
  they lie in a box, an array and a field (`struct`). `object` gives the fields
  of an array's struct elements (`layout.element`). The desktop app shows the
  method table byte by byte, each bit of its flags with its mask, the tests by
  which the runtime tells an array, a string, a struct and an interface, and a
  struct's first byte lined up in a box, an array element and a field, with each
  field's offset from each address. The expert view gives the names of
  `methodtable.h` and the SOS commands that print the same.

### Changed

- The JSON documents are at `schemaVersion` 1.1, which only adds to 1.0; the
  properties it adds are null when a 1.0 document is read. The schemas of 1.0
  stay as 2.0.0 released them, in `schemas/1.0/`.

### Fixed

- The memory layout of a one-dimensional array whose index starts at another
  number than 0 (`T[*]`, made by `Array.CreateInstance` with lower bounds)
  showed the length and lower bound it keeps after the array's length as
  padding.
- Such an array was named as ClrMD names it, with angle brackets:
  `System.Int64<*>` for a `long[*]`. Every report, list and search now names it
  `System.Int64[*]`, as the runtime and SOS do.
- The number of threads in `Monitor.Wait` on an object came from the runtime's
  data access library, as SOS takes it, which counts 1,000 whenever a thread
  waits up to .NET 10, and 0 on .NET 11. DumpMiner now reads the sync block's
  own list of waiting threads, and on 64-bit .NET 8 to 10 also the hash code
  the sync block holds.
- A thin lock in a header word of .NET 7.0.0 to 7.0.10 or a .NET 8 preview was
  read with the layout of .NET 7.0.11 and later, which named the wrong owner
  thread. The header words of .NET Core 1.0 to 2.2 now show their app domain
  index, as those of .NET Framework do.
- A string on .NET Framework or .NET Core up to 3.1 was said to have had
  `GC.SuppressFinalize` called on it when the runtime had only noted its
  characters in the same bit.
- On Windows, package managers such as winget uninstall the app without opening
  the uninstall wizard: the installer now writes the silent uninstall command
  (`QuietUninstallString`) next to the one that opens the wizard.
- The macOS app declares macOS 14 as the oldest system it runs on, as its .NET
  host requires. It declared macOS 13, where it opened but could not start its
  host.
- `handles`, and everything that reads the handle table, failed on a .NET 9 or
  later dump of a process that loaded a collectible assembly: the runtime gives
  such an assembly's objects weak interior pointer handles, a kind DumpMiner did
  not know. They are listed as `weak-interior-pointer` (and Android's Java
  interop handles of .NET 10 as `cross-reference`), with the pointer each one
  keeps up to date.
- `whatis` and Ctrl K did not find the method table of a type of a collectible
  assembly, nor an address in the loader heaps such an assembly keeps apart
  from its domain's.

## [2.0.0] - 2026-12-18

DumpMiner 2.0 is a rewrite. Version 1.x was a WPF application for Windows; it
stays on the `legacy/wpf` branch and the `v1-wpf` tag. 2.0 reads a .NET memory
dump with an engine that runs analysis rules, says what went wrong and cites the
evidence in the dump, and offers the result as a command-line tool, an MCP
server for AI agents and a desktop app for Windows, macOS and Linux.

### Added

- `async`, `list_async` and the desktop app's Async calls say whether each live
  async call can still go on, with the checks of rule DM0010 and for every call,
  not only those the rule reports: `hung` (nothing but calls that wait reaches
  what they wait for), `unheld-lock`, `only-static-fields`, `not-checked` or
  `can-end`, counted for each method; a chain that starts at a
  `TaskCompletionSource`'s task, a `SemaphoreSlim` wait or a task never started
  names the root that can complete it, or the field that keeps the lock.
  `async --wait` and `list_async`'s `wait` list only the chains of one verdict.
  Before, a call that waits forever and one that waits for a reply looked the
  same.
- AI help can call `list_async`, `get_threadpool`, `list_timers` and
  `list_sync_blocks` when it answers a question, so it can tell why async calls
  do not go on, what the thread pool runs and which locks are held.
- `modules --image`, the MCP tool `list_modules` with `image`, and **About its
  file** in the desktop app's Modules view read what each module's file says
  about itself: PE headers (machine, time stamp, ASLR, DEP and Control Flow
  Guard), CLI and ReadyToRun headers, assembly identity and attributes (file and
  informational version, commit, repository, target framework), the debug
  directory (PDB path, ID and age, deterministic build, embedded PDB), whether
  the header points to an Authenticode signature, imports, exports and the
  version resource. Parts the dump lacks are read from a file of the same
  build, and the report says which file. The Plain view tells it in sentences;
  the Expert view lists every field as the file stores it.
- AI help's note on how often it is right names the model it measured, the
  day, and three lines: with the checks' results; on its own, with how often it
  named a wrong problem; and false alarms. "Compare the measured models" opens a
  table of every measured model on the same 37 corpus dumps, strongest first,
  each score with its 95% range: `qwen3.5:9b` on Ollama and four models of the
  OpenAI API. On a narrow window each model's scores go under its name.
- The expert view and the JSON of `object` show each field as `dumpobj` does:
  the name as metadata stores it (`<Name>k__BackingField`), the declared type
  of a reference, the declared type's method table and the field's token; GC
  handles show the object's address, size and SOS's kind name; modules show the
  runtime's module and assembly addresses, layout and size, as
  `clrmodules -v` prints them; segments show exact sizes and where each part
  ends. Type names are written in full in the expert view and as C# writes them
  in the plain view.
- The JSON of `object` gives an array's element method table and where each
  struct element is held, as `dumparray` prints them, and the expert view offers
  `dumpvc` with them. The JSON of `diff` also gives its verdict with exact byte
  counts (`exactText`), which the expert view shows. A rule's sentences, the
  arguments of a finding's message and the titles of its counters give their
  sizes to the byte too (`exactMessage`, `exactText`, `exactTitle`), so the
  expert view states every size of the report in one form.
- An object's memory layout: the JSON of `object` and MCP's `get_object` say
  where each part of the object lies, from the header word in front of it, with
  its bytes (withheld from MCP unless it includes object contents), and the
  desktop app draws it, byte by byte, with the header word bit by bit as the
  runtime that wrote the dump lays it out. A reference on a thread's stack that
  points inside an object, as a `ref` or a `Span<T>` does, has the address it
  holds (`interiorAddress` in `stack` and `roots`), and the desktop app opens
  the layout with that byte marked, from the stack or from an address typed in
  the palette.
- Analysis rules, each with a stable ID, run by `dumpminer analyze` and every
  other front end, and listed by `dumpminer rules` (`docs/rules/README.md`):
  - Threads, locks and exceptions: exception in flight (DM0001), unhandled
    exception (DM0002), deadlock (DM0003), lock contention (DM0004), blocked
    finalizer (DM0005), sync over async (DM0006), thread-pool starvation
    (DM0007), excessive threads (DM0008), unobserved task exception (DM0009),
    async hang (DM0010), high CPU (DM0011), exception storm (DM0012).
  - The managed heap: event subscribers kept alive only by the event (DM0100),
    collection that only grows (DM0101), memory held by one root (DM0102),
    finalization queue backlog (DM0103), fragmented large object heap (DM0104),
    timer leak (DM0105), HttpClient created per use (DM0106), memory cache
    without a size limit (DM0107), database context that lives as long as the
    app (DM0108).
  - The process's memory: native memory outside the runtime (DM0200). Where
    the dump tells the allocations apart (glibc's own mappings of large
    `malloc` blocks, Windows allocation bases), it cites the sizes many of
    them share, names the allocations nothing points to the start of, from a
    scan of all the memory the dump holds and every thread's registers, as a
    leak checker does, and names the types of the managed objects that hold
    pointers to them. The evidence lists the first 20 of those allocations by
    address, each with its header's address and its size, to open in the
    memory view or read with `db`.
  - Crashes: fatal error (DM0013), a stack overflow, a call to
    `Environment.FailFast` or a crash in native code. A native crash names the
    address the faulting instruction accessed and why it could not (from a
    Linux core's signal information or a minidump's access violation record),
    and the module and function where it faulted, read where the
    thread's signal frame or exception dispatch says it was interrupted; it
    says when a crash in the runtime's own code happened during a garbage
    collection, which most often means a damaged managed heap, and quotes the
    message glibc recorded when it aborted, such as for a double free.
    `SIGBUS` counts as a crash. On x64 Windows and Linux it explains the fault
    from the registers of the code that faulted: the instruction, the address
    it accessed and what is there (null, a garbage pointer, the stack guard
    page, memory not mapped, reserved or protected), the managed argument or
    local that holds the same pointer, and for a jump to an address with no
    code, the call that went there. On Windows it reads the exception record
    that the exception dispatch leaves on the thread's stack when the dump
    file has none, as in the crash dumps the runtime writes. On Windows it
    also explains an unhandled C++ exception (its type, and the message of a
    `std::exception`), a fail-fast with its reason code, naming the function
    whose stack buffer overran, and a damaged heap, from the heap's own report
    of the failure.
- Native frames are named as native debuggers name them: by an ELF module's
  full symbol table or its separate debug file (found by build ID, by
  `.gnu_debuglink`, next to the module or in the symbol cache), by a Windows
  module's PDB (its procedures, or its public symbols), else by the module's
  exports; `symbolFrom` says which, for a frame and for where a crash faulted.
  For a .NET runtime's own ELF modules, the parts of the debug file that name
  functions (about 2 MB of libcoreclr.so's 130 MB) are downloaded from the
  symbol servers unless `--offline`. C++ names are decoded, as
  `WKS::gc_heap::mark_object_simple`. AI help hides a native function name
  that reads as a sentence, as it hides other names from the dump.
  In a Linux core, frames in the dynamic loader (`ld-linux-x86-64.so.2`), which
  ClrMD does not list, are named too, so a thread inside `dlopen`, such as one
  running a library's initializer, shows the whole call.
- `modules`, the MCP tool `list_modules` and the desktop app's Modules view list
  the native libraries of a Linux or macOS dump, which are not PE files: each
  ELF file or Mach-O image with its address, size, build ID and, for .NET's own
  libraries, the version they stamp into themselves.
- The analysis report: a verdict, findings with their severity, confidence and
  links to the evidence (threads, stacks, objects, GC roots), and the outcome of
  every rule, with the problems ruled out and the checks that could not decide.
  As Markdown, JSON or SARIF 2.1.0; every JSON output has a published JSON
  Schema, which `dumpminer schema` writes. The JSON formats are at version 1.0:
  a later minor version only adds properties and values of open enums
  (`docs/analysis-report.md`).
- Dumps of .NET processes on Windows, Linux and macOS, each read on the system
  it was taken on, and of .NET Framework processes on Windows. The runtime's DAC
  is found on the machine or downloaded from symbol servers into a verified
  cache; `--offline` keeps DumpMiner off the network. Each dump is read in an engine process of its own,
  so a damaged dump that crashes the DAC ends only that engine, and an analysis
  still reports the rules that finished.
- Command-line commands that look inside a dump, each with JSON output: `info`,
  `threads`, `stack` (a thread's frames with their arguments, locals and the
  objects they keep alive), `locks`, `types`, `objects`, `object`,
  `compare-objects`, `roots`, `referrers`, `handles`, `finalizer`, `segments`,
  `exceptions`, `runtime`, `whatis`, `modules` (and `--extract` to write them
  back as files), `method` (IL and native code), `decompile` (C#) and
  `metadata` (`docs/cli.md`). Every list that options page through has one
  shape in JSON, its `items` with `total`, `skip` and `truncated`.
- `method` reads where the GC information lets the runtime stop the code for a
  garbage collection (safe points and interruptible ranges), and `stack` and
  `roots` mark the frame a thread was stopped in elsewhere, as in a prolog or an
  epilog, where the references the runtime reports for it may be wrong. They also
  mark the frames whose GC information neither the dump nor the module's file
  holds, as on a Windows heap dump, of which the runtime reports nothing, and
  `roots` no longer says an object such a frame may hold can be freed. GC
  information missing from a heap dump is read from the module's file.
- `method` shows the IL the runtime compiles: a body a CLR profiler gave the
  method with `SetILFunctionBody`, or a ReJIT version, is read from the dump and
  marked as such, beside the IL the module defines; on .NET 11 and later the
  references and strings a profiler added are named from the runtime's metadata
  in the dump. It checks that IL as the runtime would (body header, local
  signature, tokens, exception clauses, and the evaluation stack and its types
  with ILVerify) and says what the runtime does with each problem: rejects the
  method, cannot resolve a token, throws, or runs IL that is not type-safe.
  Rule DM0014 (invalid IL) ties an `InvalidProgramException`,
  `BadImageFormatException`, `TypeLoadException` or `MissingMethodException` to
  the method and the problem in its IL, reports threads that run type-unsafe IL
  a profiler wrote and the exceptions it throws, and finds broken IL a profiler
  gave a method before anything calls it.
- Memory: `memory` shows where the process's memory goes, each byte counted
  once; `retained` shows what keeps the heap alive, by root and by owner;
  `whatif` shows what removing some references would free; `diff` compares
  dumps of one process and shows what grew and what keeps it alive.
- `reproduce` runs the program's own frames of a dump's exception again in a
  sandbox, on Linux and Windows, with the arguments and state the dump holds,
  and says whether they throw it again, and with `--fixed` whether a fixed
  build still does.
- Optional AI: `explain` has a language model explain the report, and
  `investigate` has it investigate the dump with DumpMiner's tools or answer a
  question about it. Every statement is checked against the results it cites,
  and the ones they do not support are shown as rejected. A model on the machine
  through Ollama is the default; OpenAI and other OpenAI-compatible services
  work too, and `--dry-run` shows what would be sent. `eval` and
  `eval-investigate` measure the rules and a model's investigations on a
  labelled dump corpus.
- `dumpminer mcp`, an MCP server that gives AI agents the analysis and the same
  views of a dump as the command-line commands, as tools. By default it replaces
  file paths with file names or `<path>`, and leaves out exception messages and
  the text of strings; it writes files only with `--write-files-to`, and runs code from a
  dump only with `--allow-reproduce` (`docs/mcp.md`).
- The desktop app, for Windows x64, macOS on Apple silicon and Linux x64: open a
  dump, follow the rules as they run, and read the verdict, whose words open the
  evidence they cite. A Memory tab draws where the memory goes and what keeps
  the heap alive; a Compare tab finds what grows across dumps; Threads, Heap,
  Code and Modules tabs show lock graphs, stacks with arguments and locals,
  objects, their references as a graph, what a fix would free, C#, IL and
  native code, and modules. It has an Expert view with addresses and SOS
  commands, a Ctrl K palette, four themes, an optional Ask AI panel, and it
  updates only when asked (`docs/desktop.md`).
- Ways to install (`docs/install.md`): the desktop app's installers (a
  per-user installer for Windows, a `.dmg` for macOS, `.deb` and `.rpm`
  packages for Linux); self-contained command-line archives,
  `dumpminer-<version>-win-x64.zip`, `dumpminer-<version>-linux-x64.tar.gz` and
  `dumpminer-<version>-osx-arm64.tar.gz`, which need no .NET; and the .NET tool,
  `dotnet tool install --global dumpminer`. Each release lists the checksums of
  its files in `SHA256SUMS` and attests where they were built.

### Changed

- DumpMiner runs on Windows, macOS and Linux; 1.x ran on Windows only.
- The license is the Apache License 2.0; versions up to and including 1.x were
  released under the MIT License.

### Removed

- The WPF application of 1.x. No 1.x code is in 2.0.
