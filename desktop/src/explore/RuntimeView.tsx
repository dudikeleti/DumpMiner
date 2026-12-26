import { useExpert } from '../app/expert';
import type { RuntimeReport } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { bytes, count, hex, plural } from '../report/format';
import { Answered } from './Answered';
import { useAnswer, useExplorer } from './context';
import { ask } from './explore-session';
import { useSize } from './HeapParts';
import { MethodTableLink, ObjectLink, PlaceLink } from './links';
import { MethodTableMemory } from './MethodTableView';
import { structWords } from './ObjectView';
import { codePlace, runtimeTypePlace, threadPlace, typePlace } from './places';
import { StructPlacements } from './StructLayoutView';
import { Breakable, Words } from '../report/Breakable';

type RuntimeType = NonNullable<RuntimeReport['type']>;
type Domain = NonNullable<RuntimeReport['domains']>[number];
type LoaderHeap = Domain['heaps'][number];
type Slot = NonNullable<RuntimeType['slots']>[number];
type StaticField = RuntimeType['statics'][number];
type StaticValue = StaticField['values'][number];

/** What each kind of runtime heap holds, in words. */
export const HEAP_KINDS: Record<LoaderHeap['kind'], string> = {
    'low-frequency': 'Low-frequency heap: data the runtime reads rarely once a type is loaded, such as EEClasses and field descriptors',
    'high-frequency': 'High-frequency heap: data the runtime reads often, such as method tables and their slots',
    stub: 'Stub heap: stubs the runtime generates',
    executable: 'Executable heap: executable stubs, such as those of delegates',
    'fixup-precode': "Fixup precode heap: the stubs a method's calls go through until it is compiled",
    'stub-precode': 'Stub precode heap: stubs that call a method through its descriptor',
    'indirection-cell': 'Indirection cells: the cells interface calls go through (virtual stub dispatch)',
    lookup: "Lookup stubs: stubs of an interface call's first calls (virtual stub dispatch)",
    resolve: 'Resolve stubs: stubs of interface calls made on objects of more than one type (virtual stub dispatch)',
    dispatch: 'Dispatch stubs: stubs of interface calls made on objects of one type (virtual stub dispatch)',
    'cache-entry': 'Cache entries: the cache of resolved interface calls (virtual stub dispatch)',
    vtable: 'Virtual call stubs (virtual stub dispatch)',
    code: "Code heap: the JIT compiler's code",
    'dynamic-code': "Dynamic code heap: the JIT compiler's code of dynamic methods",
    thunk: "Thunk heap: a module's thunks",
    other: 'A heap the runtime names no kind for',
};

const SLOT_CODE: Record<Slot['code'], string> = {
    none: 'not compiled yet',
    jit: 'compiled by the JIT compiler',
    'ready-to-run': 'precompiled (ReadyToRun)',
    runtime: 'implemented in the runtime itself',
    interpreter: 'run by the interpreter',
};

/**
 * The runtime's application domains with the loader heaps each keeps, and the JIT compiler's heaps of code: open in the
 * expert view, folded in the plain one, where only someone chasing the runtime's own memory needs them.
 */
export function Domains() {
    const session = useExplorer()?.session ?? null;
    const query = ask.runtime();
    const answer = useAnswer(session, query);
    const expert = useExpert();
    const heaps = (
        <Answered answer={answer} query={query} doing="Reading the domains and their loader heaps">
            {(report) => (
                <>
                    {(report.domains ?? []).map((domain) => (
                        <DomainPart key={`${domain.kind}-${domain.address}`} domain={domain} />
                    ))}
                    {(report.codeManagers ?? []).map((manager) => (
                        <div key={manager.address}>
                            <h3>The JIT compiler&apos;s code{expert && <span className="small mute mono"> · code manager {manager.address}</span>}</h3>
                            <Heaps heaps={manager.heaps} />
                        </div>
                    ))}
                    {expert && <Sos commands={['dumpdomain', 'eeheap -loader']} />}
                </>
            )}
        </Answered>
    );
    return (
        <section aria-labelledby="domains">
            <h2 id="domains" tabIndex={-1}>
                Application domains and loader heaps
            </h2>
            <p className="small">
                The runtime keeps what it made of the code it loaded, such as method tables, EEClasses and stubs, in loader heaps that belong to an application
                domain; .NET has one application domain, .NET Framework can have several. It reserves each heap&apos;s span and commits it as the heap fills, so
                the dump holds the part from its start that was used.
            </p>
            {expert ? (
                heaps
            ) : (
                <details>
                    <summary>Show the domains and their loader heaps</summary>
                    {heaps}
                </details>
            )}
        </section>
    );
}

