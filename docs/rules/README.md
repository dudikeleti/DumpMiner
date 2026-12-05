# Analysis rules

Each rule checks for one kind of problem and has a stable ID: a published ID
always means the same check. Rules that only read thread stacks run before rules
that walk the heap, so a first verdict is available early.

| ID | Rule | Problem | Cost |
|---|---|---|---|
| [DM0001](DM0001.md) | Exception in flight | `exception-in-flight` | stacks |
| [DM0002](DM0002.md) | Unhandled exception | `unhandled-exception` | stacks |
| [DM0003](DM0003.md) | Deadlock | `deadlock` | stacks |
| [DM0004](DM0004.md) | Lock contention | `lock-contention` | stacks |
| [DM0005](DM0005.md) | Blocked finalizer | `blocked-finalizer` | stacks |
| [DM0006](DM0006.md) | Sync over async | `sync-over-async` | stacks |
| [DM0007](DM0007.md) | Thread-pool starvation | `thread-pool-starvation` | stacks |

`dumpminer rules --json` lists the rules of the installed version.
