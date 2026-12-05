# Analysis rules

Each rule checks for one kind of problem and has a stable ID: a published ID
always means the same check. Rules that only read thread stacks run before rules
that walk the heap, so a first verdict is available early.

| ID | Rule | Problem | Cost |
|---|---|---|---|
| [DM0001](DM0001.md) | Exception in flight | `exception-in-flight` | stacks |

`dumpminer rules --json` lists the rules of the installed version.
