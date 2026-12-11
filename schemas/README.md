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

## Releases

A released version never changes. `SHA256SUMS` lists the files of every
released version, in `sha256sum` format; a test fails when a listed file
changes, and when a schema has a version older than its newest one that is not
listed. To release a version, run this in `schemas/` and commit the result:

```sh
sha256sum <version>/*.schema.json >> SHA256SUMS
```

`tests/golden/<version>/` keeps documents of each version, each named after its
schema: one for every document that shares the version, which is every schema
here but the two evaluation reports, of the rules and of investigations. Every document of the current major version
must stay readable, and CI validates each one against the schema of its own
version.
