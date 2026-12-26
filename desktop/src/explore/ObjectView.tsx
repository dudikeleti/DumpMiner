import { Fragment, useState } from 'react';
import { Button, Label, RadioButton, RadioField, RadioGroup } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type {
    ArrayElement,
    DelegateInvocation,
    InlineStruct,
    ObjectField,
    ObjectHeader,
    ObjectReport,
    RootPath,
    RootPathReport,
    StackRootSlot,
} from '../host/protocol';
import { EXCEPTION_FRAME_ADDRESSES, ExceptionStack, GcRootSos, PathSignature, Sos } from '../report/Evidence';
import { bytes, count, hresult, plural, rootKind, rootName } from '../report/format';
import { MissingValue } from '../report/MissingValue';
import { TypeName, useNames } from '../report/names';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask, TEXT_PREVIEW } from './explore-session';
import { CompareWith } from './CompareView';
import { Crumbs, generationText, Pager, useObjectSize } from './HeapParts';
import { MethodLink, MethodTableLink, ObjectLink, PlaceLink, ThreadLink, TypeLink } from './links';
import { chainCuts, delegateRole, holderOf, stepGloss } from './chains';
import { ReferenceGraph } from './graphs/ReferenceGraph';
import { Segmented } from './graphs/ViewSwitch';
import { LayoutView } from './LayoutView';
import { codePlace, memoryPlace, type Place, runtimeTypePlace, typeDefinition, usagesPlace, whatIfPlace } from './places';
import { FolderChoice, SaveOutcome, useSave } from './SaveToFolder';
import { PulsedWords, SyncBlockEntryView } from './SyncBlockView';
import { Breakable } from '../report/Breakable';
import { NOT_KNOWN_LIVE } from '../report/reasons';
import { methodTitle, rootsNoteWords } from './threads';
import { fieldRows, holders, knownElement, tokenHolder, tokenModule, type FieldRow, type Holders, type KnownStruct } from './known-structs';

/** The most characters of a string the view asks for at once. */
const TEXT_LIMIT = 1_048_576;

/**
 * The object's raw bytes: from its header word in front of it, with its bytes marked, or from its address when the dump
 * lacks the header.
 */
export const rawBytesPlace = (report: ObjectReport, address: string): Place =>
    report.header === null || report.target === null
        ? memoryPlace(address)
        : memoryPlace(report.header.address, 'bytes', { object: report.target.address, start: report.header.address, length: report.target.size });

/** One object: what it is, its fields, elements or text, and what keeps it alive; or the objects around it as a graph. */
export function ObjectView({
    address,
    elementOffset,
    graph = false,
    layout = false,
    at,
}: {
    address: string;
    elementOffset: number;
    graph?: boolean;
    layout?: boolean;
    /** The byte a reference into the object points to, which the memory layout marks. */
    at?: number | undefined;
}) {
    const explorer = useExplorer();
    const session = explorer?.session ?? null;
    const expert = useExpert();
    const size = useObjectSize();
    const [textLength, setTextLength] = useKept(`object.${address}.text`, TEXT_PREVIEW);
    const query = ask.object(address, elementOffset, textLength);
    const answer = useAnswer(session, query);
    const type = answer.status === 'done' ? (answer.result.target?.type ?? null) : null;
    return (
        <section aria-labelledby="object">
            <Crumbs place={{ kind: 'object', address, elementOffset }} type={type} />
            <h2 id="object" tabIndex={-1}>
                {type === null ? (
                    'Object'
                ) : (
                    <span className="mono">
                        <TypeName type={type} />
                    </span>
                )}{' '}
                at <span className="mono">{address}</span>
            </h2>
            {explorer !== null && (
                <Segmented
                    label="Show the object as"
                    value={graph ? 'graph' : layout ? 'layout' : 'details'}
                    options={OBJECT_VIEWS}
                    onChange={(view) =>
                        explorer.replace({
                            tab: 'heap',
                            heap: {
                                kind: 'object',
                                address,
                                elementOffset,
                                ...(view === 'graph' ? { graph: true } : view === 'layout' ? { layout: true, ...(at === undefined ? {} : { at }) } : {}),
                            },
                        })
                    }
                />
            )}
            <Answered answer={answer} query={query} doing={`Reading the object at ${address}`}>
                {(report) => (
                    <>
                        <Incomplete status={report.status} reasonCode={report.reasonCode} />
                        {report.target !== null && graph && <ReferenceGraph target={{ ...report, target: report.target }} />}
                        {report.target !== null && !graph && layout && report.layout !== null && (
                            // Another object, or another byte of this one, starts with its own part and no bit chosen.
                            <LayoutView key={`${report.target.address} ${String(at ?? 'none')}`} report={{ ...report, layout: report.layout }} at={at} />
                        )}
                        {report.target !== null && !graph && !layout && (
                            <>
                                <dl className="facts">
                                    <dt>Type</dt>
                                    <dd>
                                        <TypeLink type={report.target.type} full />
                                        <TypeCode type={report.target.type} module={report.typeModule} />
                                        {report.methodTable !== null && (
                                            <>
                                                {' · '}
                                                <PlaceLink to={runtimeTypePlace(report.methodTable)}>What the runtime keeps of it</PlaceLink>
                                            </>
                                        )}
                                    </dd>
                                    {report.typeModule !== null && (
                                        <>
                                            <dt>Module</dt>
                                            <dd>
                                                <PlaceLink to={{ tab: 'modules', module: report.typeModule }} mono>
                                                    {report.typeModule}
                                                </PlaceLink>
                                            </dd>
                                        </>
                                    )}
                                    <dt>Size</dt>
                                    <dd>
                                        {size(report.target.size)}: this object alone, with its header, not what it references
                                        {expert && (
                                            <>
                                                {' · '}
                                                <PlaceLink to={rawBytesPlace(report, address)}>Raw bytes</PlaceLink>
                                            </>
                                        )}
                                    </dd>
                                    <dt>Where</dt>
                                    <dd>{generationText(report.target.generation)}</dd>
                                    {expert && report.methodTable !== null && (
                                        <>
                                            <dt>Method table</dt>
                                            <dd>
                                                <MethodTableLink methodTable={report.methodTable} />
                                            </dd>
                                        </>
                                    )}
                                    {expert && report.typeToken !== null && (
                                        <>
                                            <dt>Type token</dt>
                                            <dd className="mono">{report.typeToken}</dd>
                                        </>
                                    )}
                                </dl>
                                {report.exception !== null && <ExceptionPart exception={report.exception} />}
                                {report.header !== null && <Header address={report.target.address} header={report.header} fields={report.fields ?? []} />}
                                {report.delegate !== null && <Calls report={report} elementOffset={elementOffset} />}
                                {report.fields !== null && (
                                    <Fields fields={report.fields} structs={report.structs ?? []} typeModule={report.typeModule} type={report.target.type} />
                                )}
                                {report.elements !== null && <Elements report={report} elementOffset={elementOffset} />}
                                {report.text !== null && <Text text={report.text} onMore={setTextLength} />}
                                {expert && (
                                    <Sos
                                        commands={[
                                            report.elements === null ? `dumpobj ${address}` : `dumparray ${address}`,
                                            ...(report.methodTable === null ? [] : [`dumpmt -md ${report.methodTable}`]),
                                            ...(report.structs ?? []).flatMap((s) =>
                                                s.typeMethodTable === null ? [] : [`dumpvc ${s.typeMethodTable} ${s.address}`],
                                            ),
                                            ...structElementCommand(report),
                                        ]}
                                        {...(structElementCommand(report).length > 0 ? { note: STRUCT_ELEMENTS } : {})}
                                    />
                                )}
                                <Roots address={address} />
                                <Retained address={address} elementOffset={elementOffset} textLength={textLength} />
                                <CompareWith address={address} type={report.target.type} />
                                <SaveObject report={report} />
                            </>
                        )}
                    </>
                )}
            </Answered>
        </section>
    );
}

