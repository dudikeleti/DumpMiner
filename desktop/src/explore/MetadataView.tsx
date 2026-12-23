import type { ReactNode } from 'react';
import { Input, Label, SearchField } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { AttributeUse, MetadataReport, MetadataType, MetadataTypeEntry } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { count, plural } from '../report/format';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask } from './explore-session';
import { Pager } from './HeapParts';
import { useLastDone, useSettled } from './HeapView';
import { MethodTableLink, PlaceLink } from './links';
import { codePlace, metadataPlace, moduleOf, runtimeTypePlace, typePlace, usagesPlace } from './places';
import { Breakable } from '../report/Breakable';

/**
 * What a module defines and references, read from its metadata, or one type's members: the declarations, tokens and
 * attributes a decompiler shows, joined with what the runtime made of them.
 */
export function MetadataView({ target }: { target: string }) {
    const module = moduleOf(target);
    return (
        <section aria-labelledby="metadata" className="metadata-view">
            <p className="small">
                <PlaceLink to={{ tab: 'modules', module }}>All modules</PlaceLink>
                {target.includes('!') && (
                    <>
                        {' › '}
                        <PlaceLink to={metadataPlace(module)} mono>
                            {module}
                        </PlaceLink>
                    </>
                )}
            </p>
            {target.includes('!') ? <TypeMembers target={target} /> : <ModuleTypes module={module} />}
        </section>
    );
}

function ModuleTypes({ module }: { module: string }) {
    const session = useExplorer()?.session ?? null;
    const [filter, setFilter] = useKept(`metadata.${module}.filter`, '');
    const [skip, setSkip] = useKept(`metadata.${module}.skip`, 0);
    const name = useSettled(filter, 300);
    const query = ask.metadata(module, name, name === filter ? skip : 0);
    const current = useAnswer(session, query);
    const answer = useLastDone(current);
    return (
        <>
            <h2 id="metadata" tabIndex={-1}>
                <span className="mono">{module}</span>: what it defines and references
            </h2>
            <Answered answer={answer} query={query} doing="Reading the module's metadata">
                {(report) => (
                    <ModuleFacts report={report}>
                        <SearchField
                            className="filter"
                            value={filter}
                            onChange={(text) => {
                                setFilter(text);
                                setSkip(0);
                            }}
                        >
                            <Label>Find types by name</Label>
                            <Input />
                        </SearchField>
                        <TypeList report={report} first={query.skip} busy={current.status === 'running'} onTurn={setSkip} />
                    </ModuleFacts>
                )}
            </Answered>
        </>
    );
}

const SOURCE: Readonly<Record<NonNullable<MetadataReport['source']>, string>> = {
    dump: "the dump's memory",
    'local-file': "the module's file on this machine, the same build",
    'symbol-cache': "the module's file in the symbol cache, the same build",
    'symbol-server': "the module's file from a symbol server, the same build",
    'program-folder': "the module's file in the program's folder, the same build",
};

/** Where the metadata was read from and what the reading left out, then the view's own content. */
function ReadFrom({ report }: { report: MetadataReport }) {
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {report.source !== null && <p className="small mute">Read from {SOURCE[report.source]}.</p>}
            {report.notes.length > 0 && (
                <ul className="small notes">
                    {report.notes.map((note) => (
                        <li key={note}>{note}</li>
                    ))}
                </ul>
            )}
            {report.withheldStrings > 0 && (
                <p className="small mute">{plural(report.withheldStrings, 'string')} of the program are withheld, as they can hold its data.</p>
            )}
        </>
    );
}

