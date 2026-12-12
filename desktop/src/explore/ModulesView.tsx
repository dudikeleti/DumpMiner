import { useEffect, useRef, useState } from 'react';
import { Button, Input, Label, SearchField } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { LoadedModule, ModuleReport } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { bytes, count, plural } from '../report/format';
import { Answered } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask } from './explore-session';

/** Whether a module matches what the user typed, in its file name or its path, ignoring case. */
export const moduleMatches = (module: LoadedModule, text: string): boolean => {
    const wanted = text.trim().toLowerCase();
    return wanted === '' || module.name.toLowerCase().includes(wanted) || (module.path?.toLowerCase().includes(wanted) ?? false);
};

/** The modules loaded in the dumped process: .NET assemblies and native libraries. */
export function ModulesView({ module }: { module: string | null }) {
    const explorer = useExplorer();
    const query = ask.modules();
    const answer = useAnswer(explorer?.session ?? null, query);
    return (
        <div className="explore modules-view">
            <section aria-labelledby="modules">
                <h2 id="modules" tabIndex={-1}>
                    Modules
                </h2>
                <Answered answer={answer} query={query} doing="Reading the modules">
                    {(report) => <Modules report={report} focus={module} dumpPath={explorer?.dumpPath ?? ''} />}
                </Answered>
            </section>
        </div>
    );
}

/** A path for a command line: in double quotes when it has a space. */
const quoted = (path: string): string => (/\s/.test(path) ? `"${path}"` : path);

/** The folder of a path, Windows' or another system's. */
const folderOf = (path: string): string => path.slice(0, Math.max(path.lastIndexOf('/'), path.lastIndexOf('\\')));

/** The program's own module, named by the dump's entry assembly, and the folder it was loaded from. */
function program(report: ModuleReport): { module: LoadedModule | undefined; folder: string | null } {
    const entry = report.dump.entryAssembly?.toLowerCase();
    const module = entry === undefined ? undefined : report.modules.find((m) => m.inRuntimeList && m.name.toLowerCase().replace(/\.(dll|exe)$/, '') === entry);
    return { module, folder: module?.path == null ? null : folderOf(module.path) };
}

/** How many modules a sentence names before it counts them instead. */
const BESIDE_NAMED = 3;

/** The modules in the program's folder, which ship with it: its own code, or packages it uses. */
function Beside({ modules }: { modules: readonly LoadedModule[] }) {
    if (modules.length === 0) {
        return null;
    }

    const names =
        modules.length > BESIDE_NAMED ? (
            plural(modules.length, 'other module')
        ) : (
            <>
                {modules.map((m, i) => (
                    <span key={m.imageBase}>
                        {i > 0 && (i === modules.length - 1 ? ' and ' : ', ')}
                        <span className="mono">{m.name}</span>
                    </span>
                ))}
            </>
        );
    return (
        <>
            {names} {modules.length === 1 ? 'ships' : 'ship'} with it, in the same folder: your own code or {modules.length === 1 ? 'a package' : 'packages'}{' '}
            your program uses.{' '}
        </>
    );
}