function domainName(domain: Domain): string {
    switch (domain.kind) {
        case 'system':
            return 'The system domain';
        case 'shared':
            return 'The shared domain';
        default:
            return `Application domain ${String(domain.id)}${domain.name === null ? '' : ` (${domain.name})`}`;
    }
}

function DomainPart({ domain }: { domain: Domain }) {
    const expert = useExpert();
    return (
        <div>
            <h3>
                {domainName(domain)}: {plural(domain.modules, 'module')}
                {expert && (
                    <span className="small mute mono">
                        {' '}
                        · {domain.address}
                        {domain.loaderAllocator !== null && `, loader allocator ${domain.loaderAllocator}`}
                    </span>
                )}
            </h3>
            {domain.sharesHeaps ? (
                <p className="small mute">It has no loader heap of its own: it uses those of the domain above.</p>
            ) : (
                <Heaps heaps={domain.heaps} />
            )}
        </div>
    );
}

function Heaps({ heaps }: { heaps: readonly LoaderHeap[] }) {
    const size = useSize();
    const expert = useExpert();
    if (heaps.length === 0) {
        return <p className="small mute">No heap.</p>;
    }

    const kinds = [...new Set(heaps.map((h) => h.kind))];
    const sum = (list: readonly LoaderHeap[], of: (h: LoaderHeap) => number): number => list.reduce((total, h) => total + of(h), 0);
    return (
        <div className="table-wrap">
            <table className="changes explore-table">
                <thead>
                    <tr>
                        <th scope="col">Kind</th>
                        <th scope="col">Heaps</th>
                        {/* SOS's eeheap -loader calls what the dump holds the heaps' Size, so the span they reserve is named apart. */}
                        <th scope="col">Reserved</th>
                        <th scope="col">
                            In the dump
                            {expert && (
                                <span className="small mute">
                                    {' '}
                                    (<span className="nowrap">eeheap -loader&apos;s</span> Size)
                                </span>
                            )}
                        </th>
                    </tr>
                </thead>
                <tbody>
                    {kinds.map((kind) => {
                        const ofKind = heaps.filter((h) => h.kind === kind);
                        return (
                            <tr key={kind}>
                                <th scope="row">
                                    <Words text={HEAP_KINDS[kind]} />
                                </th>
                                <td>{count(ofKind.length)}</td>
                                <td className="nowrap">{size(sum(ofKind, (h) => h.size))}</td>
                                <td className="nowrap">{size(sum(ofKind, (h) => h.inDumpBytes))}</td>
                            </tr>
                        );
                    })}
                </tbody>
                <tfoot>
                    <tr>
                        <th scope="row">All of them</th>
                        <td>{count(heaps.length)}</td>
                        <td className="nowrap">{size(sum(heaps, (h) => h.size))}</td>
                        <td className="nowrap">{size(sum(heaps, (h) => h.inDumpBytes))}</td>
                    </tr>
                </tfoot>
            </table>
        </div>
    );
}

