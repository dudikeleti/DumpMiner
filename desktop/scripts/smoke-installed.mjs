// Installs a package as a person would and checks that the installed app works, then uninstalls it:
//
// 1. The installed `dumpminer` analyses a dump from the app's own folder: the self-contained runtime is complete.
// 2. The app, given the dump as "Open with" gives it, starts its host and an engine for that dump: the window loaded
//    the page under its content security policy, the page took the path from the shell, and the host it found among
//    the app's resources opened the dump.
// 3. Once the app is killed, its host and engines end too.
// 4. The file association is registered, and uninstalling removes the app and the association.
// 5. The app carries its license and the notices of the components it ships.
//
//   node scripts/smoke-installed.mjs <installer: .exe, .dmg or .deb> <dump>
//
// It changes the machine (installs, writes the registry, kills processes): run it on a CI runner or a test machine.
import { execFileSync, spawn } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, realpathSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';

const [installer, dump] = process.argv.slice(2).map((path) => resolve(path));
if (installer === undefined || dump === undefined) {
    throw new Error('Usage: node scripts/smoke-installed.mjs <installer> <dump>');
}

const run = (file, args, options = {}) => execFileSync(file, args, { encoding: 'utf8', ...options });
const step = (text) => console.log(`\n== ${text}`);

/** The running processes whose executable's path starts with `prefix`, with their command lines. */
function processesFrom(prefix) {
    if (process.platform === 'win32') {
        const script = `Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -like '${prefix}*' } | Select-Object ProcessId, CommandLine | ConvertTo-Json -AsArray`;
        const found = JSON.parse(run('pwsh', ['-NoProfile', '-Command', script]) || '[]');
        return found.map((p) => ({ pid: p.ProcessId, command: p.CommandLine ?? '' }));
    }

    return run('ps', ['-axo', 'pid=,command='])
        .split('\n')
        .map((line) => /^\s*(\d+)\s+(.*)$/.exec(line))
        .filter((match) => match !== null && match[2].startsWith(prefix))
        .map((match) => ({ pid: Number(match[1]), command: match[2] }));
}

/** The command lines of every process with DumpMiner in it, to show what ran when a step fails. */
function dumpMinerProcesses() {
    const lines =
        process.platform === 'win32'
            ? run('pwsh', [
                  '-NoProfile',
                  '-Command',
                  'Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -like \'*dumpminer*\' } | ForEach-Object { "$($_.ProcessId) $($_.CommandLine)" }',
              ])
            : run('ps', ['-axo', 'pid=,command=']);
    return lines
        .split('\n')
        .filter((line) => /dumpminer/i.test(line) && !line.includes('smoke-installed'))
        .join('\n');
}

async function waitFor(what, seconds, check) {
    const deadline = Date.now() + seconds * 1000;
    for (;;) {
        const result = check();
        if (result) {
            return result;
        }

        if (Date.now() > deadline) {
            console.log(`DumpMiner processes:\n${dumpMinerProcesses()}`);
            throw new Error(`${what} did not happen within ${seconds} s.`);
        }

        await sleep(500);
    }
}

function kill(pid) {
    if (process.platform === 'win32') {
        run('taskkill', ['/F', '/PID', String(pid)]);
    } else {
        process.kill(pid, 'SIGKILL');
    }
}

