// Updates an installed app as a person would: builds two versions of the .deb, signed with a throwaway key, installs
// the first, and serves the second with its latest.json on this machine. Then, through WebDriver, it presses "Check
// for updates" and "Install and restart" in the installed app, and checks that the second version is installed and
// running, with its host.
//
//   node scripts/smoke-update.mjs
//
// Run it after scripts/package.mjs, whose host and notices the two builds ship; the installers that script built stay
// as they are. It needs Linux, sudo, xvfb-run, dbus-run-session, WebKitWebDriver (webkit2gtk-driver) and tauri-driver,
// and it changes the machine: run it on a CI runner or a test machine.
import { execFileSync, spawn } from 'node:child_process';
import { copyFileSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { basename, dirname, join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';

const desktop = dirname(dirname(fileURLToPath(import.meta.url)));
const debs = join(desktop, 'src-tauri', 'target', 'release', 'bundle', 'deb');
const work = mkdtempSync(join(tmpdir(), 'dumpminer-update-'));
const run = (file, args, options = {}) => execFileSync(file, args, { encoding: 'utf8', cwd: desktop, ...options });
const step = (text) => console.log(`\n== ${text}`);
const [first, second] = ['0.0.1', '0.0.2'];
// The version dpkg has finished installing: while it unpacks or configures, the status is not "install ok installed".
const installed = () => {
    try {
        const [status, version] = run('dpkg-query', ['--show', '--showformat=${Status}\t${Version}', 'dump-miner']).split('\t');
        return status === 'install ok installed' ? version : null;
    } catch {
        return null;
    }
};
/** The running app shells, each with whether a host runs under it. */
const apps = () => {
    const processes = run('ps', ['-axo', 'pid=,ppid=,command='])
        .split('\n')
        .map((line) => /^\s*(\d+)\s+(\d+)\s+(.*)$/.exec(line))
        .filter((match) => match !== null)
        .map(([, pid, parent, command]) => ({ pid, parent, command }));
    return processes
        .filter(({ command }) => /^\/usr\/bin\/dumpminer-desktop\s*$/.test(command))
        .map(({ pid }) => ({ pid, host: processes.some((p) => p.parent === pid && / host(\s|$)/.test(p.command)) }));
};

step('Build two versions with a throwaway key');
const key = join(work, 'updater.key');
run(process.execPath, [join('node_modules', '@tauri-apps', 'cli', 'tauri.js'), 'signer', 'generate', '--ci', '--password', '', '--write-keys', key]);
const server = createServer((request, response) => {
    try {
        const body = readFileSync(join(work, 'serve', basename(decodeURIComponent(request.url ?? ''))));
        response.writeHead(200).end(body);
    } catch {
        response.writeHead(404).end();
    }
});
await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
const origin = `http://127.0.0.1:${server.address().port}`;
const build = (version) => {
    const overrides = join(work, `${version}.json`);
    writeFileSync(
        overrides,
        JSON.stringify({
            version,
            bundle: { createUpdaterArtifacts: true },
            plugins: {
                updater: {
                    pubkey: readFileSync(`${key}.pub`, 'utf8').trim(),
                    endpoints: [`${origin}/latest.json`],
                    dangerousInsecureTransportProtocol: true,
                },
            },
        }),
    );
    const tauri = join('node_modules', '@tauri-apps', 'cli', 'tauri.js');
    const config = join('src-tauri', 'tauri.release.conf.json');
    run(process.execPath, [tauri, 'build', '--ci', '--bundles', 'deb', '--config', config, '--config', overrides, '--', '--locked'], {
        stdio: 'inherit',
        env: { ...process.env, TAURI_SIGNING_PRIVATE_KEY: key, TAURI_SIGNING_PRIVATE_KEY_PASSWORD: '' },
    });
    const file = readdirSync(debs).find((name) => name.endsWith(`_${version}_amd64.deb`));
    if (file === undefined) {
        throw new Error(`No .deb for ${version} in ${debs}.`);
    }

    const folder = join(work, version);
    mkdirSync(folder);
    for (const name of [file, `${file}.sig`]) {
        copyFileSync(join(debs, name), join(folder, name));
        rmSync(join(debs, name));
    }
    return { folder, file };
};
const older = build(first);
const newer = build(second);
run(process.execPath, [
    join('scripts', 'latest-json.mjs'),
    newer.folder,
    '--version',
    second,
    '--url',
    origin,
    '--out',
    join(newer.folder, 'latest.json'),
    '--pubkey',
    readFileSync(`${key}.pub`, 'utf8').trim(),
    '--require',
    'linux-x86_64-deb',
]);
mkdirSync(join(work, 'serve'));
for (const name of readdirSync(newer.folder)) {
    copyFileSync(join(newer.folder, name), join(work, 'serve', name));
}

step(`Install ${older.file}`);
run('sudo', ['apt-get', 'install', '--yes', join(older.folder, older.file)], { stdio: 'inherit' });

step('Update the app from its window');
// The app reaches this machine's server directly, not through a proxy the runner may set.
const env = Object.fromEntries(Object.entries(process.env).filter(([name]) => !/_proxy$/i.test(name)));
const driver = spawn('dbus-run-session', ['--', 'xvfb-run', '-a', 'tauri-driver', '--native-driver', '/usr/bin/WebKitWebDriver'], {
    detached: true,
    stdio: 'inherit',
    env,
});
try {
    await update();
} finally {
    try {
        run('pkill', ['--full', '/usr/bin/dumpminer-desktop']);
    } catch {
        // The app did not run.
    }
    process.kill(-driver.pid, 'SIGKILL');
    server.close();
}

step('Uninstall');
run('sudo', ['apt-get', 'remove', '--yes', 'dump-miner'], { stdio: 'inherit' });
console.log('\nThe installed app updated itself.');

async function update() {
    const webDriver = 'http://127.0.0.1:4444';
    const call = async (method, path, body) => {
        const response = await fetch(`${webDriver}${path}`, {
            method,
            headers: { 'content-type': 'application/json' },
            body: body === undefined ? undefined : JSON.stringify(body),
        });
        const { value } = await response.json();
        if (!response.ok) {
            throw new Error(`${method} ${path}: ${JSON.stringify(value).slice(0, 300)}`);
        }
        return value;
    };
    const until = async (what, seconds, check) => {
        const deadline = Date.now() + seconds * 1000;
        for (;;) {
            try {
                const result = await check();
                if (result) {
                    return result;
                }
            } catch (error) {
                if (Date.now() > deadline) {
                    throw error;
                }
            }
            if (Date.now() > deadline) {
                throw new Error(`${what} did not happen within ${seconds} s.`);
            }
            await sleep(500);
        }
    };

    const { sessionId } = await until('A WebDriver session', 60, () =>
        call('POST', '/session', { capabilities: { alwaysMatch: { 'tauri:options': { application: '/usr/bin/dumpminer-desktop' } } } }),
    );
    const find = async (xpath) => Object.values(await call('POST', `/session/${sessionId}/element`, { using: 'xpath', value: xpath }))[0];
    const press = async (label) => call('POST', `/session/${sessionId}/element/${await find(`//button[normalize-space()='${label}']`)}/click`, {});
    const status = async () => call('GET', `/session/${sessionId}/element/${await find("//*[contains(@class,'update')]/*[@role='status']")}/text`);

    await until('The update button', 60, () => find("//button[normalize-space()='Check for updates']"));
    await press('Check for updates');
    const offer = await until(`An offer of ${second}`, 60, async () => {
        const text = await status();
        return text.includes(`DumpMiner ${second} is available.`) && text;
    });
    console.log(offer);
    const [old] = apps();
    if (old === undefined) {
        throw new Error('The app WebDriver started is not running.');
    }

    await press('Install and restart');
    await until(`${second} installed`, 180, () => installed() === second);
    console.log(`dpkg: dump-miner ${installed()}`);

    // The old app ends, and the new version starts in its place with its host.
    const app = await until('The new version running with its host', 60, () => {
        const running = apps();
        return !running.some(({ pid }) => pid === old.pid) && running.find(({ host }) => host);
    });
    console.log(`app ${old.pid} ended; app ${app.pid} runs with its host`);
}