/** What the runtime keeps of one type, by its method table, as SOS's dumpmt -md and dumpclass print it. */
export function RuntimeTypeView({ methodTable }: { methodTable: string }) {
    const session = useExplorer()?.session ?? null;
    const query = ask.runtime(methodTable);
    const answer = useAnswer(session, query);
    return (
        <section aria-labelledby="runtime-type">
            <p className="small">
                <PlaceLink to={{ tab: 'modules', module: null }}>All modules</PlaceLink>
            </p>
            <Answered answer={answer} query={query} doing="Reading the method table">
                {(report) =>
                    report.type === null ? (
                        <>
                            <h2 id="runtime-type" tabIndex={-1}>
                                The method table <span className="mono">{methodTable}</span>
                            </h2>
                            <p className="mute">Not read: the dump&apos;s runtime could not be opened.</p>
                        </>
                    ) : (
                        <TypePart type={report.type} notes={report.notes} pointerSize={pointerSizeOf(report)} />
                    )
                }
            </Answered>
        </section>
    );
}

/** Bytes in a pointer of the dumped process: from the method table's layout, or from the processor's architecture. */
const pointerSizeOf = (report: RuntimeReport): number => report.type?.layout?.pointerSize ?? (/^(x86|arm)$/i.test(report.dump.architecture) ? 4 : 8);

function TypePart({ type, notes, pointerSize }: { type: RuntimeType; notes: readonly string[]; pointerSize: number }) {
    const expert = useExpert();
    return (
        <>
            {/* Expert reaches this view from a method table's address, as dumpmt: the heading names what it opened. */}
            <h2 id="runtime-type" tabIndex={-1}>
                {expert ? 'Method table of ' : 'What the runtime keeps of '}
                <span className="mono">{type.name}</span>
            </h2>
            <p className="small">
                The runtime describes each type it loaded in a method table: its size, its methods&apos; slots, the interfaces it implements and where its
                static fields are. <PlaceLink to={typePlace(type.name)}>Its live objects</PlaceLink>
            </p>
            {notes.map((note) => (
                <p key={note} className="small mute">
                    {note}
                </p>
            ))}
            <dl className="facts">
                <dt>Method table</dt>
                <dd className="mono">{type.methodTable}</dd>
                <dt>EEClass</dt>
                <dd>
                    {type.eeClass !== null ? (
                        <span className="mono">{type.eeClass}</span>
                    ) : type.canonicalMethodTable !== null ? (
                        <>
                            not given from .NET 9; its data is shared with the canonical method table{' '}
                            <PlaceLink to={runtimeTypePlace(type.canonicalMethodTable)} mono>
                                {type.canonicalMethodTable}
                            </PlaceLink>
                        </>
                    ) : (
                        <span className="mute">not given: the runtime&apos;s data access library gives no EEClass address from .NET 9</span>
                    )}
                </dd>
                <dt>Base type</dt>
                <dd>
                    {type.parent === null ? (
                        <span className="mute">none</span>
                    ) : (
                        <>
                            <PlaceLink to={runtimeTypePlace(type.parent.methodTable)} mono>
                                {type.parent.name}
                            </PlaceLink>
                            {expert && (
                                <span className="small mute">
                                    {' · parent method table '}
                                    <MethodTableLink methodTable={type.parent.methodTable} />
                                </span>
                            )}
                        </>
                    )}
                </dd>
                <dt>Module</dt>
                <dd>
                    {type.module?.file != null ? (
                        <PlaceLink to={{ tab: 'modules', module: type.module.file }} mono>
                            {type.module.file}
                        </PlaceLink>
                    ) : (
                        <span className="mute">not named</span>
                    )}
                    {expert && type.module !== null && <span className="small mute mono"> {type.module.address}</span>}
                    {expert && type.token !== null && <span className="small mute mono"> · token {type.token}</span>}
                </dd>
                <dt>Size</dt>
                <dd>
                    {bytes(type.baseSize)} for an instance, header and method table pointer included
                    {type.componentSize > 0 && `, and ${bytes(type.componentSize)} for each element`}
                    {expert && (
                        <span className="small mute mono">
                            {' '}
                            · BaseSize {hex(type.baseSize)}
                            {type.componentSize > 0 && ` · ComponentSize ${hex(type.componentSize)}`}
                        </span>
                    )}
                </dd>
                <dt>References</dt>
                <dd>{type.containsPointers ? 'its instances hold references the garbage collector follows' : 'its instances hold no references'}</dd>
                {type.collectible && (
                    <>
                        <dt>Collectible</dt>
                        <dd>yes: its assembly can be unloaded</dd>
                    </>
                )}
                {(type.attributes.length > 0 || (expert && type.attributeFlags != null)) && (
                    <>
                        <dt>Metadata says</dt>
                        <dd>
                            {type.attributes.join(', ')}
                            {expert && type.attributeFlags != null && <span className="small mute mono"> · Class Attributes {type.attributeFlags}</span>}
                        </dd>
                    </>
                )}
                {type.methods !== null && (
                    <>
                        <dt>Methods</dt>
                        <dd>
                            {count(type.methods)} in the method table
                            {type.vtableSlots !== null && `, ${plural(type.vtableSlots, 'slot')} in its virtual table`}
                            {type.virtuals !== null && `, ${count(type.virtuals)} of them virtual`}
                        </dd>
                    </>
                )}
                {type.instanceFields !== null && (
                    <>
                        <dt>Fields</dt>
                        <dd>
                            {count(type.instanceFields)} instance (its base types&apos; included), {count(type.staticFields ?? 0)} static,{' '}
                            {count(type.threadStaticFields ?? 0)} thread-static
                        </dd>
                    </>
                )}
            </dl>
            <MethodTableMemory key={type.methodTable} type={type} />
            <StructPlacements type={type} pointerSize={pointerSize} />
            <h3>Interface map</h3>
            {type.interfaces.length === 0 ? (
                <p className="small mute">It implements no interface.</p>
            ) : (
                <ul className="plain-list">
                    {type.interfaces.map((name) => (
                        <li key={name} className="mono">
                            {name}
                        </li>
                    ))}
                </ul>
            )}
            <h3>Static fields</h3>
            <Statics fields={type.statics} perThread={false} />
            <h3>Thread-static fields</h3>
            <Statics fields={type.threadStatics} perThread />
            <h3>Slots of its methods</h3>
            <Slots slots={type.slots} />
            {expert && <Sos commands={[`dumpmt -md ${type.methodTable}`, `dumpclass ${type.eeClass ?? type.canonicalMethodTable ?? type.methodTable}`]} />}
        </>
    );
}

