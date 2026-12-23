# Installing DumpMiner

DumpMiner comes three ways. Each one holds the same self-contained `dumpminer`
command-line tool, so none of them needs .NET on the machine:

- The **desktop app**, for Windows x64, macOS on Apple silicon and Linux x64,
  from its installer or, on Windows and macOS, from a
  [package manager](#package-managers). It includes `dumpminer`, which it runs
  as its host. Homebrew puts it on `PATH`; otherwise each system's section
  below gives its full path, which a terminal or an
  [MCP client](mcp.md#setting-up) can run.
- The **command-line archives**: a folder with `dumpminer` in it, for Windows x64,
  Linux x64 and macOS on Apple silicon. Extract it and run it.
- The **.NET tool**: `dotnet tool install --global dumpminer`, for people who
  already have the .NET SDK 10 or later, on the same three systems.

DumpMiner opens a dump on the operating system it was taken on, and
[Linux dumps on Windows](dump-access.md#linux-dumps-on-windows) too. For any other
pair, install it on the system the dump comes from. A container or a virtual machine
works, as long as its Linux uses glibc (see [Downloads](#downloads)).

## Which to choose

Take the desktop app to read a dump yourself: it shows the verdict, the evidence
and the views of threads, heap, code and modules. On Windows and macOS, a
package manager installs it with one command and updates it with another. Take a
command-line archive for scripts, CI jobs, servers and AI agents over
[MCP](mcp.md) on a machine without the .NET SDK. Take the .NET tool when you
already have the .NET SDK and want `dotnet tool update` to update it.

## Package managers

On Windows and macOS, a package manager installs the desktop app from the
release's own installer, after it checks the download against the SHA-256
checksum that it holds for that release.

### winget, on Windows

[winget](https://learn.microsoft.com/windows/package-manager/winget/), the
Windows Package Manager, comes with Windows 11 and current versions of Windows
10. In a terminal:

```powershell
winget install DudiKeleti.DumpMiner
```

It installs DumpMiner for your user account, into `%LOCALAPPDATA%\DumpMiner`,
without administrator rights, as [the installer](#the-app-on-windows) does, and
without the "Windows protected your PC" prompt: winget marks the installer it
downloads from its community repository as coming from a trusted site, which
Windows runs without asking. Smart App Control still blocks DumpMiner while it
is on ([Smart App Control](#smart-app-control)).

```powershell
winget upgrade DudiKeleti.DumpMiner     # to the latest release
winget uninstall DudiKeleti.DumpMiner
```

For `winget uninstall`, DumpMiner 2.0.0 opens its uninstaller's window, where
you select "Uninstall"; later versions uninstall without a window.

### Homebrew, on macOS

[Homebrew](https://brew.sh) installs DumpMiner from its own tap,
[`dudikeleti/tap`](https://github.com/dudikeleti/homebrew-tap): Homebrew's main
cask repository does not accept apps that fail macOS's Gatekeeper checks, as an
app that is not notarized does.

```shell
brew install --cask dudikeleti/tap/dumpminer
```

Naming the cask in full, as above, adds the tap and trusts only this cask:
Homebrew runs nothing else from the tap until you trust it
([Tap trust](https://docs.brew.sh/Tap-Trust)). The cask:

- installs `DumpMiner.app` into `/Applications`;
- links its `dumpminer` into Homebrew's `bin` folder (`/opt/homebrew/bin`), so
  a terminal or an MCP client runs it as `dumpminer`;
- removes the quarantine attribute that Homebrew puts on what it downloads, so
  macOS opens DumpMiner without the steps that
  [the app on macOS](#the-app-on-macos) needs after a download. Homebrew says so
  as it installs. As with `xattr -dr com.apple.quarantine`, macOS then does not
  check the app; Homebrew installed it only because its checksum is the one the
  release lists in `SHA256SUMS`.

```shell
brew upgrade --cask dumpminer            # to the latest release
brew uninstall --cask dumpminer          # removes the app and the link
brew uninstall --cask --zap dumpminer    # also deletes its settings, its log and the symbol cache
brew untap dudikeleti/tap                # then removes the tap
```

Homebrew trusts the cask while it is installed; once you uninstall it, Homebrew
warns that the tap is not trusted until you remove the tap. The symbol cache
that `--zap` deletes, `~/Library/Application Support/DumpMiner`, is shared with
a `dumpminer` installed another way, which downloads again what it needs.

## Downloads

Each release on the
[releases page](https://github.com/dudikeleti/DumpMiner/releases) holds these
files. In the names below, replace `2.2.0` with the version you download.

| File | What it is |
|---|---|
| `DumpMiner_2.2.0_x64-setup.exe` | The desktop app's installer for Windows x64. |
| `DumpMiner_2.2.0_aarch64.dmg` | The desktop app for macOS on Apple silicon. |
| `DumpMiner_2.2.0_amd64.deb` | The desktop app for Debian, Ubuntu and their derivatives (x64). |
| `DumpMiner-2.2.0-1.x86_64.rpm` | The desktop app for Fedora and other RPM-based distributions (x64). |
| `dumpminer-2.2.0-win-x64.zip` | The command-line tool for Windows x64. |
| `dumpminer-2.2.0-linux-x64.tar.gz` | The command-line tool for Linux x64. |
| `dumpminer-2.2.0-osx-arm64.tar.gz` | The command-line tool for macOS on Apple silicon. |
| `dumpminer.2.2.0.nupkg` and `dumpminer.<system>.2.2.0.nupkg` | The [.NET tool](#the-net-tool)'s packages, the files nuget.org serves. |
| `SHA256SUMS` | The SHA-256 checksum of every other file, to [check a download](#checking-a-download). |

Releases after 2.0.0 hold each desktop installer a second time, the same file
under a name without the version: `DumpMiner-windows-x64-setup.exe`,
`DumpMiner-macos-arm64.dmg`, `DumpMiner-linux-x64.deb` and
`DumpMiner-linux-x64.rpm`. A link such as
`https://github.com/dudikeleti/DumpMiner/releases/latest/download/DumpMiner-windows-x64-setup.exe`
always gives the latest release's installer. `SHA256SUMS` lists these names too.

`DumpMiner.app.tar.gz`, the `.sig` files and `latest.json` are for the desktop
app's updater, and `dotnet tool install` fetches the `.nupkg` files from
nuget.org. You do not need to download them.

There are no builds for Intel Macs, Windows on Arm or Linux on Arm. The Linux
builds need glibc, as Debian, Ubuntu, Fedora and most other distributions have:
they do not run on Alpine or another distribution built on musl.

## Checking a download

DumpMiner's files are not code signed yet, so your system cannot tell you who
made them. Two checks can: the checksums, and the build provenance. Do at least
one before you run a file, and always before you bypass a warning of your system
as described below.

### Checksums

Download `SHA256SUMS` into the folder that holds your download, then, in that
folder:

On Linux:

```shell
sha256sum --check --ignore-missing SHA256SUMS
```

On macOS, name the file you downloaded:

```shell
grep ' dumpminer-2.2.0-osx-arm64.tar.gz$' SHA256SUMS | shasum -a 256 -c
```

Each command prints the file's name followed by `OK` when the file is intact.

On Windows, in PowerShell:

```powershell
Get-FileHash .\DumpMiner_2.2.0_x64-setup.exe
Select-String -Path .\SHA256SUMS -Pattern DumpMiner_2.2.0_x64-setup.exe -SimpleMatch
```

The first command prints the file's hash in capital letters, the second the line
of `SHA256SUMS` for that file, with the hash in small letters. The two hashes
must be the same. If they differ, delete the file and download it again.

### Build provenance

Each release is built by this repository's
[release workflow](../.github/workflows/release.yml) on GitHub's runners, which
records, for every file that `SHA256SUMS` lists, where and from which commit it
was built
([artifact attestations](https://docs.github.com/actions/security-for-github-actions/using-artifact-attestations)).
To check a file, use the [GitHub CLI](https://cli.github.com), signed in with
`gh auth login`:

```shell
gh attestation verify DumpMiner_2.2.0_amd64.deb --repo dudikeleti/DumpMiner
```

It succeeds only when the file is byte for byte one that a workflow of
`dudikeleti/DumpMiner` built.

## The desktop app

### The app on Windows

The installer installs DumpMiner for your user account only, into
`%LOCALAPPDATA%\DumpMiner`, without administrator rights.

1. Download `DumpMiner_2.2.0_x64-setup.exe`.
2. Your browser may warn that the file is not commonly downloaded:
   - In Microsoft Edge, the download says the file "isn't commonly downloaded".
     Open the downloads list, point at the file, select "..." (More actions),
     then "Keep". Edge warns again: select "Show more", then "Keep anyway".
   - In Google Chrome, the download may be marked as suspicious, which Chrome
     says of an uncommon file. Open the downloads list from the download icon in
     the toolbar, and choose to download the file anyway.
3. [Check the download](#checking-a-download).
4. Run the installer. Windows may show "Windows protected your PC". Select "More
   info", check that the app is the installer you downloaded, then select "Run
   anyway". Windows shows this for a file that is not signed until that version
   has been downloaded widely.
5. Follow the installer. It adds DumpMiner to the Start menu.
6. Start DumpMiner from the Start menu.

If Windows says that Smart App Control blocked the installer, see
[Smart App Control](#smart-app-control).

The app joins the "Open with" list of `.dmp` files; it does not become their
default program ([Opening dumps from the system](desktop.md#opening-dumps-from-the-system)).
Its own `dumpminer` is `%LOCALAPPDATA%\DumpMiner\host\dumpminer.exe`.

To uninstall it, open "Settings" > "Apps" > "Installed apps", select "..." next
to DumpMiner, then "Uninstall". On Windows 10, the list is "Apps & features":
select DumpMiner, then "Uninstall".

#### Smart App Control

Smart App Control, in Windows 11, blocks apps that are not signed unless
Microsoft knows them as safe. DumpMiner is not signed yet, so while Smart App
Control is on, Windows blocks the installer, the app, and `dumpminer.exe` from a
command-line archive or the .NET tool alike. Smart App Control has no exception
for one app: Microsoft states that there is no way to let one app through.

You can:

- Leave Smart App Control on and use DumpMiner on another Windows machine,
  where it is off.
- Turn Smart App Control off: open "Windows Security", then "App & browser
  control" > "Smart App Control settings", and select "Off". This turns off its
  protection for every app on the machine, not only for DumpMiner. Windows 11
  with recent updates can turn it on again in the same place; on older versions
  of Windows 11, turning it back on takes a reset or a reinstall of Windows.

While Smart App Control is in evaluation mode, it blocks nothing.

### The app on macOS

The app runs on Macs with Apple silicon and macOS 14 or later. It is signed ad
hoc and not notarized by Apple, so macOS refuses to open it the first time, and
you allow it once in System Settings. Since macOS Sequoia 15, Control-clicking
the app and choosing "Open" no longer does this. [Homebrew](#homebrew-on-macos)
installs it without these steps.

1. Download `DumpMiner_2.2.0_aarch64.dmg`.
2. [Check the download](#checking-a-download).
3. Open the `.dmg` file, and drag DumpMiner to the Applications folder in its
   window.
4. Open DumpMiner from the Applications folder. macOS says that it cannot check
   DumpMiner for malicious software, or could not verify it; the wording differs
   between versions. Select "Done", not "Move to Trash".
5. Choose Apple menu > "System Settings", then select "Privacy & Security" in the
   sidebar. Scroll down to "Security", where macOS says that DumpMiner was
   blocked, and select "Open Anyway". The button is there for about an hour after
   you tried to open the app.
6. macOS asks again. Select "Open Anyway" (or "Open"), enter your login password,
   and select "OK".

DumpMiner then opens, and macOS remembers your choice.

If macOS says instead that DumpMiner "is damaged and can't be opened", or moves
it to the Trash, there is no "Open Anyway" button. Then, once the checksum or the
provenance of the `.dmg` checked out:

1. Drag DumpMiner from the `.dmg` to the Applications folder again, if it is in
   the Trash.
2. In Terminal, run:

   ```shell
   xattr -dr com.apple.quarantine /Applications/DumpMiner.app
   ```

3. Open DumpMiner from the Applications folder.

`xattr -dr com.apple.quarantine` removes, from the app and every file in it, the
mark that your browser put on the download. Gatekeeper asks before it opens an
app that carries that mark; without it, macOS opens DumpMiner without asking.
The risk is that macOS no longer asks about this copy, so it would open a
tampered copy the same way. Run the command only on a copy whose checksum or
provenance you checked, and only on DumpMiner.

The app opens `.dmp` files from Finder's "Open With" menu, without becoming
their default program. Its own `dumpminer` is
`/Applications/DumpMiner.app/Contents/Resources/host/dumpminer`. To uninstall
it, drag DumpMiner from the Applications folder to the Trash.

### The app on Linux

The packages are for x64. They are built on Ubuntu 22.04, so they need a
distribution whose C library (glibc) is that version's or newer.

On Debian, Ubuntu and their derivatives:

```shell
sudo apt install ./DumpMiner_2.2.0_amd64.deb
```

On Fedora and other distributions that install with `dnf`:

```shell
sudo dnf install ./DumpMiner-2.2.0-1.x86_64.rpm
```

The package manager also installs the packages the app depends on, such as
OpenSSL. Start DumpMiner from the applications menu, or run
`dumpminer-desktop`. The app opens core dumps from the file manager's "Open
With" menu. The app's files are in `/usr/lib/DumpMiner`, and its own `dumpminer`
is `/usr/lib/DumpMiner/host/dumpminer`.

The package is named `dump-miner`. To uninstall it:

```shell
sudo apt remove dump-miner    # Debian, Ubuntu
sudo dnf remove dump-miner    # Fedora
```

### Updating the app

The app checks for a new version only when you ask: select "Check for updates"
in its title bar, then "Install and restart". It installs the update and starts
again. If you installed it with a [package manager](#package-managers), you can
also update it there. On Linux, installing the update asks for your password, as
installing the package did. See [Updates](desktop.md#updates).

## The command-line archives

Each archive holds one folder, `dumpminer-2.2.0-<system>/` (`win-x64`,
`linux-x64` or `osx-arm64`), with the self-contained `dumpminer` (`dumpminer.exe`
on Windows), DumpMiner's license and the notices of the components it ships.
Keep the folder's files together.

### The archive on Windows

In PowerShell, in the folder that holds the download:

1. [Check the download](#checking-a-download).
2. Remove the mark Windows puts on downloaded files, so that the files you
   extract do not carry it:

   ```powershell
   Unblock-File .\dumpminer-2.2.0-win-x64.zip
   ```

3. Extract the archive, and give the folder a name without the version, so that
   an update can replace it:

   ```powershell
   Expand-Archive .\dumpminer-2.2.0-win-x64.zip -DestinationPath "$env:LOCALAPPDATA\Programs"
   Rename-Item "$env:LOCALAPPDATA\Programs\dumpminer-2.2.0-win-x64" dumpminer
   ```

4. Add the folder to your user `PATH`:

   ```powershell
   [Environment]::SetEnvironmentVariable('Path', [Environment]::GetEnvironmentVariable('Path', 'User') + ";$env:LOCALAPPDATA\Programs\dumpminer", 'User')
   ```

5. Open a new terminal, and run:

   ```powershell
   dumpminer --version
   ```

   It prints DumpMiner's version.

If Smart App Control blocks `dumpminer.exe`, see
[Smart App Control](#smart-app-control).

### The archive on Linux

1. [Check the download](#checking-a-download).
2. Extract the archive, and give the folder a name without the version:

   ```shell
   mkdir -p ~/.local/lib
   tar -xzf dumpminer-2.2.0-linux-x64.tar.gz -C ~/.local/lib
   mv ~/.local/lib/dumpminer-2.2.0-linux-x64 ~/.local/lib/dumpminer
   ```

3. Add the folder to `PATH` in your shell's startup file, here Bash's:

   ```shell
   echo 'export PATH="$HOME/.local/lib/dumpminer:$PATH"' >> ~/.bashrc
   ```

4. Open a new terminal, and run `dumpminer --version`.

`dumpminer` uses the system's OpenSSL to download a runtime's DAC over HTTPS
([Opening dumps](dump-access.md)). Most distributions install it.

### The archive on macOS

A browser marks what it downloads as coming from the internet, and macOS then
refuses to run `dumpminer` because it is not notarized. Either download the
archive with `curl`, which does not mark it, or remove the mark after you
extracted it.

1. Download the archive and `SHA256SUMS` with `curl`, or with your browser:

   ```shell
   curl -LO https://github.com/dudikeleti/DumpMiner/releases/download/v2.2.0/dumpminer-2.2.0-osx-arm64.tar.gz
   curl -LO https://github.com/dudikeleti/DumpMiner/releases/download/v2.2.0/SHA256SUMS
   ```

2. [Check the download](#checking-a-download).
3. Extract the archive, and give the folder a name without the version:

   ```shell
   mkdir -p ~/.local/lib
   tar -xzf dumpminer-2.2.0-osx-arm64.tar.gz -C ~/.local/lib
   mv ~/.local/lib/dumpminer-2.2.0-osx-arm64 ~/.local/lib/dumpminer
   ```

4. If you downloaded the archive with a browser, remove the mark from the folder
   and every file in it. On files without the mark, the command changes nothing.

   ```shell
   xattr -dr com.apple.quarantine ~/.local/lib/dumpminer
   ```

   This lets macOS run these files without checking them, so run it only on a
   download whose checksum or provenance you checked.

5. Add the folder to `PATH` in your shell's startup file, here zsh's, the default
   shell of macOS:

   ```shell
   echo 'export PATH="$HOME/.local/lib/dumpminer:$PATH"' >> ~/.zshrc
   ```

6. Open a new terminal, and run `dumpminer --version`.

### Updating and removing

To update, delete the old folder, then download the new archive and repeat the
steps before the one that adds the folder to `PATH`: the new folder has the same
name, so `PATH` needs no change. To remove DumpMiner, delete the folder and the
line you added to `PATH`.

## The .NET tool

The .NET tool installs the same self-contained `dumpminer` from
[NuGet](https://www.nuget.org). Installing it needs the .NET SDK 10 or later
(`dotnet --version` prints the SDK's version); running it does not, because the
tool brings its own .NET runtime. It is published for Windows x64, Linux x64 with
glibc and macOS on Apple silicon. On Alpine and other Linux built on musl it
installs, because the .NET SDK takes the Linux x64 package for them, but it does
not run; on any other system, installing it fails.

```shell
dotnet tool install --global dumpminer
```

To run it once without installing it, use `dnx`, which downloads the latest release
and passes on what follows `--`: `dnx dumpminer --yes -- analyze app.dmp`.

A prerelease, such as a release candidate, installs only when you ask for one:

```shell
dotnet tool install --global dumpminer --prerelease        # the latest prerelease
dotnet tool install --global dumpminer --version 2.0.0-rc.1  # one version
```

The command lands in `~/.dotnet/tools` on Linux and macOS, and in
`%USERPROFILE%\.dotnet\tools` on Windows, where it is a batch file,
`dumpminer.cmd`, that starts the tool's `dumpminer.exe`. The SDK adds that folder to `PATH`
when it first runs, so open a new terminal and run `dumpminer --version`. If the
terminal does not find `dumpminer`, add the folder to `PATH` yourself, as for the
[command-line archives](#the-command-line-archives).

On macOS, `dotnet tool install` does not mark the files it downloads as coming
from the internet, so macOS runs the tool without the step that the
[archive](#the-archive-on-macos) needs.

To update it, or to remove it:

```shell
dotnet tool update --global dumpminer
dotnet tool uninstall --global dumpminer
```

`dotnet tool update` moves to the latest release; add `--prerelease` to move to
the latest prerelease. See
[.NET tools](https://learn.microsoft.com/dotnet/core/tools/global-tools) for how
.NET tools work.

## Next steps

- [Command-line tool](cli.md): every command, with `dumpminer analyze <dump>` to
  start.
- [Serving AI agents over MCP](mcp.md): set up Claude Code, Claude Desktop, VS
  Code or Grok Build.
- [The desktop app](desktop.md): what the app shows.
