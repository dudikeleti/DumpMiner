import { useEffect, useRef } from 'react';
import { Input, Label, SearchField } from 'react-aria-components';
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

function Modules({ report, focus, dumpPath }: { report: ModuleReport; focus: string | null; dumpPath: string }) {
    const expert = useExpert();
    const [filter, setFilter] = useKept('modules.filter', '');
    const focused = useRef<HTMLTableRowElement>(null);
    useEffect(() => {
        focused.current?.scrollIntoView({ block: 'center' });
        focused.current?.focus();
    }, [focus]);

    const managed = report.modules.filter((m) => m.inRuntimeList).length;
    const shown = report.modules.filter((m) => m.name === focus || moduleMatches(m, filter));
    return (
        <>
            <p>
                {plural(report.modules.length, 'module')} loaded: {plural(managed, '.NET assembly', '.NET assemblies')} and{' '}
                {plural(report.modules.length - managed, 'native module')}.
            </p>
            {report.modulesWithoutImage.length > 0 && (
                <p className="small">
                    The runtime also lists {plural(report.modulesWithoutImage.length, 'module')} that {report.modulesWithoutImage.length === 1 ? 'has' : 'have'}{' '}
                    no file image in memory, such as code made at run time with System.Reflection.Emit, so{' '}
                    {report.modulesWithoutImage.length === 1 ? 'it' : 'they'} cannot be saved to a file:{' '}
                    <span className="mono">{report.modulesWithoutImage.join(', ')}</span>.
                </p>
            )}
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
                                        {m.inRuntimeList ? '.NET assembly' : 'native'}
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
            <p className="small mute">
                To save the modules' files from the dump, run the command-line tool: <code>dumpminer modules {quoted(dumpPath)} --extract &lt;folder&gt;</code>
            </p>
            {expert && <Sos commands={['lm']} />}
        </>
    );
}