/** A static field's value in words, or as a link to the object it references. */
function Value({ value }: { value: StaticValue }) {
    if (value.location === null) {
        return <span className="mute">{value.initialized === null ? 'not read' : 'no room yet: the runtime makes it when the type is first used'}</span>;
    }

    switch (value.kind) {
        case 'reference':
            return value.address === null ? (
                <span className="mono">null</span>
            ) : (
                <>
                    <ObjectLink address={value.address} /> <span className="small mute mono">{value.objectType}</span>
                </>
            );
        case 'struct':
            return value.fields === null ? (
                <span className="mute">a struct whose fields are not read</span>
            ) : (
                <span className="mono">
                    {value.fields.map((f, i) => (
                        <span key={f.name}>
                            {i > 0 && ', '}
                            {f.name} = {f.kind === 'struct' ? structWords(f.structNote) : (f.value ?? f.address ?? 'null')}
                        </span>
                    ))}
                </span>
            );
        default:
            return value.value === null ? (
                <span className="mute">not readable from the dump</span>
            ) : (
                <span className="mono">
                    {value.value}
                    {value.enumMember !== null && ` (${value.enumMember})`}
                </span>
            );
    }
}

function Statics({ fields, perThread }: { fields: readonly StaticField[]; perThread: boolean }) {
    const expert = useExpert();
    if (fields.length === 0) {
        return <p className="small mute">None.</p>;
    }

    const domains = new Set(fields.flatMap((f) => f.values.map((v) => v.domain)));
    return (
        <div className="table-wrap">
            <table className="changes explore-table">
                <thead>
                    <tr>
                        <th scope="col">Field</th>
                        <th scope="col">Type</th>
                        {(perThread || domains.size > 1) && <th scope="col">{perThread ? 'Thread' : 'Domain'}</th>}
                        <th scope="col">Value</th>
                    </tr>
                </thead>
                <tbody>
                    {fields.flatMap((field) =>
                        field.values.length === 0
                            ? [
                                  <tr key={field.name}>
                                      <th scope="row" className="mono">
                                          {field.name}
                                      </th>
                                      <td className="mono">
                                          <Breakable text={field.type ?? 'a reference'} />
                                      </td>
                                      <td colSpan={2} className="mute">
                                          no thread has a value of it
                                      </td>
                                  </tr>,
                              ]
                            : field.values.map((value, i) => (
                                  <tr key={`${field.name}-${String(i)}`}>
                                      <th scope="row" className="mono">
                                          {field.name}
                                          {expert && field.token !== null && <span className="small mute"> {field.token}</span>}
                                      </th>
                                      <td className="mono">
                                          <Breakable text={field.type ?? 'a reference'} />
                                      </td>
                                      {perThread ? (
                                          <td>
                                              {value.managedThreadId !== null && (
                                                  <PlaceLink to={threadPlace(value.managedThreadId)}>thread {value.managedThreadId}</PlaceLink>
                                              )}
                                          </td>
                                      ) : (
                                          domains.size > 1 && <td className="mono">{value.domain}</td>
                                      )}
                                      <td>
                                          <Value value={value} />
                                          {!perThread && value.initialized === false && value.location !== null && (
                                              <span className="small mute"> · its static constructor has not run</span>
                                          )}
                                      </td>
                                  </tr>
                              )),
                    )}
                </tbody>
            </table>
        </div>
    );
}

