# What if: what a fix would free

`dumpminer whatif <dump> --cut <cut>` answers "if these references were gone,
what would the garbage collector free, and what would keep the rest alive?". It
removes the references from the live heap of the dump, computes the heap and
its [dominators](retained-report.md) again, and reports the difference. The
JSON report
([`whatif-report.schema.json`](../schemas/1.2/whatif-report.schema.json)) is
the same document that agents read.

```shell
dumpminer retained app.dmp --json             # find the root, field or owner to cut
dumpminer whatif app.dmp --cut root:Shop.Cache.Entries
dumpminer whatif app.dmp --cut field:Shop.Tile._image --cut owner:9a705cb02b2248a7 --json
```

## Cuts

A cut names references without addresses, so it can be taken from a retained
report or a dump comparison and applied to another dump of the same program.

| Cut | Removes |
|---|---|
| `root:<name>` | What every root of that name references: a static field (`Namespace.Type.Field`, one per application domain), a `[ThreadStatic]` field (named the same way, one per thread) or a GC handle, as a retained report names them. |
| `field:<Type>.<field>` | The reference in that field of every live object of the type or of a type derived from it. Type names are compared without the parts that differ between builds, as in [signatures](retained-report.md#signatures); a property's backing field can be named by the property, and compiler-generated names such as `<>4__this` are written as they are. The field must hold a reference: a field of a struct type, and array elements, match nothing. |
| `owner:<signature>` | Every reference into the owner, or an owner below it, from outside them: the owner is detached. The signature must come from a report with the same `signatureVersion`. |

Several cuts are removed together. That answers what one dominator tree cannot:
memory that two holders share, which a retained report counts as
`sharedBytes`, is freed only when both let go. Cuts may overlap, as an owner
and an owner below it do: a reference is removed once, and counts in
`matchedReferences` of every cut that names it. A cut that matches no
reference in the dump is an error (`invalid-arguments`, exit code 2), so a
name or a signature from another program is never silently ignored.

Cutting a root whose name no other root has frees exactly its retained size;
cutting a name that several roots share frees at least the sum of theirs.
Detaching an owner frees exactly what the roots reach only through it or the
owners below it: at least its retained size, more when other objects were kept
alive only by several of its objects together. The owners left can include one
with the detached owner's signature: objects it shared with others that now
only the owner above it holds. Tests check both on every corpus dump, the
second against a walk from the roots, and that removing the field or root a
retention label names frees the labelled type.

Tests also check a prediction against the fix it predicts: the
`event-subscriber-growth` series of the corpus has a dump taken after the
closed tiles were removed from the event. From the last dump before it,
detaching the owner of the closed tiles predicts the count of every type it
frees exactly, and cutting the event's root predicts the live bytes within 1%
(0.07% measured). The root cut frees a little more than the fix did: the
handlers of the open tiles, which the fix keeps.

## The report

| Property | Meaning |
|---|---|
| `status`, `reasonCode` | As in a [retained report](retained-report.md#the-report). |
| `thresholds` | `top` and `minBytes` of the freed types and owners listed. |
| `cuts` | Each cut as given, with `matchedReferences`: the references it names, the roots of that name for a root cut (null when the heap was not measured). |
| `before`, `after` | `liveObjects` and `liveBytes` of the heap as the dump has it, and without the cut references. |
| `freed` | `objects` and `bytes` freed, and `types`: the types with the most freed bytes (`type`, `objects`, `bytes`), a [page](cli.md#pages-of-a-list) of them with `total`, `skip`, `truncated` and `items`. |
| `owners` | The owners of the heap without the cut references, in the shape of a retained report's `owners`. |
| `timing` | `graphMs` (heap walk, reference graph and its dominators), `whatIfMs` (matching the cuts and computing the heap without them), `totalMs`; the first two are null when the heap was not measured. Not deterministic. |

`before`, `after`, `freed` and `owners` are null when the heap was not measured.

## Cost

A what-if costs a little more than a retained report: the dominators are
computed before and after the cuts. Memory is that of a retained report and, in
memory or a temporary file as a retained report's arrays are, a copy of the
reference graph without the cut references (4 bytes per node and per reference
that is left), plus 4 bytes per node while owner cuts are matched. The
dominators of the heap as the dump has it are released before those of the heap
without the cuts are computed.

On the 10.4 GB dump of the corpus's large heap (131.9 million live objects),
read from the page cache on 4 cores, a root cut took 66 s, of which 59 s for the
heap as the dump has it, and an owner cut 78 s. An owner signature taken from a
2.3 GB dump of the same program matched there.
