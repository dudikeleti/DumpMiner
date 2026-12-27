# Heap queries

A heap query finds the objects of a dump's managed heap by the values of their
fields, or counts them by those values: the orders that are still open, how many
sessions each tenant has, the collections that hold the most items, the strings
that contain a connection string and what keeps them.

A query answers a question and judges nothing. The [rules](rules/README.md)
claim that something is a problem, with fixed thresholds that the corpus
measures; a query lists what matches the numbers you give it.

There are three ways to ask one on the command line:

```shell
dumpminer queries                                  # the queries that come with DumpMiner
dumpminer query app.dmp --ready biggest-collections --set items=5000
dumpminer query app.dmp --type Shop.Order --where "Status = Paid" --group-by TenantId
dumpminer query app.dmp --file open-orders.json
```

`dumpminer fields app.dmp --type Shop.Order` lists the names a query can use for
the objects of a type. The options are described in
[the command-line tool](cli.md#query-dump).

The [desktop app](desktop.md) has the ready-made queries under Heap, in Queries:
each is a form that offers the dump's own types, fields and enum names to pick
from. Its expert view gives the command for what the form asks.

An AI agent asks the same through the [MCP server](mcp.md#tools): `list_queries`
and `list_fields` give it the names, and `query_heap` takes a ready-made query
or the parts of its own, written as the options of `dumpminer query`. It has no
argument for `from.generation`.

## Ready-made queries

| Name | Finds | What can be changed |
|---|---|---|
| `objects-by-field` | The objects of a type whose field has a value | `type`, `field`, `op`, `value`, `ignoreCase`, `derived` |
| `group-by-field` | How many objects of a type have each value of a field | `type`, `field`, `minCount`, `derived` |
| `repeated-keys` | The values of a key that several objects of a type share: a row loaded again for every request | `type`, `key`, `copies` (2), `derived` |
| `biggest-collections` | The collections and arrays of objects that hold the most items, and what holds them | `items` (10,000) |
| `nearly-empty-collections` | The collections and arrays with much room and few items, most unused bytes first | `capacity` (1,000), `fillPercent` (10) |
| `disposed-objects` | The live objects whose own flag says that they were disposed, and what holds them | `flag` |
| `text-in-strings` | The strings that contain a text, and what holds them | `text`, `ignoreCase` |
| `event-subscribers` | The delegates that call the most methods, and the events that hold them | `subscribers` (10) |
| `web-requests` | The requests an ASP.NET Core app has not finished: method, path, endpoint, and whether the client is gone | Nothing |
| `web-requests-by-endpoint` | How many of them each endpoint serves | `by`, `minCount` |

Each is a file in [`queries/`](../queries/) in the same format as your own
queries, with the list of what can be changed. To go further than its
parameters, save it and edit it:

```shell
dumpminer query app.dmp --ready repeated-keys --set type=Shop.Product --set key=Id --save-query products.json
```

### Web requests

`web-requests` reads the objects of `DefaultHttpContext` whose `_active` is
true, a field that ASP.NET Core keeps for reading dumps; SOS's `dumprequests`
lists the same ones. A connection keeps the context of a request it answered to
use it again, and such a context is not active. ASP.NET Core 6 does not mark the
first request of a connection, so in its dumps those are missing.

What a context says of its request is in `_features.Collection`, whose type
depends on the server:

- Kestrel, for HTTP/1.1 and HTTP/2 alike: all that these queries read. A method
  that Kestrel has no name for is `Custom`. A request has no endpoint when no
  route has its path, and also before routing chose one, as when it waits for a
  thread. `_connectionAborted` is true when the client is gone: the app still
  works on an answer that nobody waits for.
- IIS, for an app it hosts in its own process: the method, the path and the
  query string. The endpoint and `_connectionAborted` are `no such field`, and
  counting by the endpoint is refused: count by the path.
- HTTP.sys: none of them, only that the request is there.

To count the requests whose clients are gone, or those of each path:

```shell
dumpminer query app.dmp --ready web-requests-by-endpoint --set by=_features.Collection._connectionAborted
dumpminer query app.dmp --ready web-requests-by-endpoint --set by=_features.Collection.Path
```

## The format

A query is a JSON object. The schema is
[`heap-query.schema.json`](../schemas/1.3/heap-query.schema.json)
(`dumpminer schema heap-query`), and `$schema` in a file lets an editor offer
the names.

```json
{
  "name": "paid-orders-by-tenant",
  "from": { "type": "Shop.Order", "derived": true },
  "where": [
    { "field": "Status", "op": "eq", "value": "Paid" },
    { "field": "Lines.count()", "op": "ge", "value": 100 }
  ],
  "groupBy": ["TenantId"],
  "sum": "Total.Amount",
  "orderBy": "sum"
}
```

| Property | Meaning |
|---|---|
| `name`, `description` | For people; the answer repeats them. |
| `from.type` | The full name of a type, as `dumpminer types` lists it. Without it, the objects of every type. |
| `from.derived` | Whether to look at the objects of the types that derive from it or implement it too. Default: false. The answer says how many were left out. |
| `from.liveness` | `live` (default), `dead` or `all`: whether a root reaches the object. |
| `from.generation` | One part of the heap: `gen0`, `gen1`, `gen2`, `large`, `pinned` or `frozen`. |
| `where` | What an object must match, all of it: up to 16 conditions of a `field`, an `op`, a `value` and, for text, `ignoreCase`. |
| `groupBy` | Up to 4 fields. The answer then has a row for each combination of their values, with its objects counted, instead of a list of objects. |
| `minCount` | With `groupBy`: the fewest objects of a row. |
| `sum` | A number to add up over the objects that match, and over each row. |
| `orderBy`, `descending` | Objects: a field, `size()` by default. Rows: `count` (default), `bytes` or `sum`. The largest come first unless `descending` is false. |
| `show` | Up to 32 fields to give with each object listed. |
| `holders` | Whether to say what holds the objects that match. |

A property or a name that a version of DumpMiner does not know is an error, and
is never skipped: a query written for a later version would otherwise get the
answer to another question. How many objects or rows to list is not part of a
query; it belongs to who asks (`--top` and `--skip`).

### Fields

A field is named as the program names it: `Status`, also when the compiler
stores it as `<Status>k__BackingField`, or as `Status@` in F#. A dot goes on into
a struct that the object holds or an object that it references:
`Customer.Address.City`. A null on the way makes the value null. When a type
hides a field of its base type, the name means the field as seen from
`from.type`.

A name with `()` is computed from the object, or from the one a field
references. A number or another value that a field holds in the object itself is
no object, so only `value()` applies to it:

| Name | Value |
|---|---|
| `value()` | The object itself as a value: a string's text, or the value in a box |
| `size()` | The bytes the object takes by itself, not what it references |
| `type()` | The full name of its type |
| `length()` | The characters of a string, or the elements of an array |
| `count()`, `capacity()` | The items of a collection, and those it has room for without growing. An array of objects or structs counts as a collection unless a collection keeps its items in it |
| `filled()`, `fillPercent()`, `unusedBytes()` | How many of the places of `capacity()` are in use, as a number and in percent, and the bytes of the others |
| `subscribers()` | The methods a delegate calls |
| `disposed()` | Whether a flag of the object says that it was disposed: a `bool` or `int` field with one of the names programs commonly give it. `dumpminer queries` lists them |

DumpMiner reads the collections of `System.Collections`,
`System.Collections.Generic`, `System.Collections.Concurrent` and
`System.Collections.Immutable` by the fields each runtime version gives them. An
object of another type has no `count()`; name the field in which it keeps its
own.

### Operators

| Operator | Written | For |
|---|---|---|
| `eq`, `ne` | `=`, `!=` | Every value, and null |
| `lt`, `le`, `gt`, `ge` | `<`, `<=`, `>`, `>=` | Numbers, characters, times and durations |
| `contains`, `starts-with`, `ends-with` | the same | Text |
| `same-as` | the same | Every value: the one that the object at an address has there. A row of a group gives the address of one of its objects, so `same-as` asks for the others |

An enum's value is the name of a member (`Paid`) or a number. Times, durations
and GUIDs are text:
`2026-03-01T10:00:00Z`, `00:30:00`. Text is compared character by character.

### What counts as equal

Values are compared and grouped by what they are, not by where they are: two
strings with the same text are one value, and so are two boxes that hold the same
number, and two `Guid`s. An object of a class is itself only, whatever its fields
hold: group by one of its fields instead.

An object whose type has no such field does not match and is in no row. A null
matches only `= null`, and `!=` with anything else; it is a row of its own.

## The answer

`--json` writes the
[heap query report](../schemas/1.3/heap-query-report.schema.json): the query,
and in `result` the number of objects looked at (`examined`), the ones that match
with their bytes (`matched`), their `types`, and a page of the `objects` or of
the `groups`.

What the dump cannot tell is said, not dropped:

- `notRead` counts the objects that may match or not, because the dump lacks the
  memory of a value that a condition compares.
- A value that cannot be read is `unreadable` where it is shown, and a row of its
  own in groups. So is a struct field whose type the runtime's library does not
  name: in a Windows dump of .NET 10, a generic struct over primitive types, such
  as `Memory<byte>`. An `int?` is read all the same.
- `derivedNotExamined` counts the live objects of derived types when the query
  asks for a type alone.
- `summed` is how many objects had a number to add.
- `similarTypes` names types whose names resemble one that no object is of.

A name that no object has, a value that means nothing for a field (`Units = many`)
and an enum member that does not exist are errors, whose message lists what there
is. They never give an answer of 0. When every object has a null on the way, as
in `Buyer.Address` where no order has a buyer, the dump cannot tell whether the
rest of the name exists, and the value is null. A field declared as an interface,
an abstract class or `object` holds what the program put there, so a name after
it that none of those objects has is no error where it is only shown (`show`):
the value is `absent`, as in a [web request](#web-requests) under IIS.

### What holds the objects

With `holders`, each object names the fields and roots that reference it. A
collection, an array or a delegate is not a holder: DumpMiner goes on to the field
that holds it, so an item of a dictionary is held by `Shop.Cache.Items`, not by
an array of entries. `result.holders` counts the objects of each. An object that
two fields hold counts for both, so the counts can add up to more than the
objects. This tells who references an object, not which reference keeps it
alive; [`roots`](cli.md#roots-dump-address) and
[`retained`](retained-report.md) tell that.

## Time and memory

A query walks the live heap once. On a dump of 2 GB with 28 million objects, on
a machine with 4 cores, a query by a field took 12 seconds and 180 MB of private
memory, grouping 9 million objects by a key that no two share 24 seconds and
1.1 GB, and the queries that look at every object and at what holds it 25 seconds
and 950 MB. The weekly run on an 8 GB dump fails above 90, 120 and 150 seconds.

## Privacy

A query can show the text of strings, and a count of the strings that contain a
guess tells what is in them. `dumpminer query` shows both to you, on your
machine. Read an answer before you share it, as any report made from a dump
([Privacy](privacy.md#sharing-reports-and-logs)).

An AI agent or a model gets neither, unless you start the server with
`--include-object-contents`: a text shows only its length, and a query that
compares what is in a text is refused. It can still group by a text, compare it
with null, and find the objects that have the same text as one it knows
(`same-as`), which tells how texts repeat and not what they say.