function Slots({ slots }: { slots: RuntimeType['slots'] }) {
    const expert = useExpert();
    if (slots === null) {
        return <p className="small mute">Not read: the runtime&apos;s data access library did not list them.</p>;
    }

    return (
        <>
            <p className="small">
                Each slot holds where the runtime calls a method: its virtual table&apos;s slots first, a base type&apos;s methods included, then the methods
                the type introduces. A method that has not been compiled yet is called through a stub until it is.
            </p>
            <div className="table-wrap">
                <table className="changes explore-table slots">
                    <thead>
                        <tr>
                            <th scope="col">Slot</th>
                            <th scope="col">Method</th>
                            <th scope="col">Native code</th>
                            {expert && <th scope="col">Entry point</th>}
                            {expert && <th scope="col">Method descriptor</th>}
                        </tr>
                    </thead>
                    <tbody>
                        {slots.map((slot, i) => (
                            <tr key={`${String(slot.slot)}-${String(i)}`}>
                                <td>{slot.slot ?? 'none (added by edit and continue)'}</td>
                                <th scope="row" className="mono">
                                    {slot.methodDesc === null || slot.method === null ? (
                                        slot.method === null ? (
                                            <span className="mute">not described by the dump</span>
                                        ) : (
                                            <Breakable text={slot.method} />
                                        )
                                    ) : (
                                        <PlaceLink to={codePlace(slot.methodDesc)} mono>
                                            {slot.method}
                                        </PlaceLink>
                                    )}
                                </th>
                                <td>{SLOT_CODE[slot.code]}</td>
                                {expert && <td className="mono">{slot.entry ?? <span className="mute">none yet</span>}</td>}
                                {expert && <td className="mono">{slot.methodDesc ?? <span className="mute">unknown</span>}</td>}
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
        </>
    );
}
