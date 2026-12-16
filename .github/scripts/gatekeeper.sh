#!/usr/bin/env bash
# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
#
# What macOS does with DumpMiner as a browser downloads it: the app in its .dmg and the command-line tool in its
# .tar.gz are signed ad hoc and not notarized, so Gatekeeper judges them when they carry the quarantine attribute that
# a browser sets. Also whether the .NET tool, which `dotnet tool install` downloads, carries that attribute at all.
#
#   gatekeeper.sh <app .dmg> <command-line .tar.gz> <dumpminer installed as a .NET tool>
#
# Writes what it finds as Markdown to standard output, which the job's log keeps, and to $GITHUB_STEP_SUMMARY when it is
# set, for the install guide.
# Whatever Gatekeeper does with a quarantined copy is a finding, not a failure, and no step waits more than a minute
# for a dialog that nobody on a runner can answer. It fails only when the app or the tool does not run once the
# attribute is removed, as the install guide tells people to do.

set -uo pipefail

if [[ $# -ne 3 ]]; then
    echo "usage: gatekeeper.sh <app .dmg> <command-line .tar.gz> <installed .NET tool>" >&2
    exit 2
fi
dmg=$1 archive=$2 tool=$3
summary=${GITHUB_STEP_SUMMARY:-}
work=$(mktemp -d)
work=$(cd "$work" && pwd -P)
failed=0

# The attribute Safari writes on a download: flags, the time in hexadecimal seconds, the agent and an event ID.
quarantine="0083;$(printf '%x' "$(date +%s)");Safari;$(uuidgen)"

say() {
    printf '%s\n' "$@"
    [[ -z $summary ]] || printf '%s\n' "$@" >> "$summary"
}

# Runs a command with a time limit, and records its exit code and output.
attempt() {
    local title=$1 seconds=$2
    shift 2
    local output code
    output=$(perl -e 'alarm shift; exec @ARGV or die "cannot run $ARGV[0]: $!\n"' "$seconds" "$@" 2>&1 | tail -n 40)
    code=$?
    if [[ $code -eq 142 ]]; then
        output+=$'\n'"(stopped after $seconds s)"
    fi
    say "**$title**: exit code $code" '' '```' "${output:-(no output)}" '```' ''
    return "$code"
}

attribute() {
    local value
    value=$(xattr -p com.apple.quarantine "$1" 2>/dev/null) || value="none"
    say "- \`com.apple.quarantine\` on \`${1#"$work"/}\`: \`$value\`"
}

# Whether the app started within some seconds, from wherever macOS ran it (a quarantined app can run translocated, from
# a random read-only folder); it is ended if so.
app_started() {
    local seconds=$1 running
    for ((i = 0; i < seconds * 2; i++)); do
        if running=$(pgrep -lf 'DumpMiner[.]app/Contents/MacOS/dumpminer-desktop'); then
            say "Running: \`$running\`" ''
            pkill -9 -f 'DumpMiner[.]app/Contents/'
            return 0
        fi
        sleep 0.5
    done
    return 1
}

say "### What Gatekeeper does with a downloaded copy" ''
say "macOS $(sw_vers -productVersion) ($(sw_vers -buildVersion)), $(uname -m)." ''
if ! attempt "spctl --status" 10 spctl --status || ! spctl --status | grep -q 'assessments enabled'; then
    attempt "sudo spctl --master-enable" 30 sudo spctl --master-enable
    attempt "spctl --status, after --master-enable" 10 spctl --status
fi
say "A browser's download is simulated with \`xattr -w com.apple.quarantine '$quarantine'\`." ''

say "#### The app, from its .dmg" ''
mkdir "$work/download" "$work/mount" "$work/Applications"
cp "$dmg" "$work/download/DumpMiner.dmg"
xattr -w com.apple.quarantine "$quarantine" "$work/download/DumpMiner.dmg"
attempt "spctl --assess --type open --context context:primary-signature -vv DumpMiner.dmg" 30 \
    spctl --assess --type open --context context:primary-signature -vv "$work/download/DumpMiner.dmg"
if attempt "hdiutil attach the quarantined .dmg" 60 hdiutil attach "$work/download/DumpMiner.dmg" -nobrowse -readonly -mountpoint "$work/mount"; then
    attribute "$work/mount/DumpMiner.app"
    # As a person drags the app out; cp, like the Finder, copies extended attributes.
    cp -R "$work/mount/DumpMiner.app" "$work/Applications/"
    hdiutil detach "$work/mount" > /dev/null
else
    say "The quarantined .dmg did not mount; the app is copied from the .dmg as built."
    hdiutil attach "$dmg" -nobrowse -readonly -mountpoint "$work/mount" > /dev/null
    cp -R "$work/mount/DumpMiner.app" "$work/Applications/"
    hdiutil detach "$work/mount" > /dev/null
fi
app="$work/Applications/DumpMiner.app"
attribute "$app"
attribute "$app/Contents/Resources/host/dumpminer"
say ''
if ! xattr -p com.apple.quarantine "$app" > /dev/null 2>&1; then
    say "The copy did not keep the attribute, so it is set on everything in the copied app, as on a copy that kept it." ''
    find "$app" -exec xattr -w com.apple.quarantine "$quarantine" {} +
fi
attempt "codesign --verify --deep --strict" 60 codesign --verify --deep --strict --verbose=2 "$app"
attempt "spctl --assess --type execute -vv DumpMiner.app" 60 spctl --assess --type execute -vv "$app"
attempt "syspolicy_check distribution DumpMiner.app" 60 syspolicy_check distribution "$app"
attempt "open -a DumpMiner.app, quarantined" 30 open -a "$app"
if app_started 20; then
    say "The quarantined app **started**." ''
else
    say "The quarantined app **did not start** within 20 s." ''
fi
attempt "syspolicyd's log of the last two minutes about DumpMiner" 60 \
    log show --last 2m --style compact --predicate 'process == "syspolicyd" AND eventMessage CONTAINS[c] "dumpminer"'

# Without the dialog that may still be waiting for an answer.
pkill -f CoreServicesUIAgent
xattr -dr com.apple.quarantine "$app"
attribute "$app"
say ''
attempt "spctl --assess --type execute -vv DumpMiner.app, attribute removed" 60 spctl --assess --type execute -vv "$app"
attempt "open -a DumpMiner.app, attribute removed" 30 open -a "$app"
if app_started 60; then
    say "Once the attribute is removed, the app **starts**." ''
else
    say "Once the attribute is removed, the app **did not start** within 60 s." ''
    echo "::error::The app did not start once its quarantine attribute was removed."
    failed=1
fi

say "#### The command-line tool, from its .tar.gz" ''
name=$(basename "$archive" .tar.gz)
cp "$archive" "$work/download/"
xattr -w com.apple.quarantine "$quarantine" "$work/download/$name.tar.gz"
# In Terminal, as the install guide says.
mkdir "$work/tar"
attempt "tar -xzf the quarantined archive" 60 tar -xzf "$work/download/$name.tar.gz" -C "$work/tar"
attribute "$work/tar/$name"
attribute "$work/tar/$name/dumpminer"
say ''
# Double-clicked in the Finder, which extracts with Archive Utility next to the archive.
open -a "Archive Utility" "$work/download/$name.tar.gz"
for ((i = 0; i < 120; i++)); do
    [[ -x "$work/download/$name/dumpminer" ]] && break
    sleep 0.5
done
pkill -f "Archive Utility[.]app"
if [[ -x "$work/download/$name/dumpminer" ]]; then
    say "Archive Utility, as the Finder opens the archive:"
    attribute "$work/download/$name"
    attribute "$work/download/$name/dumpminer"
    say ''
else
    say "Archive Utility did not extract the archive within 60 s." ''
fi
for folder in "$work/tar/$name" "$work/download/$name"; do
    [[ -x "$folder/dumpminer" ]] || continue
    where=${folder#"$work"/}
    attempt "spctl --assess --type execute -vv $where/dumpminer" 60 spctl --assess --type execute -vv "$folder/dumpminer"
    attempt "$where/dumpminer --version, as extracted" 60 "$folder/dumpminer" --version
    if ! xattr -p com.apple.quarantine "$folder/dumpminer" > /dev/null 2>&1; then
        say "The attribute did not reach \`$where\`, so it is set on everything in it, as on a copy that kept it." ''
        find "$folder" -exec xattr -w com.apple.quarantine "$quarantine" {} +
        attempt "spctl --assess --type execute -vv $where/dumpminer, quarantined" 60 spctl --assess --type execute -vv "$folder/dumpminer"
        attempt "$where/dumpminer --version, quarantined" 60 "$folder/dumpminer" --version
    fi
    xattr -dr com.apple.quarantine "$folder"
    if ! attempt "$where/dumpminer --version, attribute removed" 60 "$folder/dumpminer" --version; then
        echo "::error::$where/dumpminer did not run once its quarantine attribute was removed."
        failed=1
    fi
done

say "#### The .NET tool, installed by dotnet tool install" ''
attribute "$tool"
say ''
attempt "spctl --assess --type execute -vv dumpminer" 60 spctl --assess --type execute -vv "$tool"
if ! attempt "dumpminer --version" 60 "$tool" --version; then
    echo "::error::The installed .NET tool did not run."
    failed=1
fi

pkill -9 -f 'DumpMiner[.]app/Contents/'
pkill -f CoreServicesUIAgent
rm -rf "$work"
exit "$failed"
