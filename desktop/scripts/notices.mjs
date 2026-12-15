// Writes the third-party notices of the installers: every component they ship, its license, and the license texts.
// The lists come from what the build used, not from a hand-kept file:
//
// - the host: the NuGet packages and the .NET runtime pack in the published dumpminer.deps.json, with the license and
//   copyright of each package's .nuspec and the license files the packages carry;
// - the shell: the Rust crates linked into it for this machine's target (`cargo metadata`; build scripts and procedural
//   macros run only at build time and are not shipped), with the license files in each crate;
// - the page: the npm packages and fonts Vite bundled (dist/.vite/licenses.json, see vite.config.ts).
//
// With --host-only, the notices of the host alone, for the command-line tool's release archives and .NET tool packages,
// which ship the published host without the app; that needs neither Rust nor the built page.
//
//   node scripts/notices.mjs [--host-only] <published host folder> <output file>
import { execFileSync } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';

const desktop = dirname(dirname(fileURLToPath(import.meta.url)));
const repository = dirname(desktop);
const { values, positionals } = parseArgs({ allowPositionals: true, options: { 'host-only': { type: 'boolean', default: false } } });
const hostOnly = values['host-only'];
const [hostFolder, output] = positionals;
if (hostFolder === undefined || output === undefined) {
    throw new Error('Usage: node scripts/notices.mjs [--host-only] <published host folder> <output file>');
}

const licenseFile = /^(licen[cs]e|copying|notice|copyright)/i;
const read = (path) =>
    readFileSync(path, 'utf8')
        .replace(/^\uFEFF/, '')
        .replace(/\r\n/g, '\n')
        .trim();
const filesIn = (folder) => (existsSync(folder) ? readdirSync(folder).filter((file) => licenseFile.test(file)) : []).sort();

// Texts for components that name a license but carry no file of it. Apache 2.0 is DumpMiner's own license.
const standardText = (license, holders, source) => {
    const mit = `Copyright (c) ${holders}\n\nPermission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:\n\nThe above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.\n\nTHE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.`;
    const bsd3 = `Copyright (c) ${holders}\n\nRedistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:\n\n1. Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.\n\n2. Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.\n\n3. Neither the name of the copyright holder nor the names of its contributors may be used to endorse or promote products derived from this software without specific prior written permission.\n\nTHIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.`;
    // The first license of a choice that has a text here is the one used.
    for (const name of license.split(/\s+OR\s+|\/|\s+AND\s+|[()]/).map((part) => part.trim())) {
        switch (name) {
            case 'MIT':
                return mit;
            case 'BSD-3-Clause':
                return bsd3;
            case 'Apache-2.0':
                return read(join(repository, 'LICENSE'));
            case 'MPL-2.0':
                return `Licensed under the Mozilla Public License 2.0, https://mozilla.org/MPL/2.0/. Its source code is at ${source}.`;
        }
    }

    throw new Error(`No license text for "${license}" (${holders}). Add one to scripts/notices.mjs.`);
};

/** @type {{ section: string, name: string, version: string, license: string, url: string, texts: string[] }[]} */
const components = [];

// The host: NuGet packages and the .NET runtime.
const nuget = process.env.NUGET_PACKAGES ?? join(homedir(), '.nuget', 'packages');
const deps = JSON.parse(readFileSync(join(hostFolder, 'dumpminer.deps.json'), 'utf8'));
for (const [key, library] of Object.entries(deps.libraries)) {
    if (library.type !== 'package' && library.type !== 'runtimepack') {
        continue;
    }

    const [id, version] = key.replace(/^runtimepack\./, '').split('/');
    const folder = join(nuget, id.toLowerCase(), version);
    const nuspec = read(join(folder, `${id.toLowerCase()}.nuspec`));
    const tag = (name) => new RegExp(`<${name}[^>]*>([^<]*)</${name}>`).exec(nuspec)?.[1]?.trim();
    const expression = /<license type="expression">([^<]+)<\/license>/.exec(nuspec)?.[1];
    const file = /<license type="file">([^<]+)<\/license>/.exec(nuspec)?.[1];
    const license = expression ?? (file ? `the license in its ${file}` : (tag('licenseUrl') ?? 'see its license text'));
    const url = /<repository[^>]*url="([^"]+)"/.exec(nuspec)?.[1] ?? tag('projectUrl') ?? '';
    const files = filesIn(folder).map((file) => read(join(folder, file)));
    const copyright = (tag('copyright') ?? tag('authors') ?? id).replace(/^(©|\(c\))\s*/i, '');
    components.push({
        section: 'host',
        name: library.type === 'runtimepack' ? `.NET runtime (${id})` : id,
        version,
        license,
        url,
        texts: files.length > 0 ? files : [standardText(license, copyright, url)],
    });
}