function ModuleFacts({ report, children }: { report: MetadataReport; children: ReactNode }) {
    const expert = useExpert();
    const { module, references } = report;
    return (
        <>
            <ReadFrom report={report} />
            {module !== null && (
                <dl className="facts">
                    <dt>Assembly</dt>
                    <dd className="mono">{module.assemblyName ?? 'none: the module is part of another assembly'}</dd>
                    {module.version !== null && (
                        <>
                            <dt>Version</dt>
                            <dd className="mono">{module.version}</dd>
                        </>
                    )}
                    {expert && (
                        <>
                            <dt>MVID</dt>
                            <dd className="mono">{module.mvid}</dd>
                            <dt>Loaded at</dt>
                            <dd className="mono">{module.imageBase}</dd>
                        </>
                    )}
                </dl>
            )}
            {module !== null && module.attributes.length > 0 && (
                <details className="metadata-attributes">
                    <summary>{plural(module.attributes.length, 'assembly attribute')}</summary>
                    <Attributes attributes={module.attributes} />
                </details>
            )}
            {references !== null && references.length > 0 && (
                <details className="metadata-references">
                    <summary>
                        References {plural(references.length, 'assembly', 'assemblies')}
                        {references.some((r) => !r.loaded) && `, ${count(references.filter((r) => !r.loaded).length)} of them not loaded by the process`}
                    </summary>
                    <div className="table-wrap">
                        <table className="changes explore-table references">
                            <thead>
                                <tr>
                                    <th scope="col">Assembly</th>
                                    <th scope="col">Version</th>
                                    <th scope="col">Loaded by the process</th>
                                    {expert && <th scope="col">Public key token</th>}
                                </tr>
                            </thead>
                            <tbody>
                                {references.map((r) => (
                                    <tr key={r.token}>
                                        <th scope="row" className="mono">
                                            <Breakable text={r.name} />
                                        </th>
                                        <td className="mono nowrap">{r.version ?? <span className="mute">none</span>}</td>
                                        <td>{r.loaded ? 'yes' : <span className="mute">no</span>}</td>
                                        {expert && <td className="mono">{r.publicKeyToken ?? <span className="mute">none</span>}</td>}
                                    </tr>
                                ))}
                            </tbody>
                        </table>
                    </div>
                </details>
            )}
            {children}
        </>
    );
}

/** How many members of each kind a type defines, in words; empty kinds left out. */
export function memberCounts(entry: MetadataTypeEntry): string {
    const parts = [
        [entry.fields, 'field'],
        [entry.methods, 'method'],
        [entry.properties, 'property', 'properties'],
        [entry.events, 'event'],
        [entry.nestedTypes, 'nested type'],
    ] as const;
    const named = parts.filter(([n]) => n > 0).map(([n, one, many]) => plural(n, one, many));
    return named.length === 0 ? 'no members' : named.join(', ');
}

