# 0022. A heap query is data, read strictly

- Status: Accepted
- Date: 2026-12-22

## Context

Finding objects by the values of their fields is what people open a heap dump
for, and DumpMiner could not do it: `objects` lists the objects of a type, and
nothing filtered or counted them by a field. Other tools offer a query language
(OQL, LINQ snippets). A language is a parser, an editor, an error for every
mistake and a compatibility promise, and most people who would use one want a
handful of questions with other numbers.

The same question also has more than one asker: a person at the command line, a
form in the desktop app, an agent over MCP, and later a check in CI that fails
when a number passes a threshold.

## Decision

- **A query is a JSON document, and not text in a language.** It has a published
  schema. The command line's options, the app's form and an agent's arguments all
  make the same document, and one engine answers it. A language, if one comes, is
  another way to write that document.
- **The queries that come with DumpMiner are documents too**, with a list of
  parameters that says which properties each one sets. Nothing in the engine
  knows them by name, so whatever they can do, a user's own query can do.
- **A query is read strictly.** The result documents tolerate what they do not
  know ([0015](0015-contract-1-0.md)), because a reader that skips a property
  loses a detail. A reader of a query that skips a condition answers another
  question and does not say so. So an unknown property, operator or value is an
  error, and a query needs no version number: the version that lacks something
  refuses it.
- **What the objects cannot answer is an error, and what the dump cannot answer
  is counted.** A field that no object has, or a value that means nothing for a
  field, is refused with the names there are, and is never an answer of 0. Only
  a value that is shown, of an object that an interface or `object` field holds,
  may be missing from all of them: what is there differs from program to program,
  and the answer says that it is missing. An object whose value the dump lacks is
  counted apart.
- **Values are compared by what they are.** Two strings with the same text are
  the same value, and so are two equal boxed numbers; an object of a class is
  equal to itself only.
- **A query claims nothing.** It has no severity and no threshold of its own, and
  its result is not a finding. Rules keep fixed thresholds that the corpus
  measures. A check, when it comes, is a query with a threshold that the user
  sets, in a place of its own in the report.
- **Text can be withheld.** An asker that may not see text gets its length only,
  and is refused a condition that compares what is in a text: the number of
  strings that contain a guess gives the text away.

## Consequences

- The scenarios of the corpus write queries with the answers their living objects
  gave, and the engine must give the same answers for the dump. A new property or
  computed value comes with such questions.
- The document has no `or`, no arithmetic and no join. Each can be added as a new
  property, which an older version refuses.
- Reading strictly breaks a query file when its user goes back to an older
  version of DumpMiner. The message names the property and says so.