if (!hostOnly) {
    addAppComponents();
}

/** The app's own components: the shell's Rust crates and the page's npm packages and fonts. */
function addAppComponents() {
    // The shell: the Rust crates linked into it.
    const target = /^host: (\S+)$/m.exec(execFileSync('rustc', ['-vV'], { encoding: 'utf8' }))[1];
    const metadata = JSON.parse(
        execFileSync('cargo', ['metadata', '--format-version', '1', '--locked', '--filter-platform', target], {
            cwd: join(desktop, 'src-tauri'),
            encoding: 'utf8',
            maxBuffer: 256 * 1024 * 1024,
        }),
    );
    const packages = new Map(metadata.packages.map((p) => [p.id, p]));
    const nodes = new Map(metadata.resolve.nodes.map((n) => [n.id, n]));
    const linked = new Set();
    const pending = [metadata.resolve.root];
    while (pending.length > 0) {
        for (const dependency of nodes.get(pending.pop()).deps) {
            const crate = packages.get(dependency.pkg);
            const normal = dependency.dep_kinds.some((kind) => kind.kind === null);
            const procMacro = crate.targets.some((t) => t.kind.includes('proc-macro'));
            if (normal && !procMacro && !linked.has(crate.id)) {
                linked.add(crate.id);
                pending.push(crate.id);
            }
        }
    }

    for (const id of linked) {
        const crate = packages.get(id);
        const folder = dirname(crate.manifest_path);
        const files = filesIn(folder).map((file) => read(join(folder, file)));
        if (crate.license_file && files.length === 0) {
            files.push(read(join(folder, crate.license_file)));
        }

        const license = crate.license ?? 'see its license file';
        const holders = crate.authors.length > 0 ? crate.authors.map((a) => a.replace(/\s*<[^>]*>/, '')).join(', ') : `the ${crate.name} authors`;
        const url = crate.repository ?? `https://crates.io/crates/${crate.name}`;
        components.push({
            section: 'shell',
            name: crate.name,
            version: crate.version,
            license,
            url,
            texts: files.length > 0 ? files : [standardText(license, holders, url)],
        });
    }

    // The page: what Vite bundled.
    const bundled = JSON.parse(readFileSync(join(desktop, 'dist', '.vite', 'licenses.json'), 'utf8'));
    for (const p of bundled) {
        components.push({
            section: 'page',
            name: p.name,
            version: p.version,
            license: p.identifier ?? 'see its license text',
            url: `https://www.npmjs.com/package/${p.name}`,
            texts: [p.text?.trim() || standardText(p.identifier, `the ${p.name} authors`, `https://www.npmjs.com/package/${p.name}`)],
        });
    }
}

// One copy of each text, with the components it applies to.
const byText = new Map();
for (const component of components) {
    for (const text of component.texts) {
        const key = text.replace(/\s+/g, ' ');
        if (!byText.has(key)) {
            byText.set(key, { text, users: [] });
        }

        byText.get(key).users.push(`${component.name} ${component.version}`);
    }
}

const sections = {
    host: 'The dumpminer host, its engines and command-line tool (.NET)',
    shell: "The app's window (Rust crates of the Tauri shell)",
    page: "The app's page (JavaScript packages and fonts)",
};
const rule = '='.repeat(100);
const [product, ships] = hostOnly ? ['DumpMiner command-line tool', 'The tool ships the'] : ['DumpMiner desktop app', 'The app ships the'];
const lines = [
    `${product}: third-party notices`,
    '',
    `DumpMiner is licensed under the Apache License 2.0 (LICENSE.txt, NOTICE.txt). ${ships}`,
    'third-party components below under their own licenses. Each license text follows the list, once,',
    'with the components it applies to.',
];
for (const [section, title] of Object.entries(sections).filter(([section]) => !hostOnly || section === 'host')) {
    lines.push('', rule, title, rule, '');
    for (const c of components.filter((c) => c.section === section).sort((a, b) => a.name.localeCompare(b.name))) {
        lines.push(`${c.name} ${c.version} | ${c.license} | ${c.url}`);
    }
}

lines.push('', rule, 'License texts', rule);
for (const { text, users } of byText.values()) {
    lines.push('', `---- ${users.join(', ')}`, '', text);
}

mkdirSync(dirname(output), { recursive: true });
writeFileSync(output, lines.join('\n') + '\n');
console.log(`${output}: ${components.length} components, ${byText.size} license texts.`);
