# Contributing to DumpMiner

Thank you for helping. This guide explains how to propose a change and what a
pull request needs before it can be merged. Everyone taking part in the project
is expected to follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## Before you start

- **Bugs:** search the existing issues, then open one with the steps to reproduce,
  the DumpMiner version, the host OS and the runtime of the dumped process.
- **Features and larger changes:** open an issue first so the approach can be agreed
  before you invest time in code.
- **Security problems:** do not open a public issue. Follow [SECURITY.md](SECURITY.md).

## Never share a memory dump

A dump is a copy of a process's memory. It can contain passwords, tokens,
connection strings, personal data and customer data, even when the process looked
harmless. Do not attach dumps, core files, `.gcdump` or trace files to issues,
pull requests or discussions.

To show a problem, prefer a small program that reproduces it. DumpMiner's own
test dumps are generated on demand from synthetic programs and are never committed.

## Pull requests

- Keep each pull request focused on one change. Split refactoring from behaviour
  changes.
- Add or update tests for every behaviour change. A bug fix should come with a test
  that fails without the fix.
- Make sure the build and all tests pass locally.
- Describe what changed, why, and how you verified it.
- Update the documentation when behaviour or usage changes.

## Commit messages

- Subject line: imperative mood, at most 72 characters, no trailing period
  (for example `Add DAC locator for Linux dumps`).
- Body: explain why the change is needed and anything a reviewer could not infer
  from the diff. Wrap at 72 characters.
- One logical change per commit.

## Developer Certificate of Origin

DumpMiner uses the [Developer Certificate of Origin](https://developercertificate.org)
(DCO) instead of a contributor license agreement. By signing off a commit, you
certify that you wrote the change or otherwise have the right to submit it under
the project's license.

Sign off each commit with `git commit -s`, which adds a line like:

```
Signed-off-by: Jane Developer <jane@example.com>
```

The name and email must match the commit author.

## AI-assisted contributions

You may use AI tools to help write a contribution. You remain the author: you must
understand and review every line, make sure it can be submitted under the
project's license, and sign off the commit yourself. AI tools must not add a
`Signed-off-by` line on your behalf.

## License

By contributing, you agree that your contributions are licensed under the
[Apache License 2.0](LICENSE).
