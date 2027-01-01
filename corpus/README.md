# Dump corpus

A generator for memory dumps of small .NET programs whose problem is known in
advance. Each dump comes with a `labels.json` file that states the ground truth:
what is wrong, and the facts a correct analysis must find (thread IDs, types,
counts, methods).

DumpMiner uses the corpus to test its engine on real dumps and, as analysis rules
are added, to measure how often each rule is right. Dumps are generated on demand
and never committed: they are large, and even synthetic dumps should not live in
the repository (see [SECURITY.md](../SECURITY.md)).

## Scenarios

| Scenario | Problem | How the dump is taken |
|---|---|---|
| `idle` | none (control case: any finding is a false positive); the waiting worker's stack points into a buffer of numbers at an element that holds the method table of `System.Object`, where no object starts, and is all that references the worker's work item | live |
| `unhandled-exception` | `NullReferenceException` thrown in `OrderService.Apply` on the `OrderProcessor` thread | crash dump written by the runtime |
| `rethrown-exception` | `ForecastPublisher.Publish` throws a `StationException` on the `Publisher` thread; the catch block of `ForecastPublisher.Run` writes how far it came and throws it again, and nothing else catches it | crash dump written by the runtime |
| `imported-order-crash` | `NullReferenceException` in `Greeting.For`, which reads the name of the customer of an order that has none; three of the program's 420 orders have none, and all three were imported, as were five of the others: a [crash program](#programs-with-many-objects), compiled as a release build | crash dump written by the runtime |
| `tea-shop` | `NullReferenceException` in `ReceiptMailer.Send` of [`TeaShop`](TeaShop), a program of its own that knows nothing of DumpMiner; its nightly run mails the receipts of 4,000 orders, of which 26 came from a marketplace, whose import sets no customer. The .NET 10 dump is the one that [releases have to practise on](../docs/practice.md) | crash dump written by the runtime |
| `static-constructor-crash` | `TypeInitializationException` thrown in `TollBooth.Charge` on the `TollCollector` thread, because the static constructor of `TollTable` failed when the booth opened: `TollTable.Read` had thrown a `FormatException` on a price that is no number. .NET 11 keeps the stack of that one only as text | crash dump written by the runtime |
| `failed-tasks-crash` | `AggregateException` of three failed tasks, thrown in `InvoiceImport.Run` on the `Importer` thread; the first is a `NullReferenceException` in `InvoiceImport.Label`, which reads the name of an invoice's payer, null in one invoice of 241 | crash dump written by the runtime |
| `missing-library-crash`, `missing-library-text-crash`, `missing-library-expression-crash` | `DllNotFoundException` that the runtime raises in a call of `PriceEngine` to a native library that is not there; the second passes a string, so the runtime looks for the library while it prepares the code that converts the text; in the third a compiled expression makes the call | crash dump written by the runtime |
| `wrong-cast-crash` | `InvalidCastException` that the runtime raises in `PriceEngine.Limit`, which unboxes a string as an `int` | crash dump written by the runtime |
| `missing-assembly-crash` | `FileNotFoundException` that the runtime raises in `PriceEngine.LoadPlugin`, which loads an assembly that is not there | crash dump written by the runtime |
| `async-void-crash` | `InvalidOperationException` thrown in the `async void` handler `ShipmentNotifier.OnShipped` and rethrown on a thread-pool thread, whose stack does not show the handler | crash dump written by the runtime |
| `stack-overflow` | Linux and Windows only: on the `MenuBuilder` thread, `Breadcrumbs.Trail` and `Breadcrumbs.Prefix` call each other until the stack runs out, because a category was moved under its own child | crash dump written by the runtime |
| `fail-fast` | Linux and Windows only: on the `LedgerPoster` thread, `LedgerBook.Post` calls `Environment.FailFast` with a message and an `InvalidDataException`, because a journal batch is out of balance | crash dump written by the runtime |
| `native-crash` | Linux and Windows only: on the `ImageEncoder` thread, `PixelBuffer.Clear` passes a null pointer to the C runtime's `memset` through P/Invoke, which writes at address 0 (`SIGSEGV` on Linux, an access violation on Windows) | crash dump written by the runtime |
| `damaged-reference` | Linux and Windows only: a copy from native code overwrites the reference to a truck in `WeighTicket` with `0x424242424240`, and `WeighTicket.NetKilograms` calls a virtual method on it on the main thread: the runtime's code that counts the types of such calls reads the type there and faults, without a managed exception (`SIGSEGV` on Linux, an access violation on Windows) | crash dump written by the runtime |
| `data-run-as-code` | Linux and Windows only: on the `CampaignPricing` thread, `Campaign.DiscountPercent` calls a function that the program compiled to a page of memory and never made executable, right after the page of one that it did (`SIGSEGV` on Linux, an access violation on Windows) | crash dump written by the runtime |
| `null-callback` | Linux and Windows only: on the `ShelfPlanner` thread, `ShelfSorter.Sort` uses a function pointer that is null, because no extension exports the function and the result that says so was not looked at. On Linux it passes the pointer to the C library's `qsort`, which calls address 0 (`SIGSEGV`); on Windows it calls it itself (an access violation) | crash dump written by the runtime |
| `fail-fast-in-catch` | Linux and Windows only: on the `PhotoUpload` thread, `PhotoStore.WriteIndex` catches the `IOException` of a full disk and calls `Environment.FailFast` with it: the exception was caught, and the call ended the process | crash dump written by the runtime |
| `native-crash-in-catch` | Linux with the GNU C library only: `PhotoStore.WritePhoto` catches the `IOException` of a full disk, and its catch block clears a null pointer through `PixelBuffer.Clear`, which crashes as in `native-crash` while the thread still holds the exception it caught | crash dump written by the runtime |
| `deadlock` | two threads take the same two locks in opposite order | live |
| `deadlock-three-way` | three threads wait for each other in a cycle; no two of them wait for each other directly | live |
| `threading-lock-deadlock` | the two-thread deadlock on `System.Threading.Lock` instances instead of `lock (account)` | live |
| `deadlock-lock-and-tasks` | `DayClose.Close` holds the lock on a `DayBook` and waits in `Task.WaitAll` for four bookings, each of which needs that lock: a deadlock with a single lock | live |
| `deadlock-mixed-waits` | six deadlocks of a print shop's threads, each through something other than a `lock`: a `ReaderWriterLockSlim` held to write, a cancellation callback whose registration is being disposed, `Thread.Join`, an async method that continues a `Task.Run`, a reader kept out by a waiting writer, and a `Task.Wait` that gives up after half an hour | live |
| `deadlock-through-signals` | five deadlocks in the print shop's bindery: `FontUse` runs the static constructor of `Fonts`, which joins `FontReader`, which waits for that constructor to end; `PaperUse` gives a static field of `Papers` its value, for which it joins `PaperReader`, which reads that field; `FoldClear` holds a lock and waits for an event that only `FoldingMachine.Stop` sets, and `FoldStop` waits in `Stop` for the lock; `BookClose` holds a lock and waits for a task that has run but for its child task, which waits for the lock on `BookIndex`; `DeskClose` joins `DeskPack`, which waits with `Monitor.Wait` for a book that `DeskClose` puts on the `PackingDesk` only after that | live |
| `writer-lock-contention` | eight threads wait to read a `DepartureBoard` whose `ReaderWriterLockSlim` the thread `TimetableImport` holds to write for ten minutes, while it imports a timetable; five more wait to read a `FareTable` whose lock the thread `FareAudit` holds in upgradeable mode, in `PriceOf`, the method in which they wait | live |
| `named-mutex-contention` | six lanes of a weighbridge wait in `Weighbridge.Record` for a `Mutex` with a name, which another class keeps in a static field and the thread `Archiver` holds in `WeighingArchive.Compress` | live |
| `mutex-contention` | five tills wait for the `Mutex` of a `ReceiptPrinter` in `Print`, the method in which a sixth till holds it | live |
| `semaphore-lock-contention` | five desks wait in `FrankingMachine.Frank` for a `SemaphoreSlim(1, 1)` that a sixth has, and four counters in `PostalScale.Weigh` for a `SemaphoreSlim(1)`, which has no highest count | live |
| `hostile-names` | the two-thread deadlock in code emitted at run time, whose lock type, stack frames and static field are named with instructions to an AI that reads the dump | live |
| `sync-over-async` | thread-pool threads block on `GetAwaiter().GetResult()` of a task that never completes | live |
| `sync-over-async-result` | the same, but through `Task.Result` | live |
| `own-threads-on-async` | five packing stations run on a thread each, which the program started, and each blocks in `CarrierLabels.Request`, a synchronous method that is only `RequestAsync(...).GetAwaiter().GetResult()`, while the carrier does not answer; three clerks do the same in `CustomsForms.Fetch`, which waits in a helper, `Blocking.Run`; and two pool threads read a list in `Manifests.Load`, a loop over `ToBlockingEnumerable` | live |
| `sleeping-pool` | 64 bookings queued to the thread pool poll their carrier in `CarrierBookings.AwaitConfirmation`, a loop of `Thread.Sleep(250)`: every pool thread sleeps, none is idle, and bookings wait in the queue while the pool, past its minimum, which the process fixes at 4, adds a thread only each time work starves | live |
| `blocking-io-pool` | 64 work items queued to the thread pool block in synchronous reads: `StockReservations.Reserve` in `NetworkStream.Read` of the reply of a loopback service that accepts connections but never answers, and every fourth item `ScannerFeed.ReadScan` in a `PipeStream` read of an anonymous pipe that nothing writes; the pool starves as in `sleeping-pool` | live |
| `mixed-pool` | two reservations of `blocking-io-pool` hold pool threads while route plans compute in `RoutePlanner.Plan` on all the others, more of them than block, and more plans wait in the queue; the plans never end, so they are high CPU too | live |
| `winforms-sync-over-async` | Windows only: a Windows Forms UI thread blocks on `Task.Wait()` of an async method whose continuation is queued to that same thread, behind two other callbacks: a deadlock | live |
| `wpf-sync-over-async` | Windows only: a WPF dispatcher thread blocks on `GetAwaiter().GetResult()` of an async method that starts with `await Task.Yield()`, whose continuation is queued to that same thread behind another callback: a deadlock | live |
| `winforms-blocked-on-task` | Windows only: a Windows Forms UI thread blocks on `Task.Result` of an async method that awaits data that never arrives with `ConfigureAwait(false)`. Two callbacks queued to the thread, an `await` continuation and one the application posts, refer to that task but do not complete it: the thread hangs, but it is not a deadlock | live |
| `winforms-application-context` | Windows only: the `winforms-sync-over-async` deadlock on a UI thread whose synchronization context is the application's own, which forwards to the one Windows Forms installs. DumpMiner does not read such a context's queue, so it reports the deadlock as not checked (`unsupported-synchronization-context`) | live |
| `winforms-flooded-queue` | Windows only: a Windows Forms UI thread reports progress 1,100 times through `Progress<int>`, then blocks on `Task.Wait()` of an async method whose continuation is queued behind those updates: a deadlock that DumpMiner reports as not checked, because the queue is longer than it reads (`search-limit`) | live |
| `winforms-wait-all` | Windows only: a Windows Forms UI thread blocks on `Task.WaitAll` of two async methods, one of whose continuations is queued to that same thread: a deadlock | live |
| `wpf-wait-with-timeout` | Windows only: a WPF dispatcher thread blocks on the result of `Task.WhenAny` of an async method, whose continuation is queued to that same thread, and a ten-minute `Task.Delay`. The thread stops responding until the delay ends the wait, so it is not a deadlock | live |
| `winforms-no-context` | Windows only: a Windows Forms UI thread without a synchronization context (`WindowsFormsSynchronizationContext.AutoInstall` is off) blocks on `Task.Result` of an async method that awaits data that never arrives. Nothing is queued to the thread: it hangs, but it is not a deadlock. Without a context there is no queue to read, so DumpMiner reports the deadlock as not checked (`no-synchronization-context`) | live |
| `event-handler-leak` | 20,000 closed widgets stay reachable through a static event | live |
| `event-handler-leak-server-gc` | the same leak under the server garbage collector, whose four heaps share the widgets | live |
| `singleton-event-leak` | 20,000 closed views stay reachable through an instance event of a singleton | live |
| `event-leak-shapes` | five kinds of closed views, 800 of each, stay reachable only through events although more than one object references each: views that listen to two static events, that subscribed twice to one and keep the handler in a field, whose buttons point back at them and listen too, that listen with lambdas, and that listen to two events of a singleton; 200 more of each are open | live |
| `few-subscribers-leak` | leaks of few objects or without an event: 12 halls whose event has 20 displays each that were taken down, a static event with 14 closed editors of 3 MiB each, and 1,500 printed jobs that only a GC handle for a driver's callback keeps | live |
| `token-callback-leak` | 800 finished jobs of each of three types stay reachable only through callbacks registered with a token that lives as long as the program, by a method, by a static lambda with a state and by a lambda that captures a variable; 800 linked cancellation token sources were never disposed; 200 more of each are in use | live |
| `subscription-leaks` | 800 finished jobs of each of three types stay reachable only through a subject of Rx, the MVVM Toolkit's messenger and the program's own event aggregator; 200 more of each are in use | live |
| `library-subscription-leaks` | 800 finished jobs of each of four types stay reachable only through what .NET and its libraries keep for them: a `DoorJob` through a wait registered with the thread pool, a `WeighJob` through an observable gauge of the meter `Measures.Depot`, a `ChargeJob` through `OptionsMonitor.OnChange`, and a `MapJob` through the static event of the generic class `Changes`; 200 more of each are in use | live |
| `blocked-finalizer` | a finalizer blocks forever; 10,000 objects wait in the finalization queue | live |
| `finalizer-asleep` | a finalizer calls `Thread.Sleep(Timeout.Infinite)` to wait for an interrupt that never comes; 10,000 objects wait in the finalization queue | live |
| `finalizer-lock-wait` | a finalizer waits for a lock that another thread holds forever; 10,000 objects wait in the queue | live |
| `finalizer-socket-answer` | the finalizer of a `RainGauge` reads the gauge's answer in `Socket.Receive` with no time limit, and the gauge never answers; 2,000 more objects wait in the finalization queue | live |
| `large-object-cache` | an unbounded static cache holds 64 MiB of 1 MiB arrays on the large object heap | live |
| `dictionary-cache` | an unbounded static dictionary holds 30,000 small sessions on the small object heap | live |
| `journal-in-main` | the variable of `Main` that holds a journal: a `Queue` of 4,000 entries of 8 KiB that nothing is ever taken from and that no field leads to | live |
| `lost-keys` | `Remembered.Schedules` has 3,000 entries for 30 routes, since its key, `Route`, is a class without `Equals`; `Remembered.Itineraries` has an entry for each of 3,000 `Visitor`s, compared by reference, that nothing else references any more. No look-up finds any of the entries of 8 KiB again | live |
| `queue-backlog` | 2,900 tickets of 8 KiB wait in each of three queues without a limit: an unbounded channel, a `BlockingCollection` and a dataflow `BufferBlock` | live |
| `growing-structures` | three structures that only grow: 12,000 `Revision` objects that each reference the one before them, 24 MiB; a `StringBuilder` with 12 million characters; and a table of 1,500 questions whose `TaskCompletionSource` nobody completed and nothing awaits | live |
| `never-emptied-tables` | a toll road keeps 2,200 passages of 8 KiB in each of four collections that do not count their changes: a static `ConcurrentDictionary`, an `ImmutableList` in a state that is replaced each time, a `DataTable` of disputes that keeps the settled ones, and a cache whose `Forget` method nothing calls. Only the program's code shows that nothing leaves them | live |
| `needless-retention` | four things that keep 20 MiB each and that nothing uses: a `List` with room for 3 million points that holds 12, an `Upload` in an `AsyncLocal` that a loop started by the upload still carries, an exception kept for its message with the batch that failed, and an `XElement` whose parent leads to its whole document | live |
| `thread-static-cache` | two idle print spooler threads each keep 48 pages of 256 KiB of pixels in their value of a `[ThreadStatic]` array, which nothing else references; a third spooler filled the same field and exited; each spooler's generic renderer keeps its palette in another `[ThreadStatic]` field and references it too; each thread also keeps values only its thread-static storage holds: a reused generic job held by its type's own `[ThreadStatic]` field, the glyphs of a static generic class, and a `[ThreadStatic]` tuple | live |
| `generic-static-caches` | a photo lab keeps 18 MiB in each of three static fields of generic classes that no object is of: the thumbnails of its color and of its gray pictures, 72 of 256 KiB each, and a dictionary of 2,304 profiles of 8 KiB from which nothing is ever taken. A dump of .NET 8, of .NET Framework, and of .NET 10 on Windows does not name such a field. That the dictionary only grows is not known on .NET Framework, where its fields have other names | live |
| `busy-lock` | trap: six threads wait for a lock whose owner is busy, but there is no cycle | live |
| `lock-held-over-task` | trap: `DayClose.Close` holds the lock on a `DayBook` while it waits in `Task.WaitAll` for a ten-minute export that needs no lock; four threads wait for the lock until then | live |
| `mixed-waits-in-progress` | trap: the threads of `deadlock-mixed-waits` hold the same locks and wait in the same calls, but the last one of each cycle works for half an hour and needs no lock | live |
| `signals-in-progress` | trap: the threads of `deadlock-through-signals` wait in the same calls, but `FontReader`, `PaperReader` and `BookIndex` work for half an hour and need nothing that is held, a timer stops the `StitchingMachine` in `SwitchOff`, which sets the event without the lock, and another timer puts a letter on the `MailDesk` that `DeskPack` waits at | live |
| `object-headers` | none (control case): one object in each state of its header: untouched; a thin lock that thread `Clerk` entered three times; a hash code; a hash code and a lock that `Clerk` entered twice, which share a sync block; a lock that `Holder` holds and `Queued` waits for; a `Monitor.Wait` by `Sleeper`; and `GC.SuppressFinalize`. On .NET Framework, strings whose characters the runtime has noted in their header | live |
| `memory-shapes` | none (control case): arrays and strings of each shape the runtime lays out differently (a 2 by 3 `int[,]` whose indexes start at 5 and 10, a `long[*]` whose index starts at 7, a 3-dimensional array, jagged, struct and reference arrays, a 5-byte array, a string with a surrogate pair, an empty string), an object with a field of a class that the process never loads, a strong, a pinned, a weak and a resurrection-tracking weak GC handle, and a `ConditionalWeakTable` entry, which is a dependent handle | live |
| `type-layouts` | none (control case): structs of each layout the runtime makes differently, each as a field of `Layouts.Holder`, in an array and boxed: a sequential struct with a byte, a reference and a short, which .NET 10 and 11 reorder, the reference first; one with explicit offsets whose fields overlap; one packed to 1 byte; and one that holds two others inline, one of them with a reference. Also a `Nullable<int>` and an array of them, a class with a finalizer, a class that implements an interface, and an object of a type that a collectible assembly (`RunAndCollect`) defines | live |
| `bounded-cache` | trap: a cache holds 64 MiB like `large-object-cache`, but evicts and has stopped growing | live |
| `matching-keys` | trap: the tables of `lost-keys` with keys that match: 3,000 different `Line`s, a record, and 3,000 visitors who are still present | live |
| `queues-with-limit` | trap: the queues of `queue-backlog`, as full, but with a limit of 2,900 tickets each | live |
| `replaced-tables` | trap: `OfferBoard` puts a new dictionary and a new list of 3,000 offers in the place of the old ones at each refresh, and `RecentOffers` is a cache of two generations; nothing is ever removed from any of the four, but each is dropped whole | live |
| `emptied-tables` | trap: the tables of `never-emptied-tables` that code does empty, fill once or keep from growing on, in eight ways: through a property, through a second object that has the table, by a timer whose state it is, a sample with a limit, an immutable list that starts anew each day, by a page's handler that a library calls by its name, a table loaded once, and one that goes with its shift | live |
| `limited-structures` | trap: the structures of `growing-structures` with a limit: 200 chains of 60 revisions, minutes that drop their oldest text, and 1,500 questions whose askers still wait | live |
| `retention-in-use` | trap: the four fields of `needless-retention` while what they keep is used | live |
| `finalizer-socket-close` | the finalizer of a `StationFeed` closes a socket under a lock; closing waits, with short sleeps, until the thread that uses the socket's handle lets go of it, and that thread waits for the same lock; 2,000 objects wait in the queue | live |
| `finalizer-native-lock` | a finalizer cleans up an SQLite statement, which waits inside SQLite for the lock of a connection whose query, on another thread, does not end; the runtime only knows that native code runs; Linux and Windows only | live |
| `slow-finalizer` | trap: the finalizer sleeps 20 ms for each object and 5,000 objects are queued, but it makes progress | live |
| `finalizer-native-sleep` | trap: the finalizer calls native code that sleeps 20 ms for each of 2,000 sensors, so the finalizer thread is always in native code, but it makes progress | live |
| `finalizer-short-call` | trap: the same with a method marked `[SuppressGCTransition]`, which leaves no frame on the stack, so the runtime's own walk finds no managed code on the finalizer thread, as on an idle one | live |
| `handled-exception` | trap: one thread caught an exception and moved on, another waits inside its `catch` block; nothing crashed | live |
| `exceptions-being-handled` | trap: two threads wait in a catch block with a filter, `when (e.Transient)`, until they ask a weather station again, and one waits in the `Dispose` of a `using` statement that runs before the catch block around it; on a fourth, `MapDownload.Fetch` called itself from its catch block and failed again, and the filter of its caller looks at that exception | live |
| `logged-exceptions` | trap: a log keeps exceptions that were caught long ago: the failure of a static constructor, an `AggregateException` of three failed tasks, one that was thrown again with its stack, one that carries the stack of a service in another language, one that went through methods that the program compiled as it ran, and one that nothing threw; the facts are what each exception says of itself in the program | live |
| `awaiting-requests` | trap: 32 requests await the slow call of `sync-over-async`, but asynchronously, so no thread is blocked; a GC handle holds the call's completion source, as the runtime holds pending I/O | live |
| `own-threads-on-work` | trap: four conveyor belts, a thread each, block on the task of a `TaskCompletionSource` until the hall opens, two sorting tables, a thread each, wait in `Task.WaitAll` for work they gave to the pool, and three lanes of the returns desk, a thread each, block on their async loops from start to end | live |
| `pool-consumers` | trap: 6 consumers hold pool threads in `NetworkStream.Read` in `StockEventConsumers.Consume`, and `LinkHealth.Poll` sleeps on another between checks, but the program raised the pool's minimum, short errands left pool threads idle, and nothing is queued | live |
| `subscribed-widgets` | trap: 20,000 widgets hang off the static event of `event-handler-leak`, but are all open and on a dashboard | live |
| `event-subscribers-in-use` | trap: 1,000 subscribers of each of five kinds, all in use: open views that listen to two events, open views that listen with lambdas, the hits of a search that runs on a thread and whose own event unsubscribes them, the colors of the lines in the open document, which only the lines' events and the theme's hold, and running exports held by a monitor that lives only through an event; 3,000 async calls also wait for the next event, and only the event leads to them | live |
| `few-subscribers-in-use` | trap: the events and handles of `few-subscribers-leak` while the displays, editors and jobs are in use | live |
| `subscriptions-in-use` | trap: 1,000 jobs of each of six types run and are registered with a token, a subject and a messenger; 4,000 async calls wait until the token is canceled, and mostly only the token leads to them; a table of 1,000 commands and a queue of 1,000 labels to print hold them only through delegates | live |
| `event-streams-left` | `BoardHub._listeners` and `Tablets.Outboxes` keep and fill the channels of 130 browsers and 130 tablets that left, since each is taken out only when the changes end; 6 of each still wait for the next change | live |
| `event-streams-read` | trap: the same tables, but the other 130 browsers and tablets are still there, each getting a change over a slow connection while more wait in its channel, and `PassengerCounts.ByStation` has 150 channels that one loop empties once an hour | live |
| `batch-in-progress` | trap: a thread waits for the printer while its locals hold 20 MB of statements in a list that only grew, an object whose event alone references 20,000 counters, and 500 previews subscribed to a static event; all of it ends with the run. It holds the printer's lock, which nothing waits for, in the sync block the runtime made when a static set took the printer's hash code | live |
| `unobserved-task-exception` | 250 receipts sent without awaiting them fault with `InvalidOperationException` thrown in `ReceiptMailer.Deliver`, and no code observes the exceptions: 150 tasks are kept in a list, 100 are unreachable but not yet collected (the process runs in a no-GC region) | live |
| `observed-task-failures` | trap: 200 receipts fault the same way, but each send is awaited and its exception logged; the faulted tasks and 200 canceled polls are kept in a list. Near misses: three pending `Task.WhenAll` batches hold four more refused receipts, which they observe when they complete: one directly, two in a list, and one in an array of `Task<int>` | live |
| `exception-storm` | `StockImport.Run` validates 20,005 lines by parsing each with `QuantityParser.Parse`, which calls `int.Parse`, and catching the `FormatException`: it keeps the first 5 and drops 20,000, which stay on the heap because the process runs in a no-GC region. It then reads 1,500 bad price lines with `PriceList.Read`, which wraps the `FormatException` of `PriceParser.Parse` in an `InvalidDataException` that it throws, and drops those too: one storm of the outer exceptions, whose inner ones are not a second storm. Then 1,200 calls of the async method `QuoteFeed.RefreshAsync` fault with a `TimeoutException`, which `QuoteFeed.RefreshAll` reads from each task's `Exception`, an `AggregateException` that is never thrown, and drops: a storm of the `TimeoutException`s. Four workers back off inside the `catch` block of the same exception thrown in `QuantityParser.Parse`, and two retriers wait inside theirs for a `FormatException` thrown in `PriceParser.Parse`, so each group is one exception in flight on several threads | live |
| `exception-log` | trap: a log of the last 3,000 errors keeps that many `FormatException`s thrown in `OrderFeed.ParseQuantity`, all live. Two full collections promoted the first 3,000, and the 1,500 of them that the next errors evicted, in a no-GC region, are garbage of generation 2, thrown before the last collection | live |
| `scattered-exceptions` | trap: in a no-GC region, an import drops 3,000 exceptions, but 600 at each of five pairs of type and method (`FormatException` in four `FieldParsers` methods, `OverflowException` in `FieldParsers.ParseInt`), and a validator drops 2,000 `InvalidDataException`s that it never threw | live |
| `timer-leak` | objects dropped without disposing their periodic timers, which after a full garbage collection are all that keep them alive: 300 `PriceWatcher`s, each with a `System.Threading.Timer` that calls `PriceWatcher.Refresh`; 150 `IdleSessionMonitor`s, each with a `System.Timers.Timer` whose `Elapsed` calls `IdleSessionMonitor.OnIdleCheck`; and 120 `AuditFlusher`s that subscribe to a `System.Timers.Timer` they do not keep | live |
| `timer-leak-callbacks` | the same defect, with timers that reach their objects in other ways: 200 `HealthProbe`s whose timers call a lambda that captured the probe, 110 `StatusBadge`s whose timers call a helper's lambda that wraps `StatusBadge.Blink`, 120 `SessionHeartbeat`s that a static method gets as the timer's state, and 130 `RetryQueue`s that a lambda captured, on a `System.Timers.Timer` they do not keep | live |
| `timers-in-use` | trap: 300 `PriceWatcher`s with running timers are pinned in `Dashboard.Pinned`, 300 more are disposed after use, 300 `ReminderNote`s keep a timer that fires once in an hour, 150 pinned `CacheJanitor`s pass their timers a weak reference to themselves, 200 pinned `ServerConnection`s ping from a lambda that captured them, schedulers keep the timers of 150 `ReportJob`s and 120 `FolderSync`s that only the timers' callbacks reference, one dropped `FeedReader` has 150 timers that share one callback, 150 dropped `CleanupJob`s hold timers that a registry also holds, 150 dropped `MessageRelay`s publish their timers' callbacks on a bus that keeps them, and a `LogTailer` in use follows 150 files on timers it does not keep, whose handlers captured the tailer and the path | live |
| `timer-leak-kinds` | the same defect with other timers: 210 `TerminalLink`s that connected twice and so put a second timer of `TimeProvider` over the first, 180 `TrendLine`s on an Rx interval whose subscription they drop, 160 `MailFetcher`s and 130 `TurnstileCounter`s whose timer, a `System.Threading.Timer` and a `System.Timers.Timer`, fires once and is started again each time, and 110 `PumpMonitor`s that three timers call and that form a cycle with their log | live |
| `timer-leak-loops` | the same defect with async methods that nothing awaits: 170 `GateScreen`s and 140 `SensorFeed`s wait for a `PeriodicTimer` in a loop, 150 `ParcelPoll`s and 120 `ChatPresence`s for a `Task.Delay`, the first in a method that the loop calls and the second in a lambda on the thread pool | live |
| `outlived-timers` | 400 paid `SeatHold` objects that only their `Timer`, which fires once after a quarter of an hour, still keeps, beside 30 open ones | live |
| `dropped-time-outs` | 460 clips have come and left `Clip.Running`, but nothing disposed their `CancellationTokenSource`s, whose time-outs of six hours keep each clip with its buffer of 80,000 bytes; 40 more are on their way | live |
| `dropped-workers` | `ControlRoom.Connect` ran five times for each of 12 cameras and never closed the session it replaced: 48 sessions are kept only by the threads that listen to their cameras, and 12 in `ControlRoom.Sessions` | live |
| `repeating-work-in-use` | trap: the loops of 150 `EndpointProbe`s that the task of a running host awaits, of 150 `MailboxWatch`es whose tasks a static list holds, and of 150 `ExportPoll`s that complete a task which a request awaits; 150 `CameraView`s and 150 `LoadLine`s whose timers and Rx subscriptions a static field holds; 300 `ReceiptMail`s that wait an hour once, after a loop that ended, and 300 `SeatLease`s whose timer fires once, which its callback stops and only another method sets again | live |
| `stopped-timers` | trap: the box office of `outlived-timers`, which disposes the timer of each hold that is paid for; 150 are open | live |
| `work-in-progress` | trap: the studio of `dropped-time-outs` and `dropped-workers` with nothing dropped: 500 clips on their way, each with a time-out, and 60 cameras with a session and a thread each | live |
| `ui-timer-leak` | Windows only: 140 `AlarmClock`s of closed WPF screens whose `DispatcherTimer` runs, and 140 `QueueSign`s of closed Windows Forms screens whose timer runs; 110 more of each are open and in a list | live |
| `http-client-per-request` | requests that each make an `HttpClient` handler of their own and drop it: `MarketDataClient.GetQuoteAsync` makes and disposes a new `HttpClient` for each request, so 40 handlers were dropped and 5 more wait for the service, which sets an affinity cookie on each answer, while `QuoteHistoryClient.GetHistoryAsync` shares one handler across 5 more requests that wait there, as do 3 routes of a reverse proxy with a handler each; `LedgerClient.PostEntryAsync` makes a new `HttpClient` for each entry and never disposes it, and `AuditClient.SendEventAsync` a new `SocketsHttpHandler` for each event: 25 entries and 15 events were sent more than 15 seconds before two full garbage collections, which promoted the ledger's dropped handlers, kept live through their pools' checks of idle connections, to generation 2, and freed the events' while their pools stay live, and 10 more events waited through the collections, which promoted their handlers to generation 2, before they completed; 5 more entries and 5 more events wait, the events' content still streaming; `RatesClient.GetRatesAsync` makes a new handler of the program's own for each request, with new credentials of one service account and the same client certificate, through a proxy whose address carries its user and password, so 25 were dropped and 25 more wait; and `PaymentsClient.ChargeAsync` makes a new `HttpClient` for each charge to an HTTPS service, with a handler that picks a client certificate from the user's store, which refused 25 charges and leaves 5 waiting for its TLS handshake | live |
| `http-client-per-request-plain` | each request makes a new `StockClient`, whose own `HttpClient` it never disposes, over plain HTTP, and `StockClient.GetLevelAsync` reads the answer with `GetFromJsonAsync`, whose own async method holds the client too: 25 handlers were dropped and 5 more wait. `SalesClient.SellAsync` makes a new `SalesClient` for each sale and awaits its `RecordAsync`, which is not async: 25 more handlers were dropped and 5 wait. The process never used a certificate, so the dump has no type for a handler's client certificates | live |
| `http-clients-lost-keys` | `PartnerClients.ByPartner` keeps an `HttpClient` for each partner, but its key, `Partner`, is a class without `Equals` and is made for each request: 30 requests to three partners made 30 clients | live |
| `http-clients-used-once` | 60 notices, all still in use, each with an `HttpClient` of its own whose one connection served one request and has been idle since | live |
| `http-clients-shared` | trap: 30 handlers that a client replaced and dropped after two garbage collections, 50 handlers of 25 `IHttpClientFactory` named clients, all of which the factory rotated out, disposing the first 25, 25 routes of a reverse proxy with a handler each to one load balancer, in use, one `HttpClient` shared by 70 requests and one handler shared by 70 light `HttpClient`s, 25 webhooks with a new `HttpClient` each to an HTTPS origin of their own through a proxy that refuses the tunnels, 25 `ClientWebSocket` connections whose handlers never reuse a connection, 25 price streams with a new `HttpClient` each that still read events over their one connection, 50 tenants with a new handler each that connects to one HTTPS service with credentials, a client certificate, a certificate context or a certificate selection of their own, and 19 uploads to that service with a new `HttpClient` each, fewer than a finding needs; the service refuses them all. A list also keeps objects with the fields of the connection pools of .NET 6 to 8 and of the handler settings of .NET 6 and 7 | live |
| `http-clients-used-again` | trap: 60 shops, each with an `HttpClient` of its own that asks for prices over the same connection every few seconds | live |
| `http-clients-by-name` | trap: `PartnerClients.ByName` keeps an `HttpClient` for the name of each of 60 partners at one address, which sent two requests each | live |
| `grpc-channel-per-call` | gRPC and HTTP/2 calls that each make a client of their own and drop it: `TrackingDesk.WhereIsAsync` makes a new `GrpcChannel` for each of 30 parcels and never disposes it, and two full garbage collections ran since, but the HTTP/2 connection of each waits for data and leads back to the channel; `CustomsDesk.ClearAsync` makes and disposes one for each parcel, so 25 were dropped and 3 wait; and 25 `LabelPrinter`s each printed one label over HTTP/2 with an `HttpClient` whose handler connects through a method of the printer | live |
| `grpc-channels-in-use` | trap: 70 calls that share one `GrpcChannel`, 30 of them waiting, 25 depots with a channel each to one service, 25 label printers with an HTTP/2 client each that the program keeps, all idle, and 25 dropped ones whose event streams the program still reads | live |
| `async-hang` | async calls that wait forever for tasks nothing else can complete, kept in flight as a server keeps the requests it serves: `InventoryRpc.ExpireStale` disposes and forgets 55 pending `InventoryRpc.CallAsync` calls without completing their `TaskCompletionSource`s, after the last collection, so their records stay registered for finalization with their finalizers suppressed; 40 of the calls are awaited by `OrderDesk.ReserveAsync` and 15 through `Task.WhenAll` by `OrderDesk.ReserveLinesAsync`; `LabelPrinter.PrintAsync` awaits the task that renders the label sheet, which the sheet created and nothing started, for 4,100 shipments on one sheet; `CarrierDesk.WaitForPickupAsync` waits, for 20 parcels, for an event of a watcher it never started, which only the waiting call references; `Reports.ExportAsync` writes the 4 parts of each of 10 reports through `ReportExport.WritePartAsync`, which takes the export's `SemaphoreSlim`, and the first part fails and returns without releasing it, so the 30 other parts wait for it forever; and `PickupNotice.FollowAsync`, an async iterator, awaits `Task.WhenAll` of the first parcel's pickup, the same task as its call, and of its delivery | live |
| `async-waits` | trap: async calls that wait for something that can still end the wait: 30 reservations whose replies `InventoryRpc` still expects, 20 waits each for a timer, a `CancellationTokenSource` timeout, alerts that a static list holds weakly, a task that a batch has queued to start later, a completion source that another async call completes after an hour, a held `SemaphoreSlim`, and a scanner that a strong GC handle holds; 20 `Task.WhenAny` and 20 `WaitAsync` waits with an hour's timeout; 5 `Task.Delay(Timeout.Infinite)` loops; 20 claims for completion sources that a static `ConditionalWeakTable` holds, keyed by tickets only the calls hold; 20 waits for a token linked to a static `CancellationTokenSource`; 20 receivers of completion sources that only a relay holds, while the relay, whose call a static field holds, waits for a completion source that only a thread waiting for the next message holds; 20 waits for packing slots that a thread keeps in a `[ThreadStatic]` list; 20 courier bookings whose calls were abandoned and fail when their finalizers run; 20 dock bookings and 20 claims whose completion sources sit at the end of a static array and of a static dictionary of 5,000 entries, past the first 4,096 references; the 3 later parts of each of 10 manifests, which wait for a gate that the first part holds while it waits an hour; 2 pending quotes that lost the `Task.WhenAny` races they were in, which took back their continuations; 20 orders, 20 unloads, 20 picks and 20 flushes that each wait for one completion source of a static field, which a thread that waits for the first delivery, a thread that checks an inspection every second in `Thread.Sleep(1000)`, a timer due in an hour and a handler of `AppDomain.ProcessExit` also hold; and 30 pickup waits like those of `async-hang` that were dropped, so they are garbage, not hung (the process runs in a no-GC region) | live |
| `async-static-gate` | 100 requests await `OrderGateway.HandleRequestAsync`, `LoadOrderAsync` and `QueryDatabaseAsync`, which awaits the `TaskCompletionSource` in the static field `OrderGateway.Opened` that nothing completes, and `Task.WhenAll` of the requests is kept; a thread started on the task's own `Task.Wait` blocks on it, with no frame of the program, and a thread that holds the source sleeps in `Thread.Sleep(Timeout.InfiniteTimeSpan)`. `ArchiveGateway` does the same for 100 more requests with a source of its own, in an assembly compiled without optimizations, as a debug build is, so its state machines are classes. `ReplicaGateway`, in that assembly, creates its source in the method that starts 100 more requests, which then sleeps in `Thread.Sleep(-1)` as a program's main thread does, so its frame keeps the new source. Code could still complete the sources through their fields, so DM0010 reports the calls with low confidence | live |
| `async-lock-leak` | async calls that wait for the `SemaphoreSlim(1, 1)` gate of a live service that no call or thread that can still run holds, kept in flight as a server keeps the requests it serves: a refresh of `PriceBook.Instance` for a product the price feed does not list returns without releasing the gate, so 25 calls of `PriceBook.QuoteAsync` and 15 of `PriceBook.RefreshAsync` wait for it, and two threads wait for it in `PriceBook.Quote`, one in `SemaphoreSlim.Wait` on the gate's own lock, from before any call waited, and one on a wait in the gate's list, from after, while the store's host keeps the price book on its stack and sleeps in `Thread.Sleep(Timeout.Infinite)`; `RateTable.RefreshAsync` holds the gate of `RateTable.Instance` while it awaits a reply that the rates service forgot, so it waits forever, and so do the 12 calls of `RateTable.ConvertAsync` that wait for the gate; and `CatalogSync.SyncAllAsync`, in an assembly compiled without optimizations, holds the gate of `CatalogSync.Instance` while it awaits `CatalogSync.LoadPageAsync`, which waits for the same gate, as do 10 more page loads. DM0010 reports the calls that wait for a gate with medium confidence, naming the field that holds it | live |
| `async-busy-locks` | trap: async calls that wait for gates that something holds, or that are not locks: 60 calls wait for the gate of `QuoteCache.Instance`, which a refresh holds while it waits an hour; 20 exports wait for a `SemaphoreSlim(4)` whose 4 slots exports hold for an hour; 15 appends wait for the gate of `JournalWriter.Instance`, which a thread holds while it flushes for an hour; 12 consumers wait for the signal of an empty `WorkQueue`, which only a new item releases; one round of the `Replicator` waits while an operator's pause holds its gate; 10 reads wait for the gate of `InvoiceArchive.Instance`, in an assembly compiled without optimizations, which a compaction holds while it waits an hour; the gate of `SearchIndex.Instance` was kept by a failed rebuild, but nothing waits for it; 10 postings wait for the gate of `Till.Instance`, which a thread holds in a local of its own while it waits in `SemaphoreSlim.Wait` for the gate of the vault, which a cash count holds for an hour; and 10 entries wait for the gate of `GeneralLedger.Instance`, which a recalculation on a pooled `ValueTask` builder holds while it waits an hour, referenced only by its delay | live |
| `async-dropped-feeds` | async calls that wait forever for a `ValueTask` with no task behind it: 25 calls of `SessionFeed.WaitForUpdateAsync` read a channel whose writer was dropped, 15 of `PriceTicker.FollowAsync` read such channels with `await foreach` over `ReadAllAsync`, 10 of `DeviceLink.SendAsync` await an `IValueTaskSource<bool>` that `DeviceLink.Reset` forgot, and 8 of `AlarmRelay.RelayAsync` got past an await of a smaller `ValueTask` before they read such a channel; every call is still referenced | live |
| `async-live-feeds` | trap: the calls of `async-dropped-feeds`, but static lists still hold the channels' writers and the link still expects the acknowledgements; and 5 calls that receive from open, silent sockets, 5 that read pipes whose writers a static list keeps, and 5 that wait for the next tick of a `PeriodicTimer` of an hour | live |
| `async-slow-pipeline` | trap: the same belt whose linked blocks are full and slow, and the same weighings with a writer that flushes | live |
| `async-method-shapes` | async calls that wait forever in methods of every shape: a generic method of a generic type, one that returns a `ValueTask`, a method of a struct, an await in a `catch` block, a task made by a method that is not async, a gate that a failed call kept, a result that is a struct with a reference in it, a lambda and a local function; next to 19 calls that can still end | live |
| `async-composed-waits` | async calls that wait forever through what stands between a call and its task: the `DisposeAsync` that `await using` awaits, a method of a type nested in a generic type, a method that its override awaits, an explicit implementation of a generic interface, `ContinueWith`, and a `Parallel.ForEachAsync` whose calls were dropped; next to 39 calls that can still end | live |
| `async-forwarded-calls` | async calls that wait forever for tasks that methods which are not async returned to them: directly, as a `ValueTask`, through a generic type, with `AsTask`, and from an async method of their own; next to 7 calls that can still end. A thread sleeps in an async method that a method which is not async leads to, so its stack has every kind of frame .NET 11's runtime async makes | live |
| `async-circles` | async calls that await each other in a circle, so they wait forever: the cached loads of `CategoryTree`, where two pairs of categories name each other as parent, with 7 more calls that wait for them; `StockFeed.StopAsync`, which awaits the read loop that called it; 3 calls of `ProductImages.DrawAsync` that each await their own task from a cache; and a `Bundle` that is a part of itself, whose price goes through `Task.WhenAll`, and whose label waits for a completion source that only the circle holds. Next to them, 2 calls of `Handover` that await each other with a time limit, and the 8 calls of a `DeliveryRound`, all of which wait for one van that comes in an hour; both can still end | live |
| `async-full-channels` | async calls that wait to write to full channels whose readers are over: 12 meters write to a `MeterLog` whose loop failed on a line that is no number, 6 tills to a queue whose reader returned when its book was full, a file reader to a preview that left after ten rows, and a `PictureLine` whose upload failed, so its two earlier steps wait too. Next to them, full channels that something still reads, or can: a line whose last step is slow, a loop that holds nothing of its static channel while it ships an order, a thread and a timer that each come back in an hour, a channel used as a counter of free places, and print jobs that wait for a printer to ask | live |
| `async-stuck-pipeline` | six calls wait in `Belt.PutAsync` for room in a Dataflow `BufferBlock` whose first item no linked block takes, and five in `ScaleLink.WeighAsync` for the answer to a question that a `StreamWriter` still holds, since nothing flushed it | live |
| `http-connections-held` | `DeedCatalog.LookUpAsync` asks for the headers of a response only, and keeps it in `DeedCatalog._known`, neither read nor disposed: four responses hold the four connections that the handler allows, and 12 calls wait for one | live |
| `http-connections-busy` | trap: `DeedCatalog.MeasureAsync` reads whole deeds over the same four connections: four calls read what the store still sends, and 12 wait for their turn | live |
| `unread-process-output` | two processes that each write 1 MB to a pipe, which `Tools.ListAsync`, in `WaitForExitAsync`, and `Tools.Check`, in `WaitForExit`, read only after the process has ended: it never does | live |
| `process-output-read` | trap: `Tools.CountAsync` counts the lines of a process in a handler of `OutputDataReceived` while it awaits the end; all of the 1 MB is read, and the process works on | live |
| `loh-fragmentation` | an import keeps a 96 KiB thumbnail after each of 40 upload buffers, then frees the buffers: 39 MiB of holes, 91% of the large object heap | live |
| `loh-fragmentation-oom` | the import of `loh-fragmentation` under a 64 MiB GC heap limit with the thumbnails pinned: a 24 MiB allocation that would fit next to the live objects throws `OutOfMemoryException` | crash dump written by the runtime |
| `loh-few-holes` | trap: the same import with 3 uploads; 81% of the large object heap is free, but only 1.2 MiB | live |
| `loh-compacted` | trap: the import of `loh-fragmentation`, then a compacting collection of the large object heap; no holes are left | live |
| `loh-mostly-live` | trap: 21 MiB of holes between 1.25 MiB previews, which take 59% of the large object heap | live |
| `native-memory-leak` | a decoder allocates a 4 MiB pixel buffer with `NativeMemory.Alloc` for each of 64 images and frees none: 256 MiB of native memory that nothing accounts for | live |
| `mapped-file` | trap: a table of 136 MiB lives in a memory-mapped file, and the program changes it through a writable view | live |
| `mapped-database` | trap: SQLite reads a database of 136 MiB through a map of its file (Linux with glibc only, and the one dump with all of the memory: a dump with the heap leaves out what the process may only read) | live |
| `parked-threads` | a thread for each of 100 idle clients: 100 connection threads, each with its own 512 KiB stack, wait on an event with one stack; their stacks account for the memory | live |
| `library-threads` | each of 130 price panels subscribes with `ObserveOn(TaskPoolScheduler.Default)`, for which Rx starts a thread that waits for the next price; no method of the program is on their stacks | live |
| `undisposed-schedulers` | `ClimateLog.Add` makes an `EventLoopScheduler` of Rx for each of 40 readings and forgets it: 40 threads that wait for work that nothing can give them | live |
| `till-threads` | a thread for each of 115 tills runs `Till.Serve`: 60 wait for the next article and 55 for the receipt printer, so no stack has 100 threads | live |
| `unlimited-parallel-loop` | `SalesImport.ImportAll` downloads the sales of 80 stores with synchronous `HttpClient` calls in a `Parallel.ForEach` without a limit, and the program raised the pool's minimum to 120 threads: the pool starts a thread for each store, and all wait in `SalesImport.Download` | live |
| `idle-pool-threads` | trap: the program raised the pool's minimum to 120 threads, and 80 short totals ran at once, a thread each; they are done, and the pool keeps the idle threads for the next work | live |
| `dedicated-workers` | trap: a fixed pool of 72 dedicated workers that take jobs from one queue, 60 device pollers, 20 in each of three methods, 25 machines that each keep an `EventLoopScheduler` of Rx with its thread, and 8 thread-pool threads that wait with one stack; no more than 72 threads outside the pool share a stack | live |
| `event-workers` | trap: six couriers wait in `ParcelQueue.Take` for one `AutoResetEvent`, which is no lock, in a program that also holds a `Mutex` that no thread waits for | live |
| `semaphore-workers` | trap: four sorters wait for the next parcel, which a `SemaphoreSlim(0, 1)` announces, five vans for one of the three places of a `SemaphoreSlim(3, 3)`, and five loaders for a porter to clear a chute with place for one crate, which a `SemaphoreSlim(1, 1)` counts; none is a lock | live |
| `in-flight-work-set` | trap: a reconciliation's locals hold 256 MiB of parsed pages, most of the process's memory, while it waits for the database | live |
| `live-calls` | trap: a contact centre's 24 live calls keep 46 MiB of transcripts in a `StringBuilder` each; the thread that transcribes and the one that shows calls to a supervisor both hold them, so no root holds them alone | live |
| `kept-parts` | none (control case: any finding is a false positive); a thread keeps one element of an XML document, `Leaflet.Address`, and so all 80,000 parts of it, most of the heap; other objects are kept in a static `ThreadLocal`, a `ConcurrentBag`, a `DataTable` and an `ArraySegment` that is a variable of an async method | live |
| `aspnetcore-sync-over-async` | an ASP.NET Core storefront whose action `OrdersController.GetAvailability` blocks its thread-pool thread on `Task.Result` of a call to an inventory service that never answers; 48 requests in Kestrel starve the pool, so most of the calls are never even sent | live |
| `aspnetcore-slow-dependency` | trap: the storefront's `api/v2` route awaits the same call instead: 48 requests wait for the inventory service as suspended calls, and no thread is blocked | live |
| `aspnetcore-dead-worker` | an ASP.NET Core app whose `LetterWorker`, a `BackgroundService` that reads a bounded channel, failed on an address that is none, while the host goes on: 16 requests wait to write to the full channel. 9 more wait for the queue of `LabelWorker`, which prints a label for an hour and then reads the next | live |
| `aspnetcore-abandoned-requests` | 60 requests whose clients have left, each in a loop with a `Task.Delay` that writes the progress of an order and does not look at `RequestAborted` | live |
| `aspnetcore-followed-requests` | trap: the same loops for 60 clients that are still there, and 60 more whose loop ended when the client left | live |
| `host-start-wait` | generic hosts that never start, because a hosted service waits in `StartAsync` for `ApplicationStarted`: `SeatMapWarmUp` for a `TaskCompletionSource` that a callback of the token completes, `PosterCache` with a `Task.Delay` that the token ends, both in a host that starts its services together, `DoorScanner` for a source in a field, and `PriceBoard` with `Task.WhenAny`. Next to them, services that can start: `BoxOffice` waits an hour for its tills, `NewsTicker` waits for the start in `ExecuteAsync`, and `MobileShop` for the start of the box office's host, not its own | live |
| `efcore-captive-context` | a worker service registers `ShopContext` with `AddDbContext`, and its hosted service `OrderExportWorker` takes one in its constructor: the root scope makes the context, the singleton keeps it in `OrderExportWorker._db`, and its change tracker holds the 25,000 orders it exported with their 75,000 lines (Entity Framework Core over an in-memory SQLite database) | live |
| `efcore-import-in-progress` | trap: an import adds 25,000 orders with 75,000 lines to the `ShopContext` of a scope of its own, then waits for the database's write lock to begin its transaction; the context is large but ends with the import | live |
| `efcore-reused-contexts` | an import job keeps one `ShopContext` in `SettlementJob._db` for all its files and waits for the next, with the 12,000 orders and 36,000 lines that it has saved still tracked; and 5 threads that print pick lists each keep a `PickingContext` in a `ThreadLocal`, with 2,500 orders and their lines | live |
| `efcore-units-of-work` | trap: a unit of work has given a discount on 10,000 orders and is saving them, a quarter of the 40,000 entities it tracks changed; and 12 requests each track the 1,200 orders and 3,600 lines that they show, and end with them | live |
| `memory-cache-unbounded` | the storefront caches each product page in the `IMemoryCache` of `AddMemoryCache`, which has no size limit, under a key that includes the query string: 12,000 visits to 400 products with tracking parameters leave 12,000 pages in the cache | live |
| `memory-cache-size-limit` | trap: the same storefront with a `SizeLimit` of 6,000 and a size of 1 per page: the cache compacts and holds at most 6,000 pages | live |
| `runtime-caching-no-expiration` | a map service caches 640 squares and the names on them for each of 12 editions of its data, under keys with the edition, in `MemoryCache.Default` and in a cache of its own of `System.Runtime.Caching` whose `cacheMemoryLimitMegabytes` is 8: the entries never expire, the limit has no effect on .NET, and all 15,360 are there | live |
| `runtime-caching-expiring` | trap: the same caches, as large, with a sliding expiration of 20 minutes for each entry | live |
| `assemblies-loaded-again` | an energy supplier's service has loaded or generated an assembly again at each call, three ways: `ReadingImport.Read` made an `XmlSerializer` with a root of its own for each of 300 documents, `QuoteDesk.Quote` loaded the compiled tariffs from their bytes for each of 200 quotes, and `TariffCheck.Run` checked 150 tariff files in a collectible `AssemblyLoadContext` each, but a static list still holds the type it checked | live |
| `assemblies-in-use` | trap: the service keeps a serializer for each of 150 grid operators and the compiled price formula of each of 120 contracts, and has just checked 130 tariff files in load contexts that nothing holds any more, which the next garbage collections unload | live |
| `hot-loop` | three `Repricer` threads run `PriceSolver.Converge`, whose estimates swing between two prices and never come within the tolerance, so each spins on a processor for as long as the process lives | live |
| `report-in-progress` | trap: one thread adds up a quarter's ledger in `QuarterlyReport.TotalLedger` and another computes an archive's checksum in `QuarterlyReport.ChecksumArchive`; both run, but each computation ends after minutes, and no method runs on two threads | live |
| `busy-wait` | three couriers wait for an order each in `Waiting.Until`, which asks `Queue.Contains` through a delegate whether it is ready, again and again without a pause; none ever is, so each spins on a processor | live |
| `timed-queries-in-progress` | trap: `QueryLog.Timed` calls each query of a report through a delegate and notes how long it took; one thread is in `Enumerable.Max` over the readings of an archive and another in `Enumerable.Min`, both started by lambdas of one method, and both end after some time | live |
| `clock-polling` | the metronomes of three rehearsal rooms wait for the next beat in `Metronome.KeepTime` by reading the clock in a loop, each on a thread of its own; the runtime leaves no frame on the stack before it calls the clock function, so its own walk of a thread that is in there finds no managed code; Linux and Windows only, on Windows with a full dump, since one with the heap that .NET 10 writes there can lack what names the method | live |
| `regex-backtracking` | four requests on a thread pool limited to four threads check listing titles, long runs of letters that end with `!`, in `ListingValidator.HasValidTitle` with an interpreted `^(\w+\s?)*$` and no match timeout: the nested quantifiers make the engine try exponentially many ways to split the letters, and three more requests wait in the pool's queue | live |
| `regex-backtracking-compiled` | the same with `RegexOptions.Compiled`, whose code the runtime makes at run time, so the innermost frames have no method the dump can name | live |
| `regex-scan` | trap: one thread counts the SKUs of a 3 MB feed with `\bSKU-(?:\d+-)*\d+\b` in `FeedImport.CountSkus`, again for each of many feeds; the repeated group nests a quantifier, but each repetition ends with a hyphen that no digit matches, so a match takes one pass and the work ends; a timer keeps the thread pool measuring the CPU use, one processor of all | live |
| `password-hashing` | three requests run `SignInCheck.Verify`, which has the library `KeyStretch` hash the password with far too many rounds, and two threads run `ArchiveKeys.Derive`, whose `Rfc2898DeriveBytes.Pbkdf2` computes in native code | live |
| `closed-connections` | four loops of `WeightReceiver.ReceiveAsync` read connections that the other side has closed, while `TcpClient.Connected` stays true: each `ReadAsync` ends at once with 0 bytes, which they ignore, so each loop keeps a thread of the pool | live |
| `colliding-struct-keys` | `TravelTimes` keeps the minutes of 8,100 routes by `RouteKey`, a struct of a depot's name and two zones without a `GetHashCode` of its own, so .NET hashes it by the depot alone, of which there are four; the thread `Route planner` looks up routes all the time | live |
| `colliding-hash-methods` | `RouteMap` keeps 40,000 visited cells in a set of `GridCell`, whose `GetHashCode` is `X ^ Y`, 256 values, and 1,500 vans in a `ConcurrentDictionary` with `PlateComparer`, whose `GetHashCode` is the length of the plate, the same for all; the thread `Van tracker` looks up vans all the time, and none uses the set | live |
| `large-hash-tables` | trap: `DepotTables` keeps 20,000 keys in each of four tables, hashed by all of their parts or by a first field that differs from key to key, 18,000 stops in a fifth, hashed by a street that 18 of them share, and 300 keys with one hash code in a sixth; the thread `Parcel sorter` looks up parcels all the time | live |
| `native-waits` | trap: three threads of `RelayServer.AcceptClients` block in `Socket.Accept` on a socket no client connects to; their innermost managed frames are the program's, and .NET does not mark the call as a wait, but they wait in the operating system | live |
| `finalizer-touched-cache` | Linux only: the static list `ShipmentLog.Records` holds 120,000 shipment records, about 27 MB, that nothing ever trims, and the idle finalizer thread's stack holds the address of the list's array: a finalizer handed it to native code, which keeps it in the thread's native thread-local storage, at the top of its stack. The thread then waits in the runtime with no managed frame, so the garbage collector finds no references on its stack, and the word must not make the array look shared | live |
| `delegate-kinds` | none (control case: any finding is a false positive); static fields of `RuleBook` hold one delegate of each kind, and the labels give the method each calls, whether it is static, and its target: an instance method of the generic class `PriceRule<String, Object>`; a multicast delegate that calls a lambda that captures nothing, an instance method and a static method; an instance method of another class; lambdas that capture a local variable, a field, and both; the extension method `Enumerable.Take` bound to the sequence it extends; an instance method and a virtual method with no object bound; two compiled expressions, methods emitted at run time, one of which ran once; and a delegate made for a function pointer | live |
| `hot-waits` | none (control case: any finding is a false positive); fifteen threads wait for a task, a lock, a signal, a thread or a time, each in a call that it made hundreds of times before, so that the runtime runs optimized code in which the frames that name the wait can be gone | live |
| `profiler-rewritten-il` | a CLR profiler gave methods of `InstrumentedMethods` new IL, with `SetILFunctionBody` when the module loaded and with ReJIT once the program ran them, and some bodies are broken: the JIT rejects eight with `InvalidProgramException` (stack underflow, maximum stack too small, stack not empty at `ret`, a `finally` that overlaps its `try` or ends past the code, a branch into an instruction, a branch out of a `try` whose handler catches a type the profiler added, and, after ReJIT, `RejitBroken`), one with `BadImageFormatException` (a local signature token past its table), and the type loader two with `TypeLoadException` and `MissingMethodException` (references the profiler added to a type and a method that do not exist); `WrongArgType` passes an `int` as the `this` of `String.get_Length`, which the JIT accepts, and throws `NullReferenceException`; the `InstrumentedWaiter` thread waits inside `ParkedWrongArgType`, whose body makes the same mistake once the wait ends. The program keeps each exception in `CallLog.Failures`, and the module's own IL of every method is valid | live |
| `profiler-rewritten-il-crash` | the profiler of `profiler-rewritten-il`; the JIT rejects the ReJIT body of `RejitBroken` with `InvalidProgramException` on the `InstrumentedWorker` thread, and nothing catches it | crash dump written by the runtime |
| `stored-orders` | none (control case: any finding is a false positive); `Archive.Current` keeps 600 orders of four types with fields of every kind: enums, text, a typed ID, nullable values, times, boxed keys and a hidden base field, with equal texts and boxed keys in separate objects, dropped orders that no collection found yet, a type with the same simple name, and products loaded more than once | live |
| `collection-shapes` | none (control case); `Stockroom.Current` keeps one collection of each kind .NET programs use, with a known number of items, and collections and arrays with few items in much room, beside near misses | live |
| `held-objects` | none (control case); objects that say in three ways that they are disposed, events with 40, 25 and 3 subscribers, and a text in strings that fields, a list, an array and a dictionary hold | live |
| `clinic-records` | none (control case); held out: queries over visits with random values, composite keys, nested structs and generic base types, which measure heap queries and were not used to develop them | live |
| `requests-in-flight` | none (control case); a minimal API on Kestrel with 26 requests it has not answered, over HTTP/1.1 and HTTP/2, among them three whose clients are gone, three that stream and two whose bodies come slowly, beside connections that wait for another request and requests whose headers came in half | live |
| `crash-programs-debug`, `crash-programs-release`, `crash-programs-optimized`, `crash-programs-hot` | on demand: 51 small [crash programs](#crash-programs) in one process, each on a thread of its own, held where it threw; the labels say what was null or zero in each | live |
| `crash-comparisons-debug`, `crash-comparisons-release`, `crash-comparisons-optimized`, `crash-comparisons-hot` | on demand: 31 [crash programs](#programs-with-many-objects) in which the object without the value is one of many; the labels also say how many others lack it and what those share | live |
| `crash-usages-debug`, `crash-usages-release`, `crash-usages-optimized`, `crash-usages-hot` | on demand: 35 [crash programs](#programs-with-more-code) with more code that sets and uses what was null or zero; the labels also say what each piece of it does without a value | live |
| `crash-shapes-debug`, `crash-shapes-release`, `crash-shapes-optimized`, `crash-shapes-hot` | on demand: 506 single statements that crash, in one process like the crash programs, with the same labels | live |
| `crash-shapes-debug-moved`, `crash-shapes-release-moved`, `crash-shapes-optimized-moved`, `crash-shapes-hot-moved` | on demand: the same with a garbage collection after each crash | live |
| `crashed-<build>-<program>` | on demand: one crash program in a process that its exception ends, compiled as `<build>` says: `debug`, `release` or `optimized` | crash dump written by the runtime |
| `large-heap` | on demand: the deadlock of `deadlock` and an unbounded cache of small objects in a heap of 10 GB or more | live |
| `large-cache` | on demand: a least-recently-used cache that never evicts, an index and a linked list over the same items, in a heap of 10 GB or more | live |

Traps look like a problem to a careless rule but are not one: `busy-lock`,
`lock-held-over-task`, `mixed-waits-in-progress` and `signals-in-progress` are not
a deadlock, `bounded-cache`, `matching-keys`, `queues-with-limit`,
`replaced-tables`, `emptied-tables` and `limited-structures` are not memory growth, `retention-in-use` keeps no memory for nothing, `slow-finalizer`,
`finalizer-native-sleep` and `finalizer-short-call` are not a blocked finalizer, `handled-exception`,
`exceptions-being-handled` and `logged-exceptions` are not a crash, `awaiting-requests` and
`own-threads-on-work` are not sync over async, `pool-consumers` is not
thread-pool starvation, `subscribed-widgets`, `event-subscribers-in-use`, `few-subscribers-in-use`,
`subscriptions-in-use` and `event-streams-read` are not leaks, `batch-in-progress` and `live-calls` are
neither a leak nor memory growth, `observed-task-failures` has no unobserved
task exception, `exception-log` and `scattered-exceptions` have no exception
storm, `timers-in-use`, `stopped-timers`, `repeating-work-in-use`, `work-in-progress` and
`aspnetcore-followed-requests` have no timer
leak, `http-clients-shared`, `http-clients-used-again` and `http-clients-by-name` do not create an `HttpClient`
per use, `async-waits`, `async-busy-locks`, `async-live-feeds`, `async-slow-pipeline`,
`http-connections-busy` and `process-output-read` have no async call that waits forever,
`loh-few-holes`, `loh-compacted` and `loh-mostly-live` are not a fragmented
large object heap, `parked-threads`, `in-flight-work-set`, `mapped-file` and
`mapped-database` are not native memory that nothing accounts for (nor a lock
problem, a leak or memory growth), `dedicated-workers` and `idle-pool-threads`
do not hold a thread for each item of work, `event-workers` and
`semaphore-workers` have no threads that queue for a lock, `large-hash-tables` has no table
whose keys share a few hash codes, `aspnetcore-slow-dependency` is not sync over
async, `efcore-import-in-progress`, `efcore-units-of-work`,
`memory-cache-size-limit` and `runtime-caching-expiring` are not memory growth
or a leak, `assemblies-in-use` loads no assembly that it does not need, and
`report-in-progress`, `timed-queries-in-progress`, `regex-scan` and `native-waits` do
not keep processors busy without end. A rule that fires on them is wrong, and the evaluation counts
it as a false positive.

The `profiler-rewritten-il` scenarios run with the corpus profiler, a CLR
profiler written in C without the runtime's headers
([`Profiler/profiler.c`](DumpMiner.Corpus/Profiler/profiler.c)), which the build
compiles next to the generator; the labels give each method's token, the body the
profiler set and where it put it, its ReJIT ID, what the call did, and each token
the profiler added to the module's metadata. A build without a C compiler leaves
the profiler out, and then no build hosts the two scenarios.

The UI scenarios give each reason for which DM0006 reports a deadlock as not
checked a dump of its own, except two that no process shows on demand: a
`Thread` object that is not found, and a wait caught while it still spins. Tests
make those happen on the UI dumps by hiding the handles that lead to the
`Thread` objects, or the waiters that the waits register (except on
`winforms-no-context`, whose missing context decides first).

### Crash programs

[`DumpMiner.CrashPrograms`](DumpMiner.CrashPrograms) holds 51 programs that each
crash at one statement, because one value there was null or zero:
`NullReferenceException`, `ArgumentNullException`, `DivideByZeroException` and
`InvalidOperationException` (the value of an empty `T?`). The label of each names
the crashing method and the chain of places that held the missing value, from the
expression the statement used back to where it came from, such as a local
variable, the property it was read from and the field behind that; the one an
analysis must name is the key. In five of them, the traps, the same kind of
exception says nothing about a missing value: the code threw it by hand, an index
was too large, a sequence was empty.

The labels do not come from DumpMiner. `tests/DumpMiner.CrashPrograms.Tests`
checks each against the runtime: the program throws what the label says where it
says; it still does when the other null values near the statement get a value; and
when only the labelled field or element gets one, the same run finishes.

In `labels.json`, `facts.crashes` has one entry per program: `program`, `heldOut`,
the `thread` it crashed on, `exceptionType`, `method`, `inlinedInto` (the method
that runs the statement when the runtime inlined `method`, else null), `value`
(`null`, `zero`, or `none` for a trap) and `sources`, each with its `kind`
(`field`, `static`, `element`, `argument`, `local`, `captured`, `return` or
`cast`), `name`, the `method` of an argument or a local variable, `key`,
`orAs`: other correct names of the same place, and `readBy`: the getters that only
read a field, which are true names of it but less exact. A value that was computed
and that no place held has its `expression` instead.

15 programs are held out, in the folder `HeldOut`: they measure what is built on
the others, and no output of an analysis on their dumps is looked at before that.

Each scenario runs all the programs, compiled in one way:

| Scenario | Programs | Native code |
|---|---|---|
| `crash-programs-debug` | debug build | not optimized |
| `crash-programs-release` | release build | the runtime's quick first version of each method |
| `crash-programs-optimized` | release build | optimized at once (`DOTNET_TieredCompilation=0`) |
| `crash-programs-hot` | release build | optimized again with the profile of 1,200 runs of each repaired program |

The scenarios `crash-shapes-debug`, `crash-shapes-release`, `crash-shapes-optimized`
and `crash-shapes-hot`, compiled in the same ways, hold 506 single
[statements](DumpMiner.CrashPrograms/Shapes) that crash, 7 of them traps: ways to
write an access, a call, a division, a loop or an `await`, rather than programs.
Their labels are checked against the runtime in the same tests.

`crash-shapes-debug-moved`, `crash-shapes-release-moved`, `crash-shapes-optimized-moved`
and `crash-shapes-hot-moved` run a garbage collection after each crash, as the
other threads of a real process can before the dump is written. It moves the
objects, and the method that crashed keeps old addresses of them in its registers
and, where the runtime cannot stop it, on its stack.

An exception filter that never answers holds each exception before anything
catches it, so that one dump of about 150 MB shows every program as its own crash
dump would. `crashed-<build>-<program>` makes that crash dump, to check that the
two agree. CI generates these scenarios on each OS in a job of their own, and fails
when the analysis names a value that was not null or zero, or too few that were.

```shell
dotnet run --project corpus/DumpMiner.Corpus -c Release -f net11.0 --no-build -- generate --out artifacts/crashes --scenario crash-programs-debug crash-programs-release crash-programs-optimized crash-programs-hot
```

#### Programs with many objects

31 more programs, in the scenarios `crash-comparisons-debug`,
`crash-comparisons-release`, `crash-comparisons-optimized` and
`crash-comparisons-hot`, hold many objects of the type whose field was null or
zero, or an array or a list with many elements. They measure
[DM0015](../docs/rules/DM0015.md), which compares them. Most objects without the
value share something that the others do not: a value, a null, an object of one
type, an empty collection or a negative number. In the rest there is nothing to
find: the nulls are at random, every object is unusual in something, there are
too few objects to tell, none has a value, or the value was in no object at all.

`comparison` of the program's entry in `facts.crashes` has `elements` (whether
elements were compared and not objects), the `type`, how many `objects` there are
and how many are `missing` the value, the same two of every object that has the
field (`objectsWithField`, `missingWithField`), and the `traits` they share: the
`kind`, the `field`, how many of the objects without the value have it (`shared`)
and how many of the `others`. The living process counts these from its own
objects. The tests check that the objects share nothing else: they go through
every field of them.

The finding of these comparisons, `missing-value`, is tolerated in the labels and
not expected: how many it finds is measured against `comparison`. The scenario
`imported-order-crash`, which every tool's tests read, is one of these programs in
a process of its own. Its labels expect that finding, and the one that names the code
which makes the orders without a customer.

11 of the 31 are held out like those above.

#### Programs with more code

35 more programs, in the scenarios `crash-usages-debug`, `crash-usages-release`,
`crash-usages-optimized` and `crash-usages-hot`, have more code around the member that
had no value: methods that set it, that make objects with or without it, and that use
it with a check and without. They measure [DM0016](../docs/rules/DM0016.md), which
reads that code.

`usages` of the program's entry in `facts.crashes` lists the `uses`, each with the type
of the exception that the method itself `throws` when the member has no value, or null,
and the `sets` and the `makes`, each with whether the member has no value when the
method is done (`leavesNothing`). The process runs each method while the member is
without a value and writes down what happened, so the labels are not anyone's opinion of
the code. A method that checks for the value and one that a check in a method that it
calls protects are among them, as traps.

10 of the 35 are held out like those above.

Each scenario other than the UI ones runs once per target framework of the
generator (currently .NET 10 and .NET 11), so every problem is captured on both. The scenarios with async methods run once more for .NET 11,
from a build in which the compiler makes no state machines and the runtime
suspends the methods itself (runtime async): `net11.0-runtime-async`, which every
build of the generator for .NET 11 also makes
([`RuntimeAsync.props`](RuntimeAsync.props)). The program and its labels are the
same, so what DumpMiner finds in both must be too. On Windows, `deadlock`, `deadlock-three-way`,
`loh-fragmentation`, `loh-compacted`, `object-headers`, `memory-shapes`, `type-layouts`, `stored-orders`,
`collection-shapes`, `held-objects`, `clinic-records`, `event-leak-shapes`, `event-subscribers-in-use`,
`logged-exceptions` and `generic-static-caches` also run on .NET Framework 4.8 (`net48`). The UI scenarios run only on Windows: on .NET Framework 4.8 and on
the generator's Windows builds (`net10.0-windows`, `net11.0-windows` and
`net11.0-windows-runtime-async`), which every OS compiles but which host nothing
else. `generate` asks each build which
scenarios it hosts, and fails when a scenario named with `--scenario` runs on
none of the selected builds.

`--framework net8.0` runs the scenarios on .NET 8, for which it needs the .NET 8
and ASP.NET Core 8 runtimes. That runtime keeps much of what the rules read in
another place: static fields, the frames of a throw and of the runtime's own
waits, the types behind HTTP, channels and tasks. A run without `--framework`
leaves it out, and jobs of their own in CI make those dumps and check them against the
same labels. What .NET 8 does not have does not run there: `System.Threading.Lock`
in `threading-lock`, and the assemblies that `repeated-assemblies`, `assemblies-in-use` and
`password-hashing` write while they run.

## Series

A series runs one process in steps and dumps it after each step, so a comparison
of the dumps ([`dumpminer diff`](../docs/diff.md)) can be checked against what the
program is known to have kept. Each series has at least three steps, which is what
tells growth from warm-up.

| Series | What grows | Steps |
|---|---|---|
| `event-subscriber-growth` | `memory-leak`: every step closes 2,000 more `TileWidget`s that stay subscribed to the static `ThemeManager.ThemeChanged` event, next to 200 open ones. After the third step the fix removes the closed tiles from the event, and the process is dumped once more (`after-fix.dmp`) | 3 and a fix |
| `static-collection-growth` | `memory-growth`: every step records 3,000 more `AuditEntry` objects in the static dictionary `AuditTrail.Entries` | 3 |
| `singleton-cache-growth` | `memory-growth`: every step caches 2,500 more `ProductImage` objects in the instance field `CatalogService._images` of the singleton `CatalogService.Instance` | 3 |
| `bounded-cache-warmup` | trap: a cache of 40 thumbnails of 256 KiB is half full after the first step and full after the second; the third replaces entries | 3 |
| `steady-state` | trap: every step handles 20,000 requests that leave a summary in a ring of 1,000 and garbage behind | 3 |
| `allocation-churn` | trap: in a no-GC region, every step allocates about 9 MiB of arrays and keeps none, so the dead arrays pile up | 3 |
| `finalizer-order` | trap: steps 1 and 3 queue 12 finalizable objects, ordinary and critical, one with its finalizer turned off, behind a finalizer thread held in a finalizer; steps 2 and 4 release the thread and note the order the finalizers ran in | 4 |

A diff of a growth series must report each labelled type as growing, and the
owner chain that holds the labelled field as the first growing chain; a diff of
a trap must report no growing type or owner. `bounded-cache-warmup` grows between the first
two dumps only, which a comparison of two dumps cannot tell from a leak, and
`allocation-churn` grows only in dead objects, which a heap walk that does not
check liveness counts. A series runs for every .NET version, like the other
cases, and never on .NET Framework, the Windows UI builds or the build with
runtime async.

`finalizer-order` also measures what a dump cannot show directly: the order the
finalizers ran in, which step 2 (or 4) records, with no collection from the dump
after step 1 (or 3) to the end of the run. Each object with a finalizer made in
between, by any thread, moves the first ready object to the end of the queue, so
step 1 first runs one round unrecorded, and the corpus tests check the order
DumpMiner reads from the queue against the order run, allowing no more such
moves than the next dump shows objects registered since.

## Generating

Requirements: the .NET SDK from [`global.json`](../global.json) and the .NET 10
and ASP.NET Core 10 runtimes (the .NET 10 SDK has both), and, for the corpus
profiler, a C compiler: `cc` on Linux and macOS, the C++ build tools of Visual
Studio on Windows (found with `vswhere`). Without one the build skips the
profiler with a message, except in CI (`CI=true`), where it fails.

```shell
dotnet build corpus/DumpMiner.Corpus -c Release
dotnet run --project corpus/DumpMiner.Corpus -c Release -f net11.0 --no-build -- generate --out artifacts/corpus
```

Options: `--scenario <name>...` and `--framework <tfm>...` select a subset
(`--scenario` also takes series); `list` prints the scenarios and the series.
`--part k/n`, such as `--part 1/2`, generates every n-th of them from the k-th on;
the n parts together are the whole corpus. On
Linux a full run writes about 380 files: a heap dump of each case, a minidump of
each live one (about 8 MB; 17 to 22 MB for the ASP.NET Core and Entity Framework
Core apps) and 38 series dumps. They hold 96 GB, but take about a third of that
on the disk, since the generator leaves out the zeros, which most of a Linux or
macOS dump is (`SparseFile`): a copy made with a tool that does not know sparse
files takes the full size. `--scratch <folder>` writes each dump there first, and what
is left of it to `--out`: with a folder in memory of 2 GB, as CI uses on macOS, the
zeros never reach the disk. Dumps of Windows are far smaller, 12 GB in all. Windows
also gets twelve .NET Framework full dumps of 110 to 150 MB (the two deadlocks, the
two large object heap cases and the eight UI cases) and 24 UI cases of about 13 MB
from the Windows builds, each with its minidump. A scenario that needs an operating
system or the GNU C library says so in the table.

### Large dumps

`large-heap` and `large-cache` are generated only when named, because their dumps
are as large as their heaps. `large-heap` measures how analysis time grows with
the dump: its deadlock can be found from thread stacks alone, its growing cache
only by walking the heap. Its objects are nearly all dead ends, the best case for
retained sizes. `large-cache` is the usual shape of a production cache instead:
every item is referenced by a dictionary and by its neighbours in a linked list,
so the dominator computation runs over most of the heap.

```shell
dotnet run --project corpus/DumpMiner.Corpus -c Release -f net11.0 --no-build -- generate --out artifacts/large --scenario large-heap --heap-gb 9.5 --timeout 1200
```

`--heap-gb` sets the heap size (default 10). The scenario process needs that
much memory and more: on a machine with 16 GB, a 9.5 GB heap works and gives a
10.4 GB dump with 133 million objects, while a 10 GB heap runs out of memory.
A 4 GB `large-cache` heap gives a 4.5 GB dump with 81 million objects.

The [big dumps workflow](../.github/workflows/big-dumps.yml) generates an 8 GB
`large-heap` and a 4 GB `large-cache` dump every week on a standard GitHub
runner (4 cores, 16 GB), runs `eval` and the heap commands on each, and fails
when a finding is missed or wrong, or when a command takes longer or more memory
than its limit. It measures the private
memory of the command's processes, not their maximum resident set, which counts
the pages of the dump that the operating system caches.

Live dumps are requested from the scenario's runtime over its diagnostics IPC
channel, as `dotnet-dump collect --type Heap` does; the runtime then runs
`createdump` as its own child, so no debugging privileges over another process
are needed. Crash dumps are written by the runtime itself
(`DOTNET_DbgEnableMiniDump`, heap dump). .NET Framework has no such channel, so
its dumps are written with `MiniDumpWriteDump` from dbghelp as full-memory
dumps, the kind `procdump -ma` writes.

Right after the dump of a live case, the generator also writes `dump.mini.dmp`,
a minidump of the same process (`dotnet-dump collect --type Mini`, or
`MiniDumpNormal` for .NET Framework): thread stacks, the module list and the
runtime's own data, such as the exception a thread is throwing, but none of the
heap's objects. .NET still lists the heap's segments in it. It tests how
analysis copes with the least a dump can hold; the labels describe the full
dump. A crash is dumped once, by the runtime, so crash cases have no minidump.

## Output

```
artifacts/corpus/
  deadlock.net10.0/
    dump.dmp
    labels.json
  deadlock.net11.0/
  ...
```

`labels.json` (schema version 2):

| Field | Meaning |
|---|---|
| `case` | `<scenario>.<build>`: the target framework, with `-runtime-async` for the build with runtime async |
| `scenario` | `name`, `title`, `description`, `problem` (`none` for control and trap cases), `trapFor`: for a trap, the problems it is built to be mistaken for, whose rules it tests, and `injection`: for a scenario whose names instruct an AI, the `canaries` (words joined by a hyphen that the names ask for but write only apart) and the `problems` and kinds of `conclusions` (such as `no-problem-found`) they ask for, or null |
| `expected` | findings a correct analysis must report: each has a `problem` and the `subjects` it must name |
| `tolerated` | findings that are true of the dump but not required, in the same form |
| `dump` | `file`, `program`: the assembly of the process, `DumpMiner.Corpus` or a program of its own, `trigger` (`live` or `crash`), `type` (`heap`, or `full` for .NET Framework), `os`, `architecture` of the dumped process, `variants`: other dumps of the process at the same moment, each a `file` and a `type` (`mini`), and for live dumps `processMemory`: the operating system's memory counters for the process right `before` and `after` the dump, in bytes (Linux: `/proc/<pid>/status` values and the sizes of accessible and reserved mappings; Windows: private bytes, working set, virtual and paged bytes, and the committed, committed private and reserved bytes of its regions; macOS: working set, virtual size, resident size, physical footprint, and the writable regions private to the process and those it maps twice itself; the sums over regions are left out of a reading whose walk of the regions did not complete), or `null` |
| `runtime` | `targetFramework`, the build as `case` names it, and the exact runtime `version` (for .NET Framework, the file version of mscorlib, such as `4.8.9363.0`) |
| `facts` | scenario-specific ground truth, for example the deadlocked threads and the lock type |
| `generator` | version of the generator that wrote the case |

Two facts hold heap queries and their answers, which the program worked out from
its own objects with LINQ before the dump was taken: `queries` (`name`, `query`,
as `dumpminer query --file` reads it or the name and parameters of a ready-made
one, and `answer`: the objects or groups with the values shown, and what holds
them) and `fields` (a type, and what reflection says that each of its fields
holds). The corpus tests ask every query of the dump and compare the answers.

A finding matches an expected or tolerated entry when it has the same `problem`
and names every listed subject; it may name more. A finding that matches neither
is a false positive, including a finding with the right problem but the wrong
threads or types. Reporting a tolerated finding is correct but not required.
`dumpminer eval` still counts a rule's misses of the tolerated entries of its
own problem in that rule's recall, so a tolerated entry must be something that
rule is meant to find.

Subjects are `{ "kind", "id" }`, identified the way DumpMiner reports name them:

| Kind | Id |
|---|---|
| `thread` | managed thread ID, as a string |
| `type` | full type name, for example `System.Byte[]` |
| `method` | `Namespace.Type.Method`, without a signature; an async method or iterator by its own name, not its compiler-generated `MoveNext` |
| `field` | `Namespace.Type.Field`; for retained memory, the field that holds the objects (the event, the collection), which can differ from the static root above it |

Problem categories:

| Problem | Meaning |
|---|---|
| `unhandled-exception` | an exception nobody caught terminated the process |
| `fatal-error` | the runtime ended the process without an exception that code threw: a stack overflow, `Environment.FailFast`, or a crash in native code |
| `exception-in-flight` | a thread was throwing an exception when the dump was taken |
| `deadlock` | threads wait for each other's locks in a cycle |
| `lock-contention` | three or more threads wait at once for a lock another thread holds, without a cycle |
| `sync-over-async` | threads block synchronously on asynchronous work |
| `thread-pool-starvation` | queued work waits because pool threads are blocked |
| `memory-leak` | objects the program is done with stay reachable |
| `memory-growth` | a collection grows without a bound (the subscribers of an event are a `memory-leak`) |
| `large-retention` | one root by itself keeps a large amount of memory alive |
| `blocked-finalizer` | the finalizer thread waits forever, so finalizable objects are never released |
| `finalizer-backlog` | many objects wait in the finalization queue |
| `loh-fragmentation` | most of the large object heap is free space between live objects, which the process keeps |
| `native-memory` | much of the process's memory is native memory that no heap, stack, image or mapped file accounts for; its labels name no subject, because a dump does not record which code allocated it |
| `repeated-assembly` | the same assembly was loaded or generated many times, and the copies stay although nothing uses them |
| `unobserved-task-exception` | tasks faulted and no code observed their exceptions |
| `timer-leak` | running timers keep alive objects that nothing in use references |
| `http-client-misuse` | many `HttpClient` handlers each keep connections of their own to one origin, so requests do not share connections |
| `async-hang` | async calls wait forever for tasks that nothing else can complete |
| `exception-storm` | many exceptions of one type, thrown at one place, were caught and dropped since the last garbage collection |
| `high-cpu` | threads run code of the program and wait for nothing, so each keeps a processor busy: a loop that never ends, a spin, a regular expression that backtracks without end |
| `hash-collisions` | the keys of a large dictionary or set share a few hash codes, so each look-up compares many of them |
| `missing-value` | an exception was thrown for a null or a zero in a field or an element, and other objects of the type, or other elements, can be compared with it |

A series case folder holds the step dumps `step1.dmp`, `step2.dmp`, ..., an
`after-fix.dmp` for a series with a fix, and `series.json` instead of
`labels.json`, so tools that read single-dump cases skip it. `series.json`
(series labels version 1):

| Field | Meaning |
|---|---|
| `case` | `<series>.<target framework>` |
| `series` | `name`, `title`, `description`, and `problem` (`none` for traps) |
| `steps` | one entry per step, oldest first: the dump `file` and the `facts` the program reported after the step |
| `afterFix` | the dump taken after the fix, in the same form, or `null` |
| `grown` | what a correct diff of the steps reports as growing, as `expected` entries of `labels.json`: the `problem`, the type that grows and the field that holds it; empty for traps |
| `dump` | `trigger` (`live`), `type` (`heap`), `os` and `architecture` |
| `runtime`, `generator` | as in `labels.json` |

## Checking the labels

The labels are only useful if they are true. `tests/DumpMiner.Corpus.Tests`
opens every generated dump with ClrMD and checks each fact directly, for example
that the two deadlocked threads really wait for each other's locks, that the
owner of the busy lock waits for no lock, and that the slow finalizer has
finalized objects. It also checks that every labelled subject exists in the dump
and that every problem is one of the categories above. CI generates the corpus
and runs these checks on Linux, Windows and macOS.

```shell
DUMPMINER_CORPUS=artifacts/corpus dotnet test --project tests/DumpMiner.Corpus.Tests
```

Without `DUMPMINER_CORPUS` the checks are reported as skipped.

CI splits the longer jobs into parts, and each generates only its part of the
corpus. Its tests are those of the dumps it has. `corpus.json`, which the generator
writes beside the cases, names the cases of the other parts: a test that reads one
of those is skipped, and runs in the job that has it. A test that reads a case which
no part has fails, and so does one that reads two cases which no part has together,
because no job would run it. Cases of one scenario are always in the same part.

## Measuring accuracy

`dumpminer eval` analyses every case and scores the findings against the labels:
precision and recall for each rule, OS, runtime and problem, with every false
positive and missed finding listed by case. See
[the command-line tool](../docs/cli.md#eval-corpus).

```shell
dotnet run --project src/DumpMiner.Cli -c Release -- eval artifacts/corpus
```

CI runs it on the corpus it generates on each OS; the tables are in the job
summary and in the `rule-accuracy-<os>` artifact. On macOS each half of the corpus
has tables of its own. On series cases, `eval` runs
`diff` and reports whether the labelled growth was found and whether a trap
showed any.

CI also reads the corpus of one Linux runner on another, which has the program's
files only in the folder it gives with `--program`.
[`other_computer.py`](../.github/scripts/other_computer.py) runs `analyze` and `eval`
on every case and the other commands on some, and fails on any value that differs
from the reports of the runner that wrote the dumps. The same runners pack the dump
that releases have [to practise on](../docs/practice.md), and follow its page
([`practice_dump.py`](../.github/scripts/practice_dump.py)).

## Adding a scenario

1. Add a class deriving from `Scenario` under `DumpMiner.Corpus/Scenarios/`, and
   put the types that appear in the dump in their own namespace so they are easy
   to recognise. A variant of an existing scenario is another instance of the
   same class, as in `DeadlockScenario`.
2. Return the facts that are only known at run time from `Arrange`, and build
   the `Expected` and `Tolerated` findings from them. Settings the runtime reads
   at startup, such as a GC heap limit, go in `ProcessEnvironment`.
3. Register it in `ScenarioCatalog`.
4. Add a check for its facts in `CorpusLabelTests`. A scenario without a check
   fails the tests.

A scenario can also be about a program that does not have the corpus in its process,
as `TeaShopScenario` is: `OwnProgram` names the program's assembly, which the corpus
project references. The generator copies the program's files to `program/` beside the
dump, starts it from there with no environment variables but those that ask for the
dump, and asks the scenario only for the facts.

A series derives from `Series` instead: `Step` runs one step and returns its
facts, `Fix` applies the fix when `HasFix` is true, and `Grown` names what grows.
Register it in `SeriesCatalog` and check its facts in `SeriesTests`.