// Where each system's installer puts the app, and how to start, find and remove it.
const systems = {
    win32: () => {
        const folder = join(process.env.LOCALAPPDATA, 'DumpMiner');
        const classes = 'HKCU\\Software\\Classes';
        const uninstallKey = 'HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\DumpMiner';
        return {
            folder,
            host: join(folder, 'host', 'dumpminer.exe'),
            app: join(folder, 'dumpminer-desktop.exe'),
            install: () => run(installer, ['/S'], { stdio: 'inherit' }),
            association: () => {
                run('reg', ['query', `${classes}\\.dmp\\OpenWithProgids`, '/v', 'DumpMiner.Dump']);
                const command = run('reg', ['query', `${classes}\\DumpMiner.Dump\\shell\\open\\command`, '/ve']);
                if (!command.includes(`"${join(folder, 'dumpminer-desktop.exe')}" "%1"`)) {
                    throw new Error(`The open command of DumpMiner.Dump is not the installed app: ${command}`);
                }
                // Joining "Open with" must not take .dmp files over from the program that opens them.
                const owner = (() => {
                    try {
                        return run('reg', ['query', `${classes}\\.dmp`, '/ve']);
                    } catch {
                        return '';
                    }
                })();
                if (owner.includes('DumpMiner')) {
                    throw new Error(`DumpMiner made itself the default program of .dmp files: ${owner}`);
                }
            },
            launch: () => spawn(join(folder, 'dumpminer-desktop.exe'), [dump], { detached: true, stdio: 'ignore' }).pid,
            uninstall: async () => {
                // What winget runs to uninstall without asking.
                const quiet = run('reg', ['query', uninstallKey, '/v', 'QuietUninstallString']);
                if (!quiet.includes(`"${join(folder, 'uninstall.exe')}" /S`)) {
                    throw new Error(`QuietUninstallString is not the silent uninstaller: ${quiet}`);
                }
                // The uninstaller copies itself to a temporary folder and returns at once; wait for the copy's work.
                run(join(folder, 'uninstall.exe'), ['/S']);
                await waitFor('Uninstalling', 120, () => !existsSync(join(folder, 'dumpminer-desktop.exe')));
                await waitFor('Removing the file association', 30, () => {
                    try {
                        run('reg', ['query', `${classes}\\DumpMiner.Dump`], { stdio: 'ignore' });
                        return false;
                    } catch {
                        return true;
                    }
                });
            },
        };
    },
    darwin: () => {
        // The real path: macOS's temporary folder is under /var, a link to /private/var, and the app's processes run
        // from the real one.
        const applications = realpathSync(mkdtempSync(join(tmpdir(), 'dumpminer-applications-')));
        const bundle = join(applications, 'DumpMiner.app');
        const folder = join(bundle, 'Contents');
        return {
            folder,
            host: join(folder, 'Resources', 'host', 'dumpminer'),
            app: join(folder, 'MacOS', 'dumpminer-desktop'),
            install: () => {
                const mount = mkdtempSync(join(tmpdir(), 'dumpminer-dmg-'));
                run('hdiutil', ['attach', installer, '-nobrowse', '-readonly', '-mountpoint', mount], { stdio: 'inherit' });
                try {
                    // As a person drags the app out of the image; cp keeps the code signatures.
                    run('cp', ['-R', join(mount, 'DumpMiner.app'), applications]);
                } finally {
                    run('hdiutil', ['detach', mount], { stdio: 'inherit' });
                }

                run('codesign', ['--verify', '--deep', '--strict', '--verbose=2', bundle], { stdio: 'inherit' });
                console.log(run('codesign', ['--display', '--verbose=2', join(folder, 'Resources', 'host', 'dumpminer')], { stdio: 'pipe' }));
            },
            association: () => {
                const types = JSON.parse(run('plutil', ['-extract', 'CFBundleDocumentTypes', 'json', '-o', '-', join(folder, 'Info.plist')]));
                const dmp = types.find((type) => type.CFBundleTypeExtensions?.includes('dmp'));
                if (dmp?.LSHandlerRank !== 'Alternate') {
                    throw new Error(`Info.plist does not declare .dmp files as an alternate viewer: ${JSON.stringify(types)}`);
                }
            },
            // Through Launch Services, as Finder's "Open With" does: the dump arrives as an event, not an argument.
            launch: () => {
                run('open', ['-a', bundle, dump]);
                return undefined;
            },
            uninstall: async () => rmSync(applications, { recursive: true, force: true }),
        };
    },
    linux: () => {
        const folder = '/usr/lib/DumpMiner';
        const name = run('dpkg-deb', ['--field', installer, 'Package']).trim();
        return {
            folder,
            host: join(folder, 'host', 'dumpminer'),
            app: '/usr/bin/dumpminer-desktop',
            install: () => run('sudo', ['apt-get', 'install', '--yes', installer], { stdio: 'inherit' }),
            association: () => {
                const entry = readFileSync('/usr/share/applications/DumpMiner.desktop', 'utf8');
                if (!/^MimeType=.*application\/x-core/m.test(entry) || !/^Exec=dumpminer-desktop %F$/m.test(entry)) {
                    throw new Error(`The desktop entry does not open core dumps:\n${entry}`);
                }
            },
            launch: () => spawn('dbus-run-session', ['--', 'xvfb-run', '-a', '/usr/bin/dumpminer-desktop', dump], { detached: true, stdio: 'ignore' }).pid,
            uninstall: async () => {
                run('sudo', ['apt-get', 'remove', '--yes', name], { stdio: 'inherit' });
                if (existsSync(folder)) {
                    throw new Error(`${folder} is still there after uninstalling.`);
                }
            },
        };
    },
};

const system = systems[process.platform]?.();
if (system === undefined) {
    throw new Error(`No smoke test for ${process.platform}.`);
}

step(`Install ${installer}`);
system.install();
if (!existsSync(system.host)) {
    throw new Error(`The installed app has no host at ${system.host}.`);
}

// The licenses travel with the app, next to its host.
for (const file of ['LICENSE.txt', 'NOTICE.txt', 'THIRD-PARTY-NOTICES.txt']) {
    if (!existsSync(join(dirname(dirname(system.host)), file))) {
        throw new Error(`The installed app has no ${file}.`);
    }
}

step('Analyse the dump with the installed dumpminer');
let output;
try {
    output = run(system.host, ['analyze', dump, '--json', '--offline'], { maxBuffer: 64 * 1024 * 1024 });
} catch (error) {
    // Exit code 1: the analysis found a problem, or could not finish every rule. The report is still on its output.
    if (error.status !== 1) {
        throw error;
    }

    output = error.stdout;
}

const report = JSON.parse(output);
console.log(`verdict: ${report.verdict.kind}: ${report.verdict.text} (${report.rules.length} checks, status ${report.status})`);
if (report.rules.length === 0) {
    throw new Error('The installed dumpminer ran no rules.');
}

step('Check the file association');
system.association();

step('Open the dump with the app');
const hosts = dirname(system.host);
const before = new Set(processesFrom(hosts).map((p) => p.pid));
const launcher = system.launch();
const engine = await waitFor('An engine for the dump', 180, () => processesFrom(hosts).find((p) => !before.has(p.pid) && / engine\s*$/.test(p.command)));
console.log(`engine ${engine.pid}: ${engine.command}`);

step('Kill the app; its host and engines must end');
const [app] = processesFrom(system.app);
if (app === undefined) {
    throw new Error('The app is not running.');
}

kill(app.pid);
await waitFor('The end of the host and its engines', 30, () => processesFrom(hosts).length === 0);
if (launcher !== undefined) {
    try {
        process.kill(-launcher, 'SIGKILL');
    } catch {
        // The launcher, such as xvfb-run, ended with the app.
    }
}

step('Uninstall');
await system.uninstall();
console.log('\nThe installed app works.');