/** The ways to show an object: its graph of references, its details, and how its bytes lie in memory. */
const OBJECT_VIEWS = [
    ['graph', 'Graph'],
    ['details', 'Details'],
    ['layout', 'Memory layout'],
] as const;

/** The way to a type's C#, in the module that defines it when the dump says which; nothing for an array. */
function TypeCode({ type, module }: { type: string; module: string | null }) {
    const definition = typeDefinition(type);
    return definition === null ? null : (
        <>
            {' · '}
            <PlaceLink to={codePlace(module === null ? definition : `${module}!${definition}`)}>Read its C#</PlaceLink>
        </>
    );
}

/** What a field or an element holds: a link to the object it references, or its value. */
/** A value; with `quote`, a reference to a string also shows the string's start, read when the value shows. */
/** What a field, an element or a frame's variable holds. */
type Held = Pick<ObjectField | ArrayElement, 'kind' | 'value' | 'enumMember' | 'address' | 'objectType'> & {
    structNote?: ObjectField['structNote'];
};

/** How many levels deep the host lists the fields of structs held inline, as `structNote` `too-deep` says. */
const STRUCT_DEPTH = 3;

/** A struct a field or an element holds, and why its fields are not listed when they are not. */
export function structWords(note: ObjectField['structNote']): string {
    switch (note) {
        case null:
            return 'a struct, its fields follow';
        case 'no-fields':
            return 'a struct with no fields: it holds nothing';
        case 'too-deep':
            return `a struct nested ${String(STRUCT_DEPTH + 1)} levels deep: DumpMiner lists the fields of structs ${String(STRUCT_DEPTH)} levels deep, no deeper`;
        case 'type-not-described':
            return 'a struct of a type the dump does not describe, so its fields are not listed';
        case 'not-located':
            return 'a struct whose fields are not read: the runtime does not say where the array’s elements start';
        default:
            return 'a struct whose fields are not listed';
    }
}

export function Value({ item, quote = false }: { item: Held; quote?: boolean }) {
    switch (item.kind) {
        case 'reference':
            return item.address === null ? (
                <span className="mute">null</span>
            ) : (
                <>
                    <ObjectLink address={item.address} />
                    {item.objectType !== null && (
                        <span className="small mute mono">
                            {' '}
                            <TypeName type={item.objectType} />
                        </span>
                    )}
                    {quote && item.objectType === 'System.String' && <Quoted address={item.address} />}
                </>
            );
        case 'struct':
            return <span className="mute">{structWords(item.structNote ?? null)}</span>;
        case 'value':
            return item.value === null ? (
                <span className="mute">not in the dump</span>
            ) : (
                <>
                    <span className="mono">{item.value}</span>
                    {item.enumMember !== null && <span className="small mute mono"> {item.enumMember}</span>}
                </>
            );
    }
}

/** How many characters of a string a field's value quotes. */
const QUOTED = 60;

export function Quoted({ address }: { address: string }) {
    const answer = useAnswer(useExplorer()?.session ?? null, ask.object(address));
    const text = answer.status === 'done' ? answer.result.text?.value : undefined;
    if (text === undefined || text === null) {
        return null;
    }

    return (
        <span className="mono quoted">
            {' '}
            “<Breakable text={text.length > QUOTED ? `${text.slice(0, QUOTED)}…` : text} />”
        </span>
    );
}

function Fields({
    fields,
    structs,
    typeModule,
    type,
}: {
    fields: readonly ObjectField[];
    structs: readonly InlineStruct[];
    typeModule: string | null;
    type: string;
}) {
    return (
        <section aria-labelledby="fields">
            <h3 id="fields">Fields</h3>
            {fields.length === 0 ? (
                <p className="mute">It has no fields.</p>
            ) : (
                <>
                    <FieldTable fields={fields} label="Fields" structs={structs} typeModule={typeModule} type={type} />
                    <p className="small mute">A field’s name opens the code that sets and uses it.</p>
                </>
            )}
        </section>
    );
}

/**
 * The fields of an object, or of a struct in an array. A struct of the base library, such as a decimal or a DateTime,
 * reads as one value; Expert also lists its fields as the struct stores them, after the field that holds the struct,
 * with where it is, and names under the table the module of a token from another module than the object's type.
 */
function FieldTable({
    fields,
    label,
    structs = [],
    typeModule = null,
    type = null,
}: {
    fields: readonly ObjectField[];
    label?: string;
    structs?: readonly InlineStruct[];
    typeModule?: string | null;
    /** The object's type, whose fields lead to the code that sets them; null for a struct's. */
    type?: string | null;
}) {
    const expert = useExpert();
    const held = holders(expert ? structs : []);
    const module = (field: ObjectField) => {
        const found = tokenModule(field, held);
        return found === typeModule ? null : found;
    };
    // A struct's field is named after the one that holds it, with a dot between, and its type is not always known.
    const member = (field: ObjectField) =>
        type === null || field.name.includes('.')
            ? null
            : field.declaringType !== null
              ? `${field.declaringType}.${field.name}`
              : `${typeModule === null ? '' : `${typeModule}!`}${type}.${field.name}`;
    const rows = fieldRows(fields, held);
    // A table of its own scrolls sideways on a narrow window, so the keyboard reaches it; a struct's fields inside an
    // element's row scroll with the elements.
    const region = label === undefined ? {} : { role: 'region', 'aria-label': label, tabIndex: 0 };
    return (
        <>
            <div className="table-wrap" {...region}>
                <table className="changes explore-table fields">
                    <thead>
                        <tr>
                            <th scope="col">Field</th>
                            {expert && (
                                <th scope="col" className="num">
                                    Offset
                                </th>
                            )}
                            <th scope="col">Declared type</th>
                            {expert && (
                                <>
                                    <th scope="col">MT</th>
                                    <th scope="col">Token</th>
                                </>
                            )}
                            <th scope="col">Value</th>
                        </tr>
                    </thead>
                    <tbody>
                        {rows.map((row, i) =>
                            row.kind === 'field' ? (
                                <FieldRow
                                    key={`${row.field.declaringType ?? ''}.${row.field.name}.${String(i)}`}
                                    field={row.field}
                                    tokenFrom={module(row.field)}
                                    member={member(row.field)}
                                />
                            ) : row.kind === 'known' ? (
                                <KnownRows key={`${row.struct.name}.${String(i)}`} struct={row.struct} holder={row.holder} module={module} />
                            ) : (
                                <HolderRow key={`${row.holder.declaringType ?? ''}.${row.holder.name}.${String(i)}`} holder={row.holder} />
                            ),
                        )}
                    </tbody>
                </table>
            </div>
            <ForeignTokens
                fields={rows.flatMap((row) => (row.kind === 'field' ? [row.field] : row.kind === 'known' ? row.struct.parts : []))}
                held={held}
                module={module}
            />
        </>
    );
}

