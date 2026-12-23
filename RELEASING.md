# Releasing DumpMiner

A release is cut by the maintainer, from one commit of `master`, by pushing a
tag. The [release workflow](.github/workflows/release.yml) builds and tests
everything from that tag and creates a draft release; nothing is public until
the maintainer publishes the draft.

## What a release contains

| Files | What they are |
|---|---|
| `DumpMiner_<version>_x64-setup.exe` | The desktop app's installer for Windows x64, for the current user |
| `DumpMiner_<version>_aarch64.dmg` | The desktop app for macOS on Apple silicon |
| `DumpMiner_<version>_amd64.deb`, `DumpMiner-<version>-1.x86_64.rpm` | The desktop app for Linux x64 |
| `DumpMiner.app.tar.gz` and the `.sig` files | What the app's updater downloads, and their signatures |
| `latest.json` | The update manifest the app reads |
| `dumpminer-<version>-<system>.zip` / `.tar.gz` | The command-line tool and MCP server for `win-x64`, `linux-x64` and `osx-arm64`, self-contained |
| `dumpminer.<version>.nupkg`, `dumpminer.<system>.<version>.nupkg` | The .NET tool's packages, which publishing pushes to nuget.org |
| `SHA256SUMS` | The SHA-256 of every file above |

Every file listed in `SHA256SUMS` also has a build provenance attestation,
which `gh attestation verify <file> --repo dudikeleti/DumpMiner` checks.
[Installing DumpMiner](docs/install.md) is the user's side of these files.

## Versions

- `VersionPrefix` in [`Directory.Build.props`](Directory.Build.props) is the
  version being prepared, such as `2.0.0`. Builds that are not releases are
  `<VersionPrefix>-dev.<run>`.
- A release tag is `v<VersionPrefix>` for a final release, or
  `v<VersionPrefix>-rc.<n>` for a release candidate. The workflow fails when the
  tag's version does not start with `VersionPrefix`.
- A tag with a `-` makes a prerelease. The desktop app's updater only offers the
  latest published release that is not a prerelease, so release candidates never
  reach installed apps as updates. The .NET tool's prerelease versions are
  installed only with `--prerelease` or `--version`.
- [`CHANGELOG.md`](CHANGELOG.md) must have a section for the version before the
  tag: the workflow takes the release notes from it, and stops before it builds
  anything when the section is missing or empty. A release candidate uses the
  section of its version, `## [<VersionPrefix>] - Unreleased` or dated; a final
  release needs the date, `## [<VersionPrefix>] - YYYY-MM-DD`.
- A version is tagged once. nuget.org keeps the first package of a version for
  good, and the publish workflow skips a version it already has, so a tag moved
  to another commit would publish a release whose .NET tool is not the one built
  from it. A broken release candidate is followed by the next one; a broken
  final release, by the next patch version.

## Steps

1. **Test the build.** The maintainer installs the app built from the exact
   commit to release (the Windows installer from a run of the release workflow
   on that commit, from the Actions tab), tries it by hand and decides that it
   is ready.
2. **Check CI.** Every job of the CI workflow passed on that commit, with all
   of its jobs run (as on every push to `master`).
3. **Update the changelog.** For a final release, the version's section in
   `CHANGELOG.md` gets the release date instead of `Unreleased`, in a commit of
   its own; that commit is the one to tag, after steps 1 and 2 on it. When the
   release is the first with a new `schemaVersion`, the same commit freezes its
   schemas: run `sha256sum <version>/*.schema.json >> SHA256SUMS` in `schemas/`
   (see [the schemas](schemas/README.md#releases)). From then on a test fails
   when one of those files changes.
4. **Tag.** The maintainer creates the tag on that commit and pushes it:
   `v2.0.0` or `v2.0.0-rc.1`.
5. **Let the workflow build.** On the tag, the release workflow builds the
   installers, the archives and the .NET tool's packages on each system,
   installs and runs each one, signs the updates with the release key (the
   `TAURI_SIGNING_PRIVATE_KEY` and `TAURI_SIGNING_PRIVATE_KEY_PASSWORD` secrets),
   writes `latest.json` and `SHA256SUMS`, attests every file and creates a draft
   release with the changelog's notes.
6. **Review the draft.** In the repository's Releases, check that the draft
   has every file in the table above, that its notes are the version's
   changelog section, and that the macOS job's summary of what Gatekeeper does
   with a downloaded copy matches what [Installing DumpMiner](docs/install.md)
   tells users. Then publish it.
7. **Publish the .NET tool.** Publishing the release runs the
   [publish workflow](.github/workflows/publish-tool.yml), which checks the
   release's `.nupkg` files against `SHA256SUMS` and their attestations, and
   pushes them to nuget.org: each system's package first, then, once nuget.org
   serves those, the package that lists them, so that `dotnet tool install` never
   finds the tool without its packages. It needs one of:
   - trusted publishing: a trusted publishing policy on nuget.org for this
     repository and the workflow file `publish-tool.yml`, and the repository
     variable `NUGET_USER` set to the nuget.org user name that owns it;
   - or an API key that may push `dumpminer` and `dumpminer.*`, in the
     repository secret `NUGET_API_KEY`.

   Without either, the workflow fails and says what to set up; it can then be
   run again from the Actions tab with the release's tag. nuget.org validates
   and indexes each package before `dotnet tool install` sees it, usually within
   minutes; the workflow waits for that.

   For a final release, the workflow's second job then adds the version to the
   [MCP Registry](https://registry.modelcontextprotocol.io) as
   `io.github.dudikeleti/dumpminer`, from the entry in the package
   ([`.mcp/server.json`](src/DumpMiner.Cli/.mcp/server.json) with the version
   filled in). It needs no credentials: the registry accepts the workflow's OIDC
   token for the repository's owner, and the `mcp-name` line in
   [`PACKAGE.md`](src/DumpMiner.Cli/PACKAGE.md) as proof that the package belongs
   to the entry. What the registry has of a version cannot be changed, only
   hidden, and a job that failed can be run again on its own.
8. **Update the package managers.** For a final release, the
   [Homebrew tap](https://github.com/dudikeleti/homebrew-tap) moves its cask to
   the new version by itself within three hours of publishing: its Update
   workflow checks the `.dmg` against `SHA256SUMS` and its attestation, and
   installs and runs the cask on macOS before it commits. winget needs a pull
   request to [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs)
   with the new version of the `DudiKeleti.DumpMiner` manifest, which Komac or
   wingetcreate make from the installer's URL; Microsoft's checks and a
   moderator then merge it.
9. **Start the next version.** After a final release, raise `VersionPrefix`
   and add a `## [<next version>] - Unreleased` section to `CHANGELOG.md`.
