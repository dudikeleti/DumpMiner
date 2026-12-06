# Schemas

The JSON Schemas (draft 2020-12) of every JSON document DumpMiner writes, one
folder per `schemaVersion`:

```text
schemas/<schemaVersion>/<name>.schema.json
```

Each schema's `$id` is the URL of its own file on `master`, so the
`schemaVersion` of a document names the schema that describes it. The files are
generated from the .NET contract types; do not edit them by hand.

`"x-dumpminer-open": true` marks an enum that may gain values in a later minor
version; validators ignore the keyword. See
[the analysis report](../docs/analysis-report.md#versioning) for the
compatibility rules.