// A struct whose type the report does not name, as ClrMD names generic structs unreliably.
const GENERIC_STRUCT = 'a generic struct';

/**
 * Says once under the table which module holds the tokens of the fields of a struct declared in another module than the
 * object's type, such as System.Decimal's in System.Private.CoreLib.dll: in each row, the module would make the Token
 * column wide enough to squeeze the names and values beside it onto three lines.
 */
function ForeignTokens({ fields, held, module }: { fields: readonly ObjectField[]; held: Holders; module: (field: ObjectField) => string | null }) {
    const expert = useExpert();
    const declared = new Map<string, Set<string>>();
    for (const field of fields) {
        const from = module(field);
        if (expert && from !== null && field.token !== null) {
            declared.set(from, (declared.get(from) ?? new Set()).add(tokenHolder(field, held)?.type ?? GENERIC_STRUCT));
        }
    }

    return declared.size === 0 ? null : (
        <p className="small">
            {[...declared].map(([from, types], i) => (
                <Fragment key={from}>
                    {i > 0 && ' '}
                    The fields of{' '}
                    {[...types].map((type, j) => (
                        <Fragment key={type}>
                            {j > 0 && (j === types.size - 1 ? ' and ' : ', ')}
                            {type === GENERIC_STRUCT ? (
                                type
                            ) : (
                                <span className="mono">
                                    <Breakable text={type} />
                                </span>
                            )}
                        </Fragment>
                    ))}{' '}
                    have tokens of{' '}
                    <span className="mono">
                        <Breakable text={from} />
                    </span>
                    , which declares {types.size === 1 ? 'it' : 'them'}.
                </Fragment>
            ))}
        </p>
    );
}

/** A field's row; tokenFrom names the module of its token when that is not the object's type's, and member the field for its code. */
function FieldRow({
    field,
    part = false,
    tokenFrom = null,
    member = null,
}: {
    field: ObjectField;
    part?: boolean;
    tokenFrom?: string | null;
    member?: string | null;
}) {
    const expert = useExpert();
    return (
        <tr className={part ? 'part' : undefined}>
            <FieldName field={field} member={member} />
            {expert && <td className="num mono small">0x{field.offset.toString(16)}</td>}
            <td className="mono small">{field.type === null ? <UnnamedType kind={field.kind} /> : <TypeName type={field.type} />}</td>
            {expert && (
                <>
                    <td className="mono small">{field.typeMethodTable !== null && <MethodTableLink methodTable={field.typeMethodTable} />}</td>
                    {/* The module of a token from another module is named once under the table, and here on hover. */}
                    <td className="mono small" title={tokenFrom === null || field.token === null ? undefined : `A token of ${tokenFrom}`}>
                        {field.token ?? ''}
                    </td>
                </>
            )}
            <td>
                <Value item={field} quote />
            </td>
        </tr>
    );
}

/** Why a field's declared type is not named: the dump does not describe it, or it is generic, which ClrMD names unreliably. */
function UnnamedType({ kind }: { kind: ObjectField['kind'] }) {
    return kind === 'reference' ? (
        <span
            className="mute"
            title="The declared type of a generic reference is not given, because ClrMD names it differently depending on what it read before. The value names the type of the object it references."
        >
            generic reference
        </span>
    ) : (
        <span className="mute">not described</span>
    );
}

/**
 * A field's name; in Expert, the name as metadata stores it, as dumpobj prints it, such as <Balance>k__BackingField,
 * with the name shown elsewhere.
 */
function FieldName({ field, member = null }: { field: Pick<ObjectField, 'name' | 'storedName' | 'declaringType'>; member?: string | null }) {
    const expert = useExpert();
    const stored = expert && typeof field.storedName === 'string' ? field.storedName : null;
    const name = <Breakable text={stored ?? field.name} />;
    return (
        <th scope="row" className="mono">
            {member === null ? <span>{name}</span> : <PlaceLink to={usagesPlace(member)}>{name}</PlaceLink>}
            {stored !== null && (
                <span className="small mute">
                    {' '}
                    (shown as <Breakable text={field.name} />)
                </span>
            )}
            {field.declaringType !== null && (
                <span className="small mute">
                    {' '}
                    of <TypeName type={field.declaringType} />
                </span>
            )}
        </th>
    );
}

/** Where a struct held inline is, as dumpobj prints it in a struct field's value, to read with dumpvc. */
function StructAddress({ holder }: { holder: InlineStruct }) {
    return <span className="small mute mono"> at {holder.address}</span>;
}

/** In Expert, a field that holds a struct of no known layout, whose fields follow. */
function HolderRow({ holder }: { holder: InlineStruct }) {
    return (
        <tr>
            <FieldName field={holder} />
            <td className="num mono small">0x{holder.offset.toString(16)}</td>
            <td className="mono small">
                {holder.type === null ? (
                    <span
                        className="mute"
                        title="The type of a generic struct is not given, because ClrMD names it differently depending on what it read before."
                    >
                        generic struct
                    </span>
                ) : (
                    <TypeName type={holder.type} />
                )}
            </td>
            <td className="mono small">{holder.typeMethodTable !== null && <MethodTableLink methodTable={holder.typeMethodTable} />}</td>
            <td className="mono small">{holder.token ?? ''}</td>
            <td>
                <span className="mute">its fields follow</span>
                <StructAddress holder={holder} />
            </td>
        </tr>
    );
}

/** A struct read as one value, then, in Expert, the fields it is made of. */
function KnownRows({ struct, holder, module }: { struct: KnownStruct; holder: InlineStruct | null; module: (field: ObjectField) => string | null }) {
    const expert = useExpert();
    return (
        <>
            <tr>
                {holder === null ? (
                    <th scope="row" className="mono">
                        <Breakable text={struct.name} />
                    </th>
                ) : (
                    <FieldName field={holder} />
                )}
                {expert && <td className="num mono small">0x{struct.offset.toString(16)}</td>}
                <td className="mono small">
                    <TypeName type={struct.type} />
                </td>
                {expert &&
                    (holder === null ? (
                        <td colSpan={2} />
                    ) : (
                        <>
                            <td className="mono small">{holder.typeMethodTable !== null && <MethodTableLink methodTable={holder.typeMethodTable} />}</td>
                            <td className="mono small">{holder.token ?? ''}</td>
                        </>
                    ))}
                <td className="mono">
                    <Breakable text={struct.value} />
                    {holder !== null && <StructAddress holder={holder} />}
                </td>
            </tr>
            {expert && struct.parts.map((part) => <FieldRow key={part.name} field={part} part tokenFrom={module(part)} />)}
        </>
    );
}