function TypeList({ report, first, busy, onTurn }: { report: MetadataReport; first: number; busy: boolean; onTurn: (skip: number) => void }) {
    const expert = useExpert();
    const { types, item } = report;
    if (types === null || item === null) {
        return null;
    }

    return (
        <div aria-busy={busy}>
            <p className="small mute" role="status">
                {types.total === 0
                    ? 'No type matches.'
                    : `${plural(types.total, 'type')} in metadata order. A type the runtime never loaded has no method table: no code used it before the dump was written.`}
            </p>
            {types.items.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table metadata-types">
                        <thead>
                            <tr>
                                <th scope="col">Type</th>
                                <th scope="col">Kind</th>
                                <th scope="col">Members</th>
                                <th scope="col">Loaded by the runtime</th>
                            </tr>
                        </thead>
                        <tbody>
                            {types.items.map((t) => (
                                <tr key={t.token}>
                                    <th scope="row">
                                        <PlaceLink to={metadataPlace(`${item.module}!${t.name}`)} mono>
                                            {t.name}
                                        </PlaceLink>
                                        {t.baseType !== null && <span className="small mute mono module-path">: {t.baseType}</span>}
                                    </th>
                                    <td className="nowrap">{t.kind}</td>
                                    <td>{memberCounts(t)}</td>
                                    <td>
                                        {t.methodTable === null ? <span className="mute">no</span> : 'yes'}
                                        {expert && t.methodTable !== null && (
                                            <span className="small">
                                                {' '}
                                                <MethodTableLink methodTable={t.methodTable} />
                                            </span>
                                        )}
                                        {expert && <span className="small mute mono"> · {t.token}</span>}
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {types.total > types.items.length && (
                <Pager
                    first={first}
                    shown={types.items.length}
                    total={types.total}
                    noun="types"
                    hasNext={first + types.items.length < types.total}
                    onTurn={onTurn}
                />
            )}
        </div>
    );
}

function TypeMembers({ target }: { target: string }) {
    const explorer = useExplorer();
    const query = ask.metadata(target);
    const answer = useAnswer(explorer?.session ?? null, query);
    const name = target.slice(target.indexOf('!') + 1);
    return (
        <>
            <h2 id="metadata" tabIndex={-1} className="mono">
                {name}
            </h2>
            <Answered answer={answer} query={query} doing="Reading the type's metadata">
                {(report) => <TypeFacts report={report} />}
            </Answered>
        </>
    );
}

const LAYOUT: Readonly<Record<MetadataType['layout']['kind'], string>> = {
    auto: 'the runtime chooses where each field goes',
    sequential: 'fields in the order declared',
    explicit: 'each field at an offset the type gives',
};

function TypeFacts({ report }: { report: MetadataReport }) {
    const expert = useExpert();
    const { type, item } = report;
    if (type === null || item === null) {
        return <ReadFrom report={report} />;
    }

    const module = item.module;
    // A static class has no objects, and the heap view names a generic type by its instantiations.
    const hasObjects = !type.name.includes('`') && !/\bstatic class\b/.test(type.declaration);
    const layout =
        type.layout.packing > 0 || type.layout.size > 0
            ? `${LAYOUT[type.layout.kind]}${type.layout.packing > 0 ? `, packed to ${plural(type.layout.packing, 'byte')}` : ''}${type.layout.size > 0 ? `, ${plural(type.layout.size, 'byte')} in all` : ''}`
            : LAYOUT[type.layout.kind];
    return (
        <>
            <ReadFrom report={report} />
            <pre className="code declaration">{type.declaration}</pre>
            {type.attributes.length > 0 && <Attributes attributes={type.attributes} />}
            <dl className="facts">
                {type.baseType !== null && (
                    <>
                        <dt>Base type</dt>
                        <dd className="mono">{type.baseType}</dd>
                    </>
                )}
                {type.interfaces.length > 0 && (
                    <>
                        <dt>Interfaces</dt>
                        <dd className="mono">{type.interfaces.join(', ')}</dd>
                    </>
                )}
                <dt>Layout</dt>
                <dd>{layout}</dd>
                <dt>Loaded by the runtime</dt>
                <dd>
                    {type.methodTable === null ? (
                        'no: no code used it before the dump was written, so it has no objects or compiled methods'
                    ) : (
                        <>
                            yes
                            {expert && (
                                <>
                                    , method table <MethodTableLink methodTable={type.methodTable} />
                                </>
                            )}
                            {' · '}
                            <PlaceLink to={runtimeTypePlace(type.methodTable)}>What the runtime keeps of it</PlaceLink>
                            {hasObjects && (
                                <>
                                    {' · '}
                                    <PlaceLink to={typePlace(type.name)}>Its live objects</PlaceLink>
                                </>
                            )}
                        </>
                    )}
                </dd>
                <dt>Source</dt>
                <dd>
                    <PlaceLink to={codePlace(`${module}!${type.name}`)}>Its C#</PlaceLink>
                </dd>
                {expert && (
                    <>
                        <dt>Token</dt>
                        <dd className="mono">{type.token}</dd>
                    </>
                )}
            </dl>
            <Members title="Fields" id="metadata-fields" count={type.members.fields.length}>
                <p className="small mute">A field opens the code that sets and uses it; a constant has none.</p>
                <ul className="members">
                    {type.members.fields.map((f) => (
                        <li key={f.token}>
                            <Attributes attributes={f.attributes} />
                            {f.constant === null ? (
                                <PlaceLink to={usagesPlace(`${module}!${f.token}`)} mono>
                                    {f.declaration}
                                </PlaceLink>
                            ) : (
                                <code>{f.declaration}</code>
                            )}
                            {f.constant !== null && <span className="small mute"> = {f.constant}</span>}
                            {f.offset !== null && <span className="small mute"> at offset {f.offset}</span>}
                            {expert && <span className="small mute mono"> · {f.token}</span>}
                        </li>
                    ))}
                </ul>
            </Members>
            <Members title="Methods" id="metadata-methods" count={type.members.methods.length}>
                <p className="small mute">A compiled method opens with its IL and native code; any other method opens with its C#.</p>
                <ul className="members">
                    {type.members.methods.map((m) => (
                        <li key={m.token}>
                            <Attributes attributes={m.attributes} />
                            <PlaceLink to={codePlace(methodCodeTarget(module, m))} mono>
                                {m.declaration}
                            </PlaceLink>
                            <span className="small mute">
                                {' '}
                                · {m.compiled === null ? 'the type was never loaded' : m.compiled ? 'compiled' : 'not compiled'}
                                {expert && m.methodDesc !== null && <span className="mono"> · MethodDesc {m.methodDesc}</span>}
                                {expert && <span className="mono"> · {m.token}</span>}
                                {expert && m.rva !== null && <span className="mono"> · RVA {m.rva}</span>}
                            </span>
                        </li>
                    ))}
                </ul>
            </Members>
            <Members title="Properties" id="metadata-properties" count={type.members.properties.length}>
                <ul className="members">
                    {type.members.properties.map((p) => (
                        <li key={p.token}>
                            <Attributes attributes={p.attributes} />
                            <code>{p.declaration}</code>
                            {expert && <span className="small mute mono"> · {p.token}</span>}
                        </li>
                    ))}
                </ul>
            </Members>
            <Members title="Events" id="metadata-events" count={type.members.events.length}>
                <ul className="members">
                    {type.members.events.map((e) => (
                        <li key={e.token}>
                            <Attributes attributes={e.attributes} />
                            <code>{e.declaration}</code>
                            {expert && <span className="small mute mono"> · {e.token}</span>}
                        </li>
                    ))}
                </ul>
            </Members>
            <Members title="Nested types" id="metadata-nested" count={type.members.nestedTypes.length}>
                <ul className="members">
                    {type.members.nestedTypes.map((n) => (
                        <li key={n.token}>
                            <PlaceLink to={metadataPlace(`${module}!${n.name}`)} mono>
                                {n.name}
                            </PlaceLink>
                        </li>
                    ))}
                </ul>
            </Members>
            {expert && type.methodTable !== null && <Sos commands={[`dumpmt -md ${type.methodTable}`]} />}
        </>
    );
}

/**
 * Where a method of the type view opens in the code view: by its descriptor when it has native code, so that its IL
 * and native code show; otherwise by its token, which gives its C#.
 */
export const methodCodeTarget = (module: string, method: MetadataType['members']['methods'][number]): string =>
    method.methodDesc !== null && method.compiled === true ? method.methodDesc : `${module}!${method.token}`;

function Members({ title, id, count: total, children }: { title: string; id: string; count: number; children: ReactNode }) {
    if (total === 0) {
        return null;
    }

    return (
        <section aria-labelledby={id}>
            <h3 id={id}>
                {title} <span className="small mute">({count(total)})</span>
            </h3>
            {children}
        </section>
    );
}

/** Attributes as C# writes them, one per line, above what they apply to. */
function Attributes({ attributes }: { attributes: readonly AttributeUse[] }) {
    if (attributes.length === 0) {
        return null;
    }

    return (
        <span className="attributes mono small">
            {attributes.map((a, i) => (
                <span key={`${a.type}-${String(i)}`} className="attribute">
                    [{a.type}
                    {a.arguments === '' ? '' : `(${a.arguments})`}]
                </span>
            ))}
        </span>
    );
}
