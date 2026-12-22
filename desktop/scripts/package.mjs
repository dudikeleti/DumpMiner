// Builds the desktop app's installers for this machine's system: publishes a self-contained `dumpminer` (the host, its
// engines and the command-line tool) into src-tauri/host, builds the app with tauri.release.conf.json, which ships that
// folder, and checks each installer against its size budget.
//
//   node scripts/package.mjs [--version <semver>]
//
// The version defaults to the one the .NET build uses (Directory.Build.props). The installers are written to
// src-tauri/target/release/bundle/.
//
// With TAURI_SIGNING_PRIVATE_KEY (and TAURI_SIGNING_PRIVATE_KEY_PASSWORD) set, each installer also gets the signature
// the app's updater checks, and macOS the .app.tar.gz the updater installs. Its public key is the one in
// tauri.release.conf.json, unless DUMPMINER_UPDATER_PUBKEY replaces it, as for a throwaway key that tests signing.
import { execFileSync, execSync } from 'node:child_process';
import { copyFileSync, existsSync, mkdtempSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';

const desktop = dirname(dirname(fileURLToPath(import.meta.url)));
const repository = dirname(desktop);
const cli = join(repository, 'src', 'DumpMiner.Cli');
const host = join(desktop, 'src-tauri', 'host');
const bundles = join(desktop, 'src-tauri', 'target', 'release', 'bundle');

// What each system ships, and the most each installer may weigh: the self-contained .NET runtime is most of it. The
// updater installs the installers marked `updates`; on macOS it installs an archive of the app instead of the .dmg.
const MiB = 1024 * 1024;
const systems = {
    'win32-x64': { runtime: 'win-x64', bundles: { nsis: { extension: '.exe', budget: 45 * MiB, updates: true } } },
    'darwin-arm64': { runtime: 'osx-arm64', bundles: { dmg: { extension: '.dmg', budget: 45 * MiB, updates: false } } },
    'linux-x64': {
        runtime: 'linux-x64',
        bundles: {
            deb: { extension: '.deb', budget: 50 * MiB, updates: true },
            rpm: { extension: '.rpm', budget: 50 * MiB, updates: true },
        },
    },
};

const system = systems[`${process.platform}-${process.arch}`];
if (system === undefined) {
    throw new Error(`The app is not packaged for ${process.platform}-${process.arch}.`);
}

const { values } = parseArgs({ options: { version: { type: 'string' } } });
const run = (file, args, options = {}) => execFileSync(file, args, { stdio: 'inherit', ...options });
const version = values.version ?? execFileSync('dotnet', ['msbuild', cli, '-getProperty:Version'], { encoding: 'utf8' }).trim();
if (!/^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$/.test(version)) {
    throw new Error(`"${version}" is not a version the installers accept (major.minor.patch, optionally -prerelease).`);
}

console.log(`Packaging DumpMiner ${version} for ${system.runtime}.`);
rmSync(host, { recursive: true, force: true });
// The same build as the release archives and the .NET tool packages; the project sets the rest (DumpMiner.Cli.csproj).
run('dotnet', ['publish', cli, '--configuration', 'Release', '--runtime', system.runtime, '--self-contained', '--output', host, `-p:Version=${version}`]);

// The installers carry the notices of everything they ship, so the page is built here, before the app.
execSync('npm run build', { cwd: desktop, stdio: 'inherit' });
run(process.execPath, [join(desktop, 'scripts', 'notices.mjs'), host, join(desktop, 'src-tauri', 'notices', 'THIRD-PARTY-NOTICES.txt')]);

rmSync(bundles, { recursive: true, force: true });
const signing = (process.env.TAURI_SIGNING_PRIVATE_KEY ?? '') !== '';
const overrides = { version };
if (signing) {
    overrides.bundle = { createUpdaterArtifacts: true };
    const pubkey = process.env.DUMPMINER_UPDATER_PUBKEY ?? '';
    if (pubkey !== '') {
        overrides.plugins = { updater: { pubkey } };
    }
}

const overridesConfig = join(mkdtempSync(join(tmpdir(), 'dumpminer-package-')), 'overrides.json');
writeFileSync(overridesConfig, JSON.stringify(overrides));
const tauri = join(desktop, 'node_modules', '@tauri-apps', 'cli', 'tauri.js');
run(
    process.execPath,
    [
        tauri,
        'build',
        '--ci',
        '--bundles',
        // The updater replaces a macOS app with an archive of the .app bundle, which the bundler only makes when asked.
        [...(signing && process.platform === 'darwin' ? ['app'] : []), ...Object.keys(system.bundles)].join(','),
        '--config',
        join('src-tauri', 'tauri.release.conf.json'),
        '--config',
        overridesConfig,
        '--',
        '--locked',
    ],
    { cwd: desktop },
);

// Tauri compresses the .dmg with zlib and has no setting for it. LZMA, which macOS reads since 10.15, makes it a fifth
// smaller. Tauri leaves an ad hoc signed app's .dmg itself unsigned, so writing it again loses no signature.
if (process.platform === 'darwin') {
    const folder = join(bundles, 'dmg');
    for (const file of readdirSync(folder).filter((file) => file.endsWith('.dmg'))) {
        const converted = join(mkdtempSync(join(tmpdir(), 'dumpminer-dmg-')), file);
        run('hdiutil', ['convert', join(folder, file), '-format', 'ULMO', '-o', converted]);
        copyFileSync(converted, join(folder, file));
    }
}

let overBudget = false;
for (const [bundle, { extension, budget, updates }] of Object.entries(system.bundles)) {
    const folder = join(bundles, bundle);
    const files = readdirSync(folder).filter((file) => file.endsWith(extension));
    if (files.length !== 1) {
        throw new Error(`Expected one ${extension} file in ${folder}, found ${files.length}.`);
    }

    if (signing && updates && !existsSync(join(folder, `${files[0]}.sig`))) {
        throw new Error(`${files[0]} has no updater signature.`);
    }

    const size = statSync(join(folder, files[0])).size;
    const within = size <= budget;
    overBudget ||= !within;
    console.log(`${files[0]}: ${(size / MiB).toFixed(1)} MiB of a ${budget / MiB} MiB budget${within ? '' : ': OVER BUDGET'}`);
}

if (signing && process.platform === 'darwin') {
    const archives = readdirSync(join(bundles, 'macos')).filter((file) => file.endsWith('.app.tar.gz'));
    if (archives.length !== 1 || !existsSync(join(bundles, 'macos', `${archives[0]}.sig`))) {
        throw new Error('Expected one signed .app.tar.gz for the updater.');
    }
}

if (overBudget) {
    process.exit(1);
}