function Elements({ report, elementOffset }: { report: ObjectReport; elementOffset: number }) {
    const explorer = useExplorer();
    const expert = useExpert();
    const elements = report.elements;
    if (elements === null || report.target === null) {
        return null;
    }

    const address = report.target.address;
    return (
        <section aria-labelledby="elements">
            <h3 id="elements">Elements</h3>
            <p>
                {elements.items.some((item) => item.kind === 'value' && item.value === null) && 'A question mark is a value the dump does not hold. '}
                An array of {plural(elements.total, 'element')}
                {elements.elementType !== null && (
                    <>
                        {' '}
                        of{' '}
                        <span className="mono">
                            <TypeName type={elements.elementType} />
                        </span>
                    </>
                )}
                .
                {expert && elements.elementMethodTable !== null && (
                    <>
                        {' '}
                        Its element method table, as dumparray prints it: <MethodTableLink methodTable={elements.elementMethodTable} />.
                    </>
                )}
            </p>
            {elements.items.length > 0 && elements.items.every((item) => item.kind === 'value') && <ValueGrid items={elements.items} />}
            {elements.items.length > 0 && !elements.items.every((item) => item.kind === 'value') && <ElementTable items={elements.items} />}
            {elements.total > elements.items.length && (
                <Pager
                    first={elementOffset}
                    shown={elements.items.length}
                    total={elements.total}
                    noun="elements"
                    hasNext={elements.truncated}
                    onTurn={(first) => explorer?.replace({ tab: 'heap', heap: { kind: 'object', address, elementOffset: first } })}
                />
            )}
        </section>
    );
}

/** The dumpvc of the first struct element shown, with the element method table; none for other arrays. */
function structElementCommand(report: ObjectReport): string[] {
    const methodTable = report.elements?.elementMethodTable ?? null;
    const first = report.elements?.items.find(isLocatedStruct);
    return methodTable === null || first?.address == null ? [] : [`dumpvc ${methodTable} ${first.address}`];
}

const isLocatedStruct = (item: ArrayElement): boolean => item.kind === 'struct' && item.address !== null;

const STRUCT_ELEMENTS = 'dumpvc reads any other element the same way, with the address beside it.';

/** One struct element's cells: the element read as one value, or its fields, a struct of the base library as one. */
type StructCells = { readonly known: KnownStruct } | { readonly rows: readonly FieldRow[] };

/**
 * The elements of an array of references or of structs. Plain sets structs of one shape in one table, a column for each
 * field; Expert lists each struct's fields as it stores them, with their offsets.
 */
