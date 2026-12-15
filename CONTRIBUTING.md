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

## Development setup

Install the .NET 11 SDK; the exact version is pinned in [`global.json`](global.json).
Then, from the repository root:

```shell
dotnet build
dotnet test
dotnet format --verify-no-changes
```

The build treats warnings as errors and enforces the code style in
[`.editorconfig`](.editorconfig). CI runs the same steps on Linux, Windows and
macOS, for pull requests into `master` that are not drafts: mark a draft ready
for review to run it, and a pull request stacked on another one runs once it
targets `master` and gets a new push. A pull request that changes only the
desktop app or the documentation runs only the jobs those need, as
[`ci_jobs.py`](.github/scripts/ci_jobs.py) decides, and the check "CI passed"
says whether every job it needs passed. NuGet versions are managed centrally in
[`Directory.Packages.props`](Directory.Packages.props) and locked with
`packages.lock.json` files: after changing a dependency, run `dotnet restore`,
commit the updated lock files, and update
[`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).

The desktop app in [`desktop/`](desktop) also needs Node.js 22 and Rust, and on
Linux the WebKitGTK development packages; [The desktop app](docs/desktop.md#building-and-running-the-app)
says how to build, run and test it.

`dotnet pack src/DumpMiner.Cli --configuration Release` makes the .NET tool's
packages in `src/DumpMiner.Cli/bin/Release`: `dumpminer`, which lists the
systems, and a self-contained package for each of `win-x64`, `linux-x64` and
`osx-arm64`. Packing needs Node.js, which writes each package's third-party
notices; `-p:ToolRuntimeIdentifiersToPack=linux-x64` packs that system's package
only. To try one, install it from that folder, with the version `dotnet pack`
gave it, so that nuget.org's own release of the tool is not taken instead:
`dotnet tool install dumpminer --version 2.0.0-dev --add-source src/DumpMiner.Cli/bin/Release --tool-path <folder>`.
[RELEASING.md](RELEASING.md) says how a release is made.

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

The name and email must match the commit author. A CI check verifies this on
every pull request from contributors other than the maintainer and Dependabot,
whose pull requests only change dependency versions.

## AI-assisted contributions

You may use AI tools to help write a contribution. You remain the author: you must
understand and review every line, make sure it can be submitted under the
project's license, and sign off the commit yourself. AI tools must not add a
`Signed-off-by` line on your behalf.

## License

By contributing, you agree that your contributions are licensed under the
[Apache License 2.0](LICENSE).