function Modules({ report, focus, dumpPath }: { report: ModuleReport; focus: string | null; dumpPath: string }) {
    const expert = useExpert();
    const [filter, setFilter] = useKept('modules.filter', '');
    const focused = useRef<HTMLTableRowElement>(null);
    useEffect(() => {
        focused.current?.scrollIntoView({ block: 'center' });
        focused.current?.focus();
    }, [focus]);

    const managed = report.modules.filter((m) => m.inRuntimeList).length;
    const native = report.modules.length - managed;
    const own = program(report);
    const besideIt = own.folder === null ? [] : report.modules.filter((m) => m !== own.module && m.path !== null && folderOf(m.path) === own.folder);
    const kind = (m: LoadedModule): string =>
        m === own.module
            ? 'your program'
            : `${m.inRuntimeList ? '.NET assembly' : 'native DLL'}${own.folder !== null && m.path !== null && folderOf(m.path) === own.folder ? ", in your program's folder" : ''}`;
    const shown = report.modules.filter((m) => m.name === focus || moduleMatches(m, filter));
    return (
        <>
            <p>
                {plural(report.modules.length, 'module')} loaded: {plural(managed, '.NET assembly', '.NET assemblies')}
                {native > 0 && ` and ${plural(native, 'native DLL')}`}.{' '}
                {own.module !== undefined && (
                    <>
                        Your program is <span className="mono">{own.module.name}</span>. <Beside modules={besideIt} />
                    </>
                )}
                <span className="small mute">
                    The list holds .NET assemblies, and on Windows native DLLs too. The native libraries of Linux and macOS, .so and .dylib files, are not in
                    it.
                </span>
            </p>
            {report.modulesWithoutImage.length > 0 && (
                <p className="small">
                    The runtime also lists {plural(report.modulesWithoutImage.length, 'module')} that {report.modulesWithoutImage.length === 1 ? 'has' : 'have'}{' '}
                    no file image in memory, such as code made at run time with System.Reflection.Emit, so{' '}
                    {report.modulesWithoutImage.length === 1 ? 'it' : 'they'} cannot be saved to a file:{' '}
                    <span className="mono">{report.modulesWithoutImage.join(', ')}</span>.
                </p>
            )}
            <ExtractCommand command={`dumpminer modules ${quoted(dumpPath)} --extract <folder>`} />
            <SearchField className="filter" value={filter} onChange={setFilter}>
                <Label>Find modules by name or path</Label>
                <Input />
            </SearchField>
            {filter.trim() !== '' && (
                <p className="small mute" role="status">
                    {shown.length === 0 ? 'No module matches.' : `${plural(shown.length, 'module')} of ${count(report.modules.length)}.`}
                </p>
            )}
            {shown.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table modules">
                        <thead>
                            <tr>
                                <th scope="col">Module</th>
                                <th scope="col">Kind</th>
                                <th scope="col" className="num">
                                    Size
                                </th>
                                <th scope="col">Loaded at</th>
                            </tr>
                        </thead>
                        <tbody>
                            {shown.map((m) => (
                                <tr
                                    key={m.imageBase}
                                    ref={m.name === focus ? focused : undefined}
                                    tabIndex={m.name === focus ? -1 : undefined}
                                    className={m.name === focus ? 'focused' : undefined}
                                >
                                    <th scope="row">
                                        <span className="mono">{m.name}</span>
                                        <span className="small mute mono module-path">{m.path ?? 'no path: loaded from bytes'}</span>
                                    </th>
                                    <td>
                                        {kind(m)}
                                        {expert && !m.inLoaderList && <span className="small mute"> · not in the loader's list</span>}
                                    </td>
                                    <td className="num">{bytes(m.sizeBytes)}</td>
                                    <td className="mono small">{m.imageBase}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {expert && <Sos commands={['lm']} />}
        </>
    );
}

/** The command-line tool's command that saves the modules' files, ready to paste into a terminal. */
function ExtractCommand({ command }: { command: string }) {
    const [copied, setCopied] = useState<boolean | null>(null);
    return (
        <p className="small extract">
            To save the modules' files from the dump, to read their code in a decompiler, run the command-line tool in a terminal, with a new or empty folder
            for <code>&lt;folder&gt;</code>: <code>{command}</code>{' '}
            <Button
                className="react-aria-Button quiet"
                onPress={() => {
                    navigator.clipboard.writeText(command).then(
                        () => setCopied(true),
                        () => setCopied(false),
                    );
                }}
            >
                Copy the command
            </Button>{' '}
            <span role="status">{copied === true ? 'Copied.' : copied === false ? 'Could not copy: select the command and copy it.' : ''}</span>
        </p>
    );
}