function ElementTable({ items }: { items: readonly ArrayElement[] }) {
    const expert = useExpert();
    const columns = expert ? null : structColumns(items);
    if (columns !== null) {
        return (
            <div className="table-wrap" role="region" aria-label="Elements" tabIndex={0}>
                <table className="changes explore-table elements">
                    <thead>
                        <tr>
                            <th scope="col" className="num">
                                Index
                            </th>
                            {columns.names.map((name) => (
                                <th scope="col" key={name} className="mono">
                                    <Breakable text={name} />
                                </th>
                            ))}
                        </tr>
                    </thead>
                    <tbody>
                        {columns.rows.map(({ item, cells }) => (
                            <tr key={item.index}>
                                <th scope="row" className="num">
                                    {count(item.index)}
                                </th>
                                <StructCellsView cells={cells} />
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
        );
    }

    return (
        <div className="table-wrap" role="region" aria-label="Elements" tabIndex={0}>
            <table className="changes explore-table elements">
                <thead>
                    <tr>
                        <th scope="col" className="num">
                            Index
                        </th>
                        <th scope="col">Value</th>
                    </tr>
                </thead>
                <tbody>
                    {items.map((item) => {
                        const known = item.fields === null ? null : knownElement(item.fields);
                        return (
                            <tr key={item.index}>
                                <th scope="row" className="num">
                                    {count(item.index)}
                                </th>
                                <td>
                                    {known === null ? (
                                        <Value item={item} />
                                    ) : (
                                        <>
                                            <span className="mono">{known.value}</span>
                                            <span className="small mute mono">
                                                {' '}
                                                <TypeName type={known.type} />
                                            </span>
                                        </>
                                    )}
                                    {expert && item.kind === 'struct' && item.address !== null && <span className="small mute mono"> at {item.address}</span>}
                                    {item.fields !== null && item.fields.length > 0 && <FieldTable fields={item.fields} />}
                                </td>
                            </tr>
                        );
                    })}
                </tbody>
            </table>
        </div>
    );
}

function StructCellsView({ cells }: { cells: StructCells }) {
    if ('known' in cells) {
        return <td className="mono">{cells.known.value}</td>;
    }

    return cells.rows.map((row) =>
        row.kind === 'known' ? (
            <td key={row.struct.name} className="mono">
                <Breakable text={row.struct.value} />
            </td>
        ) : (
            <td key={row.field.name}>
                <Value item={row.field} />
            </td>
        ),
    );
}

/** The columns of struct elements that all have the same fields; null when any element is not a struct, or differs. */
function structColumns(items: readonly ArrayElement[]): { names: readonly string[]; rows: readonly { item: ArrayElement; cells: StructCells }[] } | null {
    const rows: { item: ArrayElement; cells: StructCells }[] = [];
    for (const item of items) {
        if (item.kind !== 'struct' || item.fields === null || item.fields.length === 0) {
            return null;
        }

        const known = knownElement(item.fields);
        rows.push({ item, cells: known === null ? { rows: fieldRows(item.fields) } : { known } });
    }

    const namesOf = (c: StructCells) => ('known' in c ? ['Value'] : c.rows.map((row) => (row.kind === 'known' ? row.struct.name : row.field.name)));
    const names = rows[0] === undefined ? [] : namesOf(rows[0].cells);
    return names.length > 0 && rows.every(({ cells }) => namesOf(cells).join('\n') === names.join('\n')) ? { names, rows } : null;
}

/** The methods a delegate calls when it is invoked, each with its target: the object it is called on, or bound to as the first argument. */
function Calls({ report, elementOffset }: { report: ObjectReport; elementOffset: number }) {
    const explorer = useExplorer();
    const calls = report.delegate?.invocations ?? null;
    if (calls === null || report.target === null) {
        return null;
    }

    const address = report.target.address;
    const multicast = calls.total > 1;
    return (
        <section aria-labelledby="calls">
            <h3 id="calls">What it calls</h3>
            <p>
                {multicast ? `A multicast delegate: invoked, it calls ${plural(calls.total, 'method')}, in this order.` : 'Invoked, it calls one method.'} The
                object after a method is the delegate’s Target: the object an instance method is called on, or the first argument a static method is bound to.
                Press a method to read its code.
            </p>
            {multicast && <CallsSummary calls={calls} />}
            <ol className="plain delegate-calls">
                {calls.items.map((call) => (
                    <li key={call.index}>
                        <Call call={call} multicast={multicast} />
                    </li>
                ))}
            </ol>
            {calls.total > calls.items.length && (
                <Pager
                    first={elementOffset}
                    shown={calls.items.length}
                    total={calls.total}
                    noun="methods"
                    hasNext={calls.truncated}
                    onTurn={(first) => explorer?.replace({ tab: 'heap', heap: { kind: 'object', address, elementOffset: first } })}
                />
            )}
        </section>
    );
}

/** What the listed calls have in common, when they all call one method: the pattern of a leaking event, one handler for each subscriber. */
export function CallsSummary({ calls }: { calls: NonNullable<ObjectReport['delegate']>['invocations'] }) {
    const names = useNames();
    const { items: invocations, total: invocationCount } = calls;
    const method = invocations[0]?.method ?? null;
    if (invocations.length < 2 || method === null || invocations.some((c) => c.method?.name !== method.name)) {
        return null;
    }

    const targets = invocations.flatMap((c) => (c.target === null ? [] : [c.target]));
    const distinct = new Set(targets.map((t) => t.address)).size;
    const first = targets[0]?.type;
    const type = first !== undefined && targets.every((t) => t.type === first) ? names.type(first) : null;
    const which = invocations.length === invocationCount ? `All ${count(invocationCount)}` : `The ${count(invocations.length)} listed here`;
    // Whether the method is static says what the targets are to it: the objects it is called on, or its first argument.
    const isStatic = invocations.every((c) => c.isStatic === true) ? true : invocations.every((c) => c.isStatic === false) ? false : null;
    const each = distinct === invocations.length;
    const objects = each ? `a different ${type ?? 'object'}` : plural(distinct, type ?? 'object');
    const on =
        targets.length === 0
            ? isStatic === true
                ? ', a static method'
                : isStatic === false
                  ? ', called on the object each call passes first'
                  : ''
            : isStatic === true
              ? `, a static method bound ${each ? 'each time ' : ''}to ${objects} as its first argument`
              : isStatic === false
                ? `, ${each ? 'each ' : ''}on ${objects}`
                : `, ${each ? 'each ' : ''}with ${objects} as its target`;
    return (
        <p className="small">
            {which} are <MethodLink method={method} />
            {on}.
        </p>
    );
}

function Call({ call, multicast }: { call: DelegateInvocation; multicast: boolean }) {
    return (
        <>
            {multicast && <span className="mute">{count(call.index + 1)}. </span>}
            <CalledMethod call={call} />
            <CalledTarget call={call} />
            {multicast && (
                <span className="small mute">
                    {' '}
                    (held by the delegate <ObjectLink address={call.delegate} />)
                </span>
            )}
        </>
    );
}

/** The method a delegate calls; when the runtime names none, what the dump shows instead, or why nothing. */
function CalledMethod({ call }: { call: DelegateInvocation }) {
    const prefix = call.isStatic === true ? 'static ' : '';
    if (call.method !== null) {
        return (
            <>
                {prefix}
                <MethodLink method={call.method} />
            </>
        );
    }

    switch (call.methodNote) {
        case 'dynamic-method':
            return (
                <>
                    {prefix}
                    <span className="mono">{call.dynamicMethod?.name ?? 'a method'}</span>
                    <span className="mute">
                        , emitted at run time by the DynamicMethod {call.dynamicMethod !== null && <ObjectLink address={call.dynamicMethod.address} />}
                    </span>
                </>
            );
        case 'native-function':
            return (
                <span className="mute">
                    the native function at <span className="mono">{call.nativeFunction}</span>, called through a stub the runtime made
                </span>
            );
        case 'entry-not-read':
            return <span className="mute">an entry the dump does not hold, so neither its method nor its target is known</span>;
        case 'not-named':
            return (
                <span className="mute">
                    a method the runtime does not name: none is at the code its <span className="mono">_methodPtr</span> and{' '}
                    <span className="mono">_methodPtrAux</span> fields point to, and the delegate records no method descriptor or DynamicMethod
                </span>
            );
        default:
            return <span className="mute">a method the runtime does not name</span>;
    }
}

/** What a delegate's Target is to its method: the object it is called on, the first argument it is bound to, or none. */
function CalledTarget({ call }: { call: DelegateInvocation }) {
    const { target, isStatic } = call;
    if (target === null) {
        return isStatic === false ? <span className="mute">, called on the object each call passes first</span> : null;
    }

    const object = (
        <>
            <TypeLink type={target.type} /> <ObjectLink address={target.address} />
        </>
    );
    return isStatic === true ? <>, bound to its first argument {object}</> : isStatic === false ? <> on {object}</> : <>, with the target {object}</>;
}

/** Elements that hold values, such as the bytes of a byte array: as many to a line as the window fits, each after its index. */
function ValueGrid({ items }: { items: readonly ArrayElement[] }) {
    return (
        <ol className="plain value-grid">
            {items.map((item) => (
                <li key={item.index}>
                    <span className="small mute">{count(item.index)}</span> <span className="mono">{item.value ?? '?'}</span>
                    {item.enumMember !== null && <span className="small mute mono"> {item.enumMember}</span>}
                </li>
            ))}
        </ol>
    );
}

function Text({ text, onMore }: { text: NonNullable<ObjectReport['text']>; onMore: (length: number) => void }) {
    return (
        <section aria-labelledby="text">
            <h3 id="text">Text</h3>
            <p className="small mute">{plural(text.length, 'character')}.</p>
            {text.value === null ? (
                <p className="mute">The dump does not hold this string's characters.</p>
            ) : (
                // A long text scrolls in its box, which the keyboard reaches too.
                <pre className="text" tabIndex={0}>
                    {text.value}
                </pre>
            )}
            {text.truncated && (
                <Button className="react-aria-Button quiet" onPress={() => onMore(text.length > TEXT_LIMIT ? TEXT_LIMIT : 0)}>
                    {text.length > TEXT_LIMIT ? `Show the first ${count(TEXT_LIMIT)} characters` : `Show all ${count(text.length)} characters`}
                </Button>
            )}
        </section>
    );
}

/**
 * What keeps the object alive. The first search on a dump builds an index of the heap's references, which takes a
 * while on a large dump, so it waits to be asked; once the index is built, every object's roots are searched at once.
 */
function Roots({ address }: { address: string }) {
    const session = useExplorer()?.session ?? null;
    const [asked, setAsked] = useKept(`object.${address}.roots`, session?.searchedRoots ?? false);
    const [all, setAll] = useKept(`object.${address}.allRoots`, false);
    return (
        <section aria-labelledby="roots">
            <h3 id="roots">What keeps it alive</h3>
            {asked ? (
                <RootPaths address={address} all={all} onAll={() => setAll(true)} />
            ) : (
                <>
                    <p>
                        DumpMiner finds the roots that reach this object: static fields, local variables of threads, GC handles. The first search on a dump
                        indexes every reference on the heap, which can take a while on a large dump; later searches are quick.
                    </p>
                    <Button className="react-aria-Button" onPress={() => setAsked(true)}>
                        Find what keeps it alive
                    </Button>
                </>
            )}
        </section>
    );
}

function RootPaths({ address, all, onAll }: { address: string; all: boolean; onAll: () => void }) {
    const session = useExplorer()?.session ?? null;
    const expert = useExpert();
    const query = ask.roots(address, all ? 0 : undefined);
    const answer = useAnswer(session, query);
    return (
        <Answered answer={answer} query={query} doing="Searching the roots that reach it">
            {(report) => (
                <>
                    <Incomplete status={report.status} reasonCode={report.reasonCode} />
                    <Liveness report={report} />
                    {report.roots !== null && report.roots.items.length > 0 && (
                        <ol className="plain root-paths">
                            {report.roots.items.map((path, i) => (
                                <RootChain key={`${path.signature}-${String(i)}`} path={path} />
                            ))}
                        </ol>
                    )}
                    {report.roots?.truncated === true && (
                        <Button className="react-aria-Button quiet" onPress={onAll}>
                            Show all {count(report.roots.total)} roots
                        </Button>
                    )}
                    {expert && <GcRootSos address={address} roots={report.roots?.items.map((path) => path.root) ?? []} />}
                </>
            )}
        </Answered>
    );
}

function Liveness({ report }: { report: RootPathReport }) {
    if (report.roots === null) {
        return null;
    }

    if (report.live === null) {
        return <p>{NOT_KNOWN_LIVE}</p>;
    }

    const unscanned = report.unscannedThreadStacks ?? 0;
    return (
        <>
            {report.live ? (
                <p>
                    {report.roots.total === 1 ? 'One root reaches it' : `${count(report.roots.total)} roots reach it`}: a root is where the garbage collector
                    starts, such as a static field, a thread’s local variable or a GC handle, and what it references stays alive. For each, the shortest chain
                    of references from the root to it:
                    {report.roots.items.some((p) => p.root.kind === 'stack') &&
                        ' a thread’s stack counts as one root, with the slots of its frames that lead to it listed under it, where SOS’s gcroot counts each slot as a root.'}
                </p>
            ) : (
                <p>
                    Nothing keeps it alive: no root reaches it, so it is garbage.{' '}
                    {report.target?.generation === 'frozen'
                        ? 'It is in a frozen segment, which the garbage collector never frees.'
                        : 'The next garbage collection of its generation frees it, after running its finalizer if it has one.'}
                </p>
            )}
            {unscanned > 0 && (
                <p className="small banner">
                    The stacks of {plural(unscanned, 'thread')} could not be read: an object that only their local variables hold reads as not alive.
                </p>
            )}
        </>
    );
}

/** How long a root keeps what it references, for the kinds whose answer does not depend on the program. */
const ROOT_LIFE: Partial<Record<string, string>> = {
    'static-field': 'lives as long as the program',
    'thread-static': 'lives as long as its thread',
};

function RootChain({ path }: { path: RootPath }) {
    const expert = useExpert();
    const names = useNames();
    const cuts = chainCuts(path, names);
    const left = path.length - path.steps.length;
    return (
        <li className="root-path">
            <p>
                {path.thread !== null ? (
                    <>
                        <span className="small mute">the local variables of</span>{' '}
                        <ThreadLink id={path.thread.managedThreadId}>thread {path.thread.managedThreadId}</ThreadLink>
                        {expert && <span className="small mute mono"> (OS 0x{path.thread.osThreadId.toString(16)})</span>}
                    </>
                ) : (
                    <>
                        <span className="small mute">{rootKind(path.root.kind)}</span>
                        {rootName(path.root) !== null && (
                            <>
                                {' '}
                                <span className="mono">{rootName(path.root)}</span>
                            </>
                        )}
                    </>
                )}
                {ROOT_LIFE[path.root.kind] !== undefined && <span className="small mute">, which {ROOT_LIFE[path.root.kind]}</span>}
                <span className="small mute"> · {plural(path.length, 'object')} on the chain</span>
            </p>
            <ol className="path-steps">
                {path.steps.map((step, i) => {
                    const gloss = stepGloss(holderOf(path, i), step) ?? delegateRole(path, i);
                    return (
                        <li key={`${step.address}-${String(i)}`}>
                            {step.field !== null && <span className="mute mono">.{step.field} → </span>}
                            <ObjectLink address={step.address}>
                                <TypeName type={step.type} />
                            </ObjectLink>
                            <span className="small mute mono"> {step.address}</span>
                            {gloss !== null && <span className="small mute">: {gloss}</span>}
                            {path.omittedAfter === i + 1 && left > 0 && <p className="small mute">… {plural(left, 'object')} left out …</p>}
                        </li>
                    );
                })}
            </ol>
            {path.thread !== null && <StackSlots path={path} />}
            {expert && <PathSignature signature={path.signature} />}
            {cuts.length > 0 && (
                <details className="what-if" open>
                    <summary>What would a fix free?</summary>
                    <ul className="plain">
                        {cuts.map(({ cut, words }) => (
                            <li key={cut}>
                                <PlaceLink to={whatIfPlace([cut])}>What would be freed if {words}</PlaceLink>
                            </li>
                        ))}
                    </ul>
                </details>
            )}
        </li>
    );
}

const SLOT_NOTES: Record<NonNullable<StackRootSlot['rootsNote']>, string> = {
    'stopped-outside-safe-point':
        'This slot may be wrong: the thread stopped in this frame where the runtime never stops a thread for a garbage collection, as in the method’s prolog or an epilog, where a slot listed can be part of the frame that called it, or between calls, where a register listed may no longer hold the reference.',
    'gc-information-missing': 'This frame may hold more: neither the dump nor the module’s file holds all the GC information of its code.',
};

/** Why a frame's slot may not hold what the runtime reports; a note from a newer engine gets a plain sentence. */
export function slotNoteWords(note: string): string {
    return Object.hasOwn(SLOT_NOTES, note) ? SLOT_NOTES[note as keyof typeof SLOT_NOTES] : 'This slot may not hold what the runtime reports.';
}

/** The frames of a stack the runtime reports nothing of, as a clause; null when it reports every frame. */
export function unreportedWords(frames: readonly number[]): string | null {
    if (frames.length === 0) {
        return null;
    }

    const which = frames.length === 1 ? `frame ${frames[0]}` : `frames ${frames.join(', ')}`;
    return `the runtime reports nothing of ${which}, as neither the dump nor the module’s file holds the GC information of their code`;
}

/**
 * The slots and registers of a stack root's frames that hold the object or one that leads to it, as SOS's gcroot lists
 * them: the frame and its method, and how far from the object what the slot holds is.
 */
function StackSlots({ path }: { path: RootPath }) {
    const expert = useExpert();
    const slots = path.stackSlots;
    if (slots === null) {
        return path.stackSlotsNote === null ? null : <p className="small mute">{rootsNoteWords(path.stackSlotsNote)}</p>;
    }

    const unreported = unreportedWords(path.unreportedFrames ?? []);
    if (slots.length === 0) {
        return (
            <p className="small mute">
                {unreported === null
                    ? 'No reference a frame reports leads to it: the stack holds it through a word no frame accounts for, such as one left from an earlier call.'
                    : `No reference a frame reports leads to it, but ${unreported}: one of them may hold it, or the stack holds it through a word no frame accounts for, such as one left from an earlier call.`}
            </p>
        );
    }

    return (
        <div className="small stack-slots">
            <p>
                {expert
                    ? `${plural(slots.length, 'slot or register', 'slots or registers')} of its frames ${slots.length === 1 ? 'holds' : 'hold'} it or what leads to it, each a root to gcroot:`
                    : `${plural(slots.length, 'reference')} in its frames ${slots.length === 1 ? 'holds' : 'hold'} it or what leads to it:`}
            </p>
            <ul className="plain">
                {slots.map((slot) => (
                    <li key={`${slot.stackPointer}-${slot.root.register ?? ''}-${slot.root.slot ?? ''}`}>
                        Frame {slot.frameIndex}, <span className="mono">{methodTitle(slot.frame, slot.method?.signature ?? null, expert)}</span>
                        {expert && (
                            <span className="mute mono">
                                {' '}
                                sp {slot.stackPointer}, {slotPlace(slot)}
                            </span>
                        )}
                        : {slotWords(slot)}
                        {slot.length > 1 && slot.root.target !== null && (
                            <>
                                ,{' '}
                                <ObjectLink address={slot.root.target.address}>
                                    <TypeName type={slot.root.target.type} />
                                </ObjectLink>
                            </>
                        )}
                        {slot.rootsNote !== null && <div className="mute">{slotNoteWords(slot.rootsNote)}</div>}
                    </li>
                ))}
            </ul>
            {unreported !== null && <p className="mute">Other frames may hold it too: {unreported}.</p>}
        </div>
    );
}

/** Where a slot is: the register and offset it is addressed from, with its address, or the register that holds the reference. */
const slotPlace = ({ root }: StackRootSlot): string =>
    root.slot === null ? `register ${root.register ?? 'not named'}` : root.register === null ? `slot ${root.slot}` : `${root.register} (${root.slot})`;

/** What a slot holds, as far as the object goes. */
const slotWords = (slot: StackRootSlot): string => (slot.length === 1 ? 'the object itself' : `an object ${plural(slot.length - 1, 'reference')} away from it`);

type ObjectException = NonNullable<ObjectReport['exception']>;

/** The exception the object is: its message, where it was thrown, and the exceptions inside it. */
function ExceptionPart({ exception }: { exception: ObjectException }) {
    const expert = useExpert();
    const inner: Omit<ObjectException, 'innerException'>[] = [];
    for (let current = exception.innerException; current !== null; current = current.innerException) {
        inner.push(current);
    }

    return (
        <section aria-labelledby="exception">
            <h3 id="exception">The exception</h3>
            <p>{exception.message === null ? <span className="mute">No message, or the dump does not hold it.</span> : `“${exception.message}”`}</p>
            {exception.faultingValue != null && <MissingValue value={exception.faultingValue} />}
            <p className="small mute">HRESULT {hresult(exception.hResult)}</p>
            {exception.frames.length === 0 && exception.keptStack == null ? (
                <p>It was never thrown, or the dump does not hold the stack it was thrown through.</p>
            ) : (
                <>
                    <h4>Where it was thrown</h4>
                    <ExceptionStack exception={exception} />
                    {expert && exception.frames.length > 0 && <p className="small mute">{EXCEPTION_FRAME_ADDRESSES}</p>}
                </>
            )}
            {inner.length > 0 && (
                <>
                    <h4>The exceptions inside it</h4>
                    {exception.innerExceptionCount != null && (
                        <p>
                            It holds {count(exception.innerExceptionCount)} exceptions. Here is the first, with those inside it; the fields of this object lead
                            to the others.
                        </p>
                    )}
                    <ol className="plain inner-exceptions">
                        {inner.map((ex) => (
                            <li key={ex.address}>
                                <ObjectLink address={ex.address}>
                                    <TypeName type={ex.type} />
                                </ObjectLink>
                                {ex.message !== null && `: “${ex.message}”`}
                                {ex.faultingValue != null && <MissingValue value={ex.faultingValue} />}
                            </li>
                        ))}
                    </ol>
                </>
            )}
        </section>
    );
}

const HEADER_CONTENT: Readonly<Record<ObjectHeader['content'], string>> = {
    empty: 'empty',
    'thin-lock': 'a thin lock, the thread that holds it and how many times it entered',
    'hash-code': 'the hash code',
    'sync-block': 'the index of its sync block',
};

/**
 * What the object's header says: which thread holds its lock, its hash code, whether its finalizer will run. Nothing
 * outside the expert view when it says none of these.
 */
function Header({ address, header, fields }: { address: string; header: ObjectHeader; fields: readonly ObjectField[] }) {
    const expert = useExpert();
    const { monitor } = header;
    // The threads that wait for its lock, once the Threads view has read the locks.
    const locks = useExplorer()?.session?.answer(ask.locks());
    const waiters = locks?.status === 'done' ? (locks.result.locks.items.find((l) => l.lockObject.address === address)?.waiters ?? []) : [];
    // A Lock an object's own field refers to reads as its lock; the monitor's is another one when no field refers to it.
    const otherLocks = fields.filter((f) => f.objectType === 'System.Threading.Lock' && f.address !== null && f.address !== monitor?.lock).map((f) => f.name);
    const { syncBlock } = header;
    // A sync block that is free or another object's: the header word is damaged.
    const damaged = syncBlock !== null && (syncBlock.free || (syncBlock.target !== null && syncBlock.target.address !== address));
    const waiting = !damaged && waiters.length === 0 ? (syncBlock?.waiting ?? 0) : 0;
    const pulsed = !damaged && syncBlock !== null && ((syncBlock.pulsable ?? 0) > 0 || (syncBlock.pulsableThreads?.length ?? 0) > 0);
    const says = monitor !== null || header.hashCode !== null || !header.hashCodeKnown || header.finalizerSuppressed || pulsed || damaged;
    if (!says && !expert) {
        return null;
    }

    return (
        <section aria-labelledby="header">
            {/* An expert looks for the header by its name; Plain says what it tells. */}
            <h3 id="header">{expert ? 'Object header: lock and hash code' : 'Lock and hash code'}</h3>
            <ul className="plain">
                {monitor !== null && (
                    <li>
                        {monitor.owner !== null ? (
                            <>
                                Thread <ThreadLink id={monitor.owner.managedThreadId} /> holds its lock
                            </>
                        ) : monitor.ownerThreadId !== null ? (
                            `Managed thread ${String(monitor.ownerThreadId)} holds its lock, but the dump has no thread with that ID`
                        ) : (
                            'A thread holds its lock, but the dump names it only by an address that none of its threads has'
                        )}
                        , taken on this object itself by a lock statement, Monitor.Enter or TryEnter, or a [MethodImpl(Synchronized)] method
                        {monitor.acquisitions > 1 && `, entered ${count(monitor.acquisitions)} times without leaving`}
                        {waiters.length > 0 && (
                            <>
                                ; {waiters.length === 1 ? 'thread' : 'threads'}{' '}
                                {waiters.map((w, i) => (
                                    <span key={w.managedThreadId}>
                                        {i > 0 && (i === waiters.length - 1 ? ' and ' : ', ')}
                                        <ThreadLink id={w.managedThreadId} />
                                    </span>
                                ))}{' '}
                                {waiters.length === 1 ? 'waits' : 'wait'} for it
                            </>
                        )}
                        {waiting > 0 && `; ${plural(waiting, 'thread')} ${waiting === 1 ? 'waits' : 'wait'} for it`}.
                        {otherLocks.length > 0 &&
                            (otherLocks.length === 1
                                ? ` The System.Threading.Lock in its ${otherLocks.join('')} field is a different lock.`
                                : ` The System.Threading.Locks in its ${otherLocks.join(' and ')} fields are different locks.`)}
                        {expert && monitor.lock !== null && (
                            <>
                                {' '}
                                .NET keeps the held lock’s state in a System.Threading.Lock it made for the object, at <ObjectLink address={monitor.lock} />.
                            </>
                        )}
                    </li>
                )}
                {monitor === null && !damaged && (
                    <li>No thread holds its lock{header.hashCodeKnown && header.hashCode === null && ', and it has no hash code'}.</li>
                )}
                {pulsed && (
                    <li>
                        In Monitor.Wait on it, waiting for a Pulse: <PulsedWords entry={syncBlock} />.
                        {!expert && ' Monitor.Wait lets go of the lock while it waits.'}
                    </li>
                )}
                {damaged && (
                    <li>
                        Its header word is damaged: it names sync block {syncBlock.index}, which{' '}
                        {syncBlock.free ? (
                            'is free'
                        ) : (
                            <>
                                belongs to another object, <ObjectLink address={syncBlock.target?.address ?? ''} />
                            </>
                        )}
                        .
                    </li>
                )}
                {header.hashCode !== null && <li>Its hash code, as RuntimeHelpers.GetHashCode returns it, is {header.hashCode}.</li>}
                {!header.hashCodeKnown && (
                    <li>If it has a hash code, the code is in its sync block, which DumpMiner reads only on .NET 11 and on 64-bit .NET 8 to 10.</li>
                )}
                {header.finalizerSuppressed && <li>GC.SuppressFinalize was called on it: its finalizer will not run.</li>}
            </ul>
            {expert && (
                <p className="small mute">
                    Header word <span className="mono">{header.value}</span>: {HEADER_CONTENT[header.content]}
                    {header.syncBlockIndex !== null && `, sync block ${String(header.syncBlockIndex)}`}.
                </p>
            )}
            {expert && syncBlock !== null && (
                <SyncBlockEntryView entry={syncBlock} object={address} waiters={waiters.map((w) => w.managedThreadId)} level={4} />
            )}
            {expert && syncBlock === null && header.syncBlockIndex !== null && <Sos commands={[`syncblk ${String(header.syncBlockIndex)}`]} />}
        </section>
    );
}

/**
 * What the object keeps alive. The first measurement on a dump builds the heap's dominator tree, which takes a while on
 * a large dump, so it waits to be asked; once the tree is built, every object is measured at once.
 */
function Retained({ address, elementOffset, textLength }: { address: string; elementOffset: number; textLength: number }) {
    const session = useExplorer()?.session ?? null;
    const [asked, setAsked] = useKept(`object.${address}.retained`, session?.measuredRetained ?? false);
    return (
        <section aria-labelledby="retained">
            <h3 id="retained">What it keeps alive</h3>
            {asked ? (
                <Measured address={address} elementOffset={elementOffset} textLength={textLength} />
            ) : (
                <>
                    <p>
                        DumpMiner measures what the garbage collector would free if nothing referenced this object: the object and every object only it keeps
                        alive. The first measurement on a dump walks the whole heap, which can take a while on a large dump; later ones are quick.
                    </p>
                    <Button className="react-aria-Button quiet" onPress={() => setAsked(true)}>
                        Measure what it keeps alive
                    </Button>
                </>
            )}
        </section>
    );
}

function Measured({ address, elementOffset, textLength }: { address: string; elementOffset: number; textLength: number }) {
    const session = useExplorer()?.session ?? null;
    const query = ask.object(address, elementOffset, textLength, true);
    const answer = useAnswer(session, query);
    return (
        <Answered answer={answer} query={query} doing="Measuring what it keeps alive: the first time, this walks the whole heap">
            {(report) => {
                const { retained } = report;
                if (retained === null) {
                    return <Incomplete status={report.status === 'complete' ? 'failed' : report.status} reasonCode={report.reasonCode} />;
                }

                if (!retained.live) {
                    return <p>No root reaches it: it is garbage, and keeps nothing alive.</p>;
                }

                return (
                    <>
                        <Incomplete status={report.status} reasonCode={report.reasonCode} />
                        <p>
                            If nothing referenced it, the garbage collector would free <b>{bytes(retained.bytes)}</b> in {plural(retained.objects, 'object')}:
                            this object and every object only it keeps alive.
                        </p>
                        {retained.dominator !== null && (
                            <p>
                                Every chain of references from a root to it passes through the{' '}
                                <ObjectLink address={retained.dominator.address}>
                                    <TypeName type={retained.dominator.type} />
                                </ObjectLink>{' '}
                                at <span className="mono">{retained.dominator.address}</span>: freeing that object frees this one too.
                            </p>
                        )}
                        {retained.root !== null &&
                            (retained.root.kind === 'multiple' ? (
                                <p>No single object holds it: several roots reach it, and none of them alone keeps it alive.</p>
                            ) : (
                                <p>
                                    No object holds it alone: a {rootKind(retained.root.kind)}
                                    {rootName(retained.root) !== null && (
                                        <>
                                            , <span className="mono">{rootName(retained.root)}</span>,
                                        </>
                                    )}{' '}
                                    keeps it alive.
                                </p>
                            ))}
                    </>
                );
            }}
        </Answered>
    );
}

/** Element types whose arrays save as their elements, as the host decides: arrays of numbers, characters or Booleans. */
const PRIMITIVE_ELEMENTS = new Set([
    'System.Boolean',
    'System.Char',
    'System.SByte',
    'System.Byte',
    'System.Int16',
    'System.UInt16',
    'System.Int32',
    'System.UInt32',
    'System.Int64',
    'System.UInt64',
    'System.Single',
    'System.Double',
    'System.IntPtr',
    'System.UIntPtr',
]);

const SAVED_CONTENT: Readonly<Record<NonNullable<ObjectReport['saved']>['content'], string>> = {
    text: 'its text as UTF-8',
    elements: 'its elements as the program stored them',
    memory: 'its memory as the heap stores it',
};

/** Writes the object into a new file in a folder the user chooses: a string's text, an array's elements, or its memory. */
function SaveObject({ report }: { report: ObjectReport }) {
    const session = useExplorer()?.session ?? null;
    const [raw, setRaw] = useState(false);
    const target = report.target;
    const [saving, save] = useSave((folder) =>
        session === null || target === null ? Promise.reject(new Error('No dump is open.')) : session.saveObject(target.address, folder, raw),
    );
    if (session === null || target === null) {
        return null;
    }

    const isString = target.type === 'System.String';
    const elementType = report.elements?.elementType ?? null;
    const holds = isString || (elementType !== null && PRIMITIVE_ELEMENTS.has(elementType));
    return (
        <section aria-labelledby="save">
            <h3 id="save">Save it to a file</h3>
            <p>
                DumpMiner writes a new file, named after the object, in a folder for this dump inside the folder you choose. It never replaces a file.
                {!holds && ' The file holds the object as the heap stores it: its header word, its method table pointer and its fields.'}
            </p>
            {holds && (
                <RadioGroup className="places" value={raw ? 'memory' : 'contents'} onChange={(value) => setRaw(value === 'memory')}>
                    <Label>What to write</Label>
                    <RadioField value="contents" className="place">
                        <RadioButton>
                            <span className="mark" aria-hidden="true" />
                            {isString ? 'Its text, as UTF-8' : 'Its elements, as the program stored them'}
                        </RadioButton>
                    </RadioField>
                    <RadioField value="memory" className="place">
                        <RadioButton>
                            <span className="mark" aria-hidden="true" />
                            Its memory, as the heap stores it: header word, method table pointer, then the{' '}
                            {isString ? 'length and characters' : 'length and elements'}
                        </RadioButton>
                    </RadioField>
                </RadioGroup>
            )}
            <FolderChoice action="Save it" title="Save the object in a folder" isDisabled={saving.status === 'saving'} onFolder={save} quiet />
            <SaveOutcome saving={saving}>
                {(saved) =>
                    saved.saved === null ? (
                        <Incomplete status={saved.status === 'complete' ? 'failed' : saved.status} reasonCode={saved.reasonCode} />
                    ) : (
                        <p>
                            Wrote {bytes(saved.saved.bytes)}, {SAVED_CONTENT[saved.saved.content]}, to <span className="mono">{saved.saved.path}</span>.
                        </p>
                    )
                }
            </SaveOutcome>
        </section>
    );
}
