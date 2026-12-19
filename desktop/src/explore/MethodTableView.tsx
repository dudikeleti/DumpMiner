import { useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import { Sos } from '../report/Evidence';
import { count, plural } from '../report/format';
import { ByteOrder } from './ByteOrder';
import { offsetText } from './layout';
import { PlaceLink } from './links';
import {
    addressPlus,
    bitIn,
    bitsOf,
    partNumber,
    runAt,
    runDigits,
    runMask,
    seriesEnd,
    signedOf,
    tableEnd,
    tablePartBytes,
    tableRows,
    tableStart,
    typeTests,
    type BitMeaning,
    type MethodTableBits,
    type MethodTableLayout,
    type MethodTablePart,
    type RuntimeType,
    type TableRow,
} from './method-table';
import { runtimeTypePlace, typePlace } from './places';
import './header-word.css';
import './method-table.css';

type PartKind = MethodTablePart['kind'];

/** Which runtime's definition of the table the bytes are read with, in words. */
export const FORMAT_WORDS: Readonly<Record<MethodTableLayout['format'], string>> = {
    framework: '.NET Framework 4',
    core1: '.NET Core 1.x',
    core20: '.NET Core 2.0',
    core21: '.NET Core 2.1 and 2.2',
    core3: '.NET Core 3.x',
    net5: '.NET 5',
    net6: '.NET 6',
    net7: '.NET 7',
    net8: '.NET 8',
    net9: '.NET 9',
    net10: '.NET 10',
    net11: '.NET 11',
};

/** What the category bits say the type is. */
const CATEGORY_WORDS: Readonly<Record<MethodTableLayout['category'], string>> = {
    class: 'a class, a delegate or a string',
    'marshal-by-ref': 'a class that derives from MarshalByRefObject',
    contextful: 'a class that derives from ContextBoundObject',
    'value-type': 'a struct',
    nullable: 'Nullable<T>, a struct the runtime boxes as its value or as null',
    'primitive-value-type': 'an enum',
    'true-primitive': 'a primitive: bool, char, an integer of 1 to 8 bytes, float, double, nint or nuint',
    array: 'an array with several dimensions, or one whose lower bound is not 0',
    'single-dimension-array': 'an array of one dimension from 0, as T[]',
    interface: 'an interface',
    'transparent-proxy': 'the transparent proxy of remoting',
    'async-pin': 'the async pin of overlapped I/O',
    other: 'a value the runtime does not use',
};

/** A part's plain name, as the map names it in the plain view; the expert view names it as the runtime's source does. */
const PART_NAMES: Readonly<Record<PartKind, string>> = {
    'gc-series-size': 'Series size',
    'gc-series-offset': 'Series start',
    'gc-repeating-run': 'References, then bytes to skip',
    'gc-series-count': 'Series count',
    flags: 'Flags',
    'base-size': 'Base size',
    flags2: 'More flags',
    token: 'Metadata row',
    'flags2-and-token': 'More flags and metadata row',
    'virtual-count': 'Virtual methods',
    'interface-count': 'Interfaces',
    parent: 'Base type',
    module: 'Module',
    'writeable-data': 'Writeable data',
    'auxiliary-data': 'Auxiliary data',
    'class-or-canonical': 'EEClass',
    'element-type': 'Element type',
    'per-instance-info': 'Generic dictionaries',
    'interface-map': 'Interface map',
    'optional-member': 'Optional member',
    unused: 'Unused slot',
    'nullable-value': 'Value field of Nullable<T>',
};

/** What a run of the flags' bits holds, plainly. */
const BIT_WORDS: Readonly<Record<BitMeaning, string>> = {
    unused: 'Not used',
    'component-size': 'The component size: the bytes of each element, or of each character of a string',
    'has-component-size': 'Has a component size: an array or a string, whose size grows with its length',
    'com-object': 'A COM object type',
    'contains-generic-variables': 'An open generic type, which has no instances',
    collectible: 'Collectible: its assembly can be unloaded',
    'critical-finalizer': 'Its finalizer is critical (CriticalFinalizerObject): it runs after the others',
    'com-interop-data': 'Has optional data for COM interop',
    'type-equivalence': 'Can be equivalent to a COM type',
    'contains-pointers': 'Its objects hold references: the garbage collector’s descriptor is in front of the table',
    'indirect-parent': 'The base type pointer leads to a cell that holds the base type',
    castable: 'Implements ICastable',
    'dynamic-interface-castable': 'Implements IDynamicInterfaceCastable',
    'tracked-reference-with-finalizer': 'A type the garbage collector tracks for a tracked reference (Objective-C interop)',
    'marshalable-or-guid-info': 'P/Invoke can marshal it, or, for an interface, it has COM GUID data',
    'requires-align8': 'Its objects need 8-byte alignment',
    finalizer: 'Has a finalizer: the runtime registers each new object for finalization',
    category: 'The category: what kind of type it is',
    generics: 'Generic: definition, instantiation or one shared by reference types',
    statics: 'How the runtime keeps its statics',
    'not-in-preferred-module': 'Outside the module NGen preferred for it',
    'context-static': 'Has a thread-static field kept per context',
    'remoting-data': 'Has optional data for remoting serialization',
    variance: 'A generic instantiation with a covariant or contravariant parameter',
    'default-constructor': 'Has a constructor without parameters',
    'precise-class-constructor': 'It or a base type lacks beforefieldinit: their static constructors run exactly when the type is first used',
    'homogeneous-float-aggregate': 'A struct of up to four floating-point fields of one type, passed in floating-point registers (ARM)',
    'register-passed-struct': 'A struct passed in registers (x64 Linux and macOS)',
    'by-ref-like': 'A ref struct, which lives only on the stack',
    'boxed-statics': 'Has a static field of a struct type, which the runtime keeps in a box',
    'boxed-thread-statics': 'Has a thread-static field of a struct type, which the runtime keeps in a box',
    'per-instance-info': 'Has generic dictionaries, which hold its type arguments',
    'interface-map': 'Has an interface map',
    'dispatch-map': 'Has a dispatch map: which method implements each interface method',
    'non-virtual-slots': 'Has slots for methods that are not virtual',
    'module-override': 'Defined by another module than the one that loaded it',
    zapped: 'Precompiled into an NGen image',
    'pre-restored': 'A precompiled table that needs no restore',
    'module-dependencies': 'Its module depends on other modules for it',
    'no-security-properties': 'Has no security properties',
    'dispatch-token-fat': 'Dispatches interface calls through wide tokens',
    'class-constructor': 'Has a static constructor',
    'ccw-template': 'Has a COM callable wrapper template',
    'single-non-virtual-slot': 'Has one slot for methods that are not virtual',
    'equivalent-or-forwarded-structs': 'Its methods’ signatures have type-equivalent or forwarded structs',
    'intrinsic-type': 'A type the JIT compiler knows, such as a vector type',
    'virtual-static-methods': 'Has static virtual methods, or implements an interface that has them',
    'dynamic-statics': 'Has static fields: a DynamicStaticsInfo, which leads to them, sits just before its auxiliary data',
    token: 'The row of its definition in its module’s metadata',
    'nullable-value-size': 'The size of its value field',
    'nullable-value-offset': 'The offset of its value field in the struct',
};

/** Bits 5–4 of the low flags of a generic type (GenericsMask). */
const GENERICS = [
    'not generic',
    'an instantiation over its exact type arguments',
    'an instantiation shared by reference types (over __Canon)',
    'the definition',
];

/** Bits 2–1 of the low flags (StaticsMask). */
const STATICS = [
    'statics laid out when it loads',
    'dynamic statics (edit and continue, Reflection.Emit)',
    'generic statics',
    'generic statics across modules (NGen)',
];

/** What fills a part: a number or flags, an address, the garbage collector's descriptor, or nothing. */
type Fill = 'runtime' | 'value' | 'reference' | 'padding';

const FILL_WORDS: Readonly<Record<Fill, string>> = {
    runtime: 'The garbage collector’s descriptor, in front of the table',
    value: 'Numbers and flags',
    reference: 'Addresses of other runtime data',
    padding: 'A slot this type does not use',
};

const POINTERS: ReadonlySet<PartKind> = new Set([
    'parent',
    'module',
    'writeable-data',
    'auxiliary-data',
    'class-or-canonical',
    'element-type',
    'per-instance-info',
    'interface-map',
    'optional-member',
]);

function fillOf(part: MethodTablePart): Fill {
    if (part.kind.startsWith('gc-')) {
        return 'runtime';
    }

    if (part.kind === 'unused') {
        return 'padding';
    }

    return POINTERS.has(part.kind) ? 'reference' : 'value';
}

/** The optional members a table can have after its fixed part, by the runtime's name. */
const OPTIONAL_NAMES: Readonly<Record<string, string>> = {
    m_pDispatchMap: 'Dispatch map',
    m_pNonVirtualSlots: 'Non-virtual slots',
    m_pModuleOverride: 'Module override',
};

/** A part's name: the runtime's member in the expert view, in words in the plain one. */
function partTitle(part: MethodTablePart, expert: boolean): string {
    if (expert) {
        return part.member;
    }

    if (part.kind === 'optional-member') {
        return OPTIONAL_NAMES[part.member] ?? PART_NAMES[part.kind];
    }

    return part.kind === 'class-or-canonical' && part.member === 'm_pCanonMT' ? 'Canonical method table' : PART_NAMES[part.kind];
}

/** Who points to the table: every object of a class, each box of a struct; none for a type that has no objects. */
function pointedBy(layout: MethodTableLayout): string {
    const tests = typeTests(layout);
    if (tests.interface) {
        return 'which no object points to: an interface has no objects of its own';
    }

    if (tests.byRefLike) {
        return 'which no object points to: a ref struct is never boxed';
    }

    if (tests.nullable) {
        return 'which no object points to: a boxed Nullable is a box of its value’s type';
    }

    if (bitsOf(layout, 'contains-generic-variables')?.run.value === 1) {
        return 'which no object points to: an open generic type has no instances';
    }

    return tests.valueType ? 'which each box of it points to' : 'which every object of it points to';
}

/** The parts whose number is a count or a size, which the byte order gives in decimal too. */
const DECIMAL: ReadonlySet<PartKind> = new Set(['base-size', 'virtual-count', 'interface-count', 'gc-series-count', 'gc-series-size', 'gc-series-offset']);

/** What an optional member after the fixed part holds, by the runtime's name. */
const OPTIONAL_WORDS: Readonly<Record<string, string>> = {
    m_pDispatchMap: 'Where its dispatch map is: for each interface method it implements, the slot of the method that implements it',
    m_pNonVirtualSlots: 'Where the slots of its methods that are not virtual are, apart from the virtual table',
    m_pModuleOverride: 'The module that defines the type, when another module loaded it',
};

/** A count that can be negative, with a minus sign rather than a hyphen. */
const minus = (n: number): string => (n < 0 ? `−${count(-n)}` : count(n));

/** The low bits of the EEClass slot that tell it leads to a method table, which an EEClass's address has clear. */
function canonicalTag(layout: MethodTableLayout, part: MethodTablePart): { readonly bits: string; readonly cell: boolean } {
    if (!TWO_TAG_BITS.has(layout.format)) {
        return { bits: 'Its lowest bit is set', cell: false };
    }

    const cell = (BigInt(part.value ?? '0') & 3n) === 3n;
    return { bits: `Its lowest two bits are ${cell ? '11' : '10'}`, cell };
}

/** The runtimes that tag the EEClass slot with two bits (UNION_MASK 3) rather than one (from .NET 7). */
const TWO_TAG_BITS: ReadonlySet<MethodTableLayout['format']> = new Set(['framework', 'core1', 'core20', 'core21', 'core3', 'net5', 'net6']);

/**
 * A type's method table as the dump holds it, byte by byte: the garbage collector's descriptor in front of it, the fixed
 * part every table starts with, each part named beside its bytes and described when chosen, its flags bit by bit; then
 * the tests the runtime makes on the flags to tell what the type is, and where its objects hold references.
 */
export function MethodTableMemory({ type }: { type: RuntimeType }) {
    const expert = useExpert();
    const layout = type.layout;
    const [chosen, setChosen] = useState(() => Math.max(0, layout?.parts.findIndex((p) => p.kind === 'flags') ?? 0));
    const [bit, setBit] = useState<number | null>(null);
    if (layout === null) {
        return (
            <section aria-labelledby="method-table-bytes">
                <h3 id="method-table-bytes">The method table in memory</h3>
                <p className="small mute">Not shown: the dump lacks the method table’s bytes.</p>
            </section>
        );
    }

    const choose = (index: number) => {
        setChosen(index);
        setBit(null);
    };
    const part = layout.parts[chosen];
    const marked = part !== undefined && bit !== null ? part.offset + Math.floor(bit / 8) : null;
    const used = new Set(layout.parts.map(fillOf));
    return (
        <section aria-labelledby="method-table-bytes" className="layout">
            <h3 id="method-table-bytes">The method table in memory</h3>
            <p className="layout-intro">
                The bytes the runtime keeps for the type at <span className="mono">{type.methodTable}</span>, {pointedBy(layout)}. First the fixed part every
                method table starts with, read as {FORMAT_WORDS[layout.format]} lays it out
                {layout.format === 'net11' && ', the latest layout DumpMiner knows'}
                {layout.gcDescriptor !== null && ', and in front of it the garbage collector’s descriptor of where its objects hold references'}. The slots of
                its methods follow the fixed part; the table of slots below lists them.
                {!layout.formatKnown && ' The dump does not tell the runtime’s version, so the bytes are read as the latest runtime lays them out.'}
            </p>
            <ul className="layout-legend" aria-label="Colors of the map">
                {(['runtime', 'value', 'reference', 'padding'] as const)
                    .filter((fill) => used.has(fill))
                    .map((fill) => (
                        <li key={fill}>
                            <span className={`layout-swatch fill-${fill}`} aria-hidden="true" />
                            {FILL_WORDS[fill]}
                        </li>
                    ))}
            </ul>
            <TableMap layout={layout} rows={tableRows(layout)} chosen={chosen} onChoose={choose} hex={expert} marked={marked} />
            {layout.bytes === null && <p className="small mute">The dump lacks these bytes, so the map shows where each part is, not what it holds.</p>}
            {part !== undefined && <TablePartDetail type={type} layout={layout} part={part} bit={bit} onBit={setBit} />}
            <TypeTestsTable type={type} layout={layout} />
            {layout.gcDescriptor !== null && <GcDescriptorPart type={type} layout={layout} />}
            {expert && <TableSos type={type} layout={layout} />}
        </section>
    );
}

/** The SOS commands that print the same: dumpmt, and the table's words from the descriptor's first to the fixed part's last. */
function TableSos({ type, layout }: { type: RuntimeType; layout: MethodTableLayout }) {
    const start = tableStart(layout);
    const words = (tableEnd(layout) - start) / layout.pointerSize;
    const read = layout.pointerSize === 8 ? 'dq' : 'dd';
    return (
        <Sos
            commands={[`dumpmt ${type.methodTable}`, `${read} -c ${String(words)} ${addressPlus(type.methodTable, start)}`]}
            note={`dotnet-dump runs ${read} as written; in WinDbg and cdb: ${read} ${addressPlus(type.methodTable, start)} L0n${String(words)}.`}
        />
    );
}

/**
 * The table's bytes, a pointer's bytes to a row, with the offset of each row from the table's address and the parts
 * that start in it. The parts are one list to the keyboard, as in an object's layout.
 */
function TableMap({
    layout,
    rows,
    chosen,
    onChoose,
    hex,
    marked,
}: {
    layout: MethodTableLayout;
    rows: readonly TableRow[];
    chosen: number;
    onChoose: (part: number) => void;
    hex: boolean;
    /** The byte of the chosen bit. */
    marked: number | null;
}) {
    const expert = useExpert();
    const list = useRef<HTMLDivElement>(null);
    const move = (event: KeyboardEvent) => {
        const last = layout.parts.length - 1;
        const next =
            event.key === 'ArrowDown' || event.key === 'ArrowRight'
                ? Math.min(last, chosen + 1)
                : event.key === 'ArrowUp' || event.key === 'ArrowLeft'
                  ? Math.max(0, chosen - 1)
                  : event.key === 'Home'
                    ? 0
                    : event.key === 'End'
                      ? last
                      : null;
        if (next === null) {
            return;
        }

        event.preventDefault();
        onChoose(next);
        list.current?.querySelector<HTMLElement>(`[data-part="${String(next)}"]`)?.focus();
    };

    return (
        <div
            className="layout-map"
            role="listbox"
            aria-label="Parts of the method table, in address order"
            aria-orientation="vertical"
            ref={list}
            onKeyDown={move}
        >
            {rows.map((row) => (
                <div className="layout-row" role="presentation" key={row.offset}>
                    <span className="layout-offset mono" aria-hidden="true">
                        {offsetText(row.offset, hex)}
                    </span>
                    <span className="layout-bytes mono" aria-hidden="true">
                        {row.cells.map((cell) => {
                            const part = layout.parts[cell.part];
                            return (
                                <span
                                    key={cell.offset}
                                    className={[
                                        'layout-byte',
                                        `fill-${part === undefined ? 'padding' : fillOf(part)}`,
                                        cell.starts ? 'starts' : '',
                                        cell.part === chosen ? 'chosen' : '',
                                        cell.offset === marked ? 'marked' : '',
                                    ]
                                        .filter((c) => c !== '')
                                        .join(' ')}
                                    onClick={() => cell.part >= 0 && onChoose(cell.part)}
                                >
                                    {cell.byte ?? '··'}
                                </span>
                            );
                        })}
                    </span>
                    <span className="layout-names">
                        {layout.parts.flatMap((part, index) =>
                            part.offset >= row.offset && part.offset < row.offset + layout.pointerSize
                                ? [
                                      <span
                                          key={index}
                                          role="option"
                                          aria-selected={index === chosen}
                                          aria-label={`${partTitle(part, expert)}: ${rangeText(part, expert)}, ${plural(part.size, 'byte')}`}
                                          tabIndex={index === chosen ? 0 : -1}
                                          data-part={index}
                                          className={`layout-name fill-${fillOf(part)}${index === chosen ? ' chosen' : ''}`}
                                          onClick={() => onChoose(index)}
                                      >
                                          {partTitle(part, expert)}
                                      </span>,
                                  ]
                                : [],
                        )}
                        {row.offset === 0 && (
                            <span className="layout-note mute" aria-hidden="true">
                                ← the method table’s address
                            </span>
                        )}
                    </span>
                </div>
            ))}
        </div>
    );
}

/** Where a part is: from its first byte to its last, from the table's address. */
const rangeText = (part: MethodTablePart, hex: boolean): string =>
    part.size === 1 ? `byte ${offsetText(part.offset, hex)}` : `bytes ${offsetText(part.offset, hex)} to ${offsetText(part.offset + part.size - 1, hex)}`;

/** The part chosen: where it is, its bytes, what it holds, its number in both byte orders, and its bits. */
function TablePartDetail({
    type,
    layout,
    part,
    bit,
    onBit,
}: {
    type: RuntimeType;
    layout: MethodTableLayout;
    part: MethodTablePart;
    bit: number | null;
    onBit: (bit: number | null) => void;
}) {
    const expert = useExpert();
    const bytes = tablePartBytes(layout, part);
    const title = partTitle(part, expert);
    const signed = part.kind === 'gc-series-count' || part.kind === 'gc-series-size';
    return (
        <section className="layout-detail" aria-labelledby="method-table-part">
            <h4 id="method-table-part">
                <span className={expert ? 'mono' : undefined}>{title}</span>
                {!expert && <span className="small mute mono"> {part.member}</span>}
            </h4>
            <p className="small mute">
                {rangeText(part, expert)} from the method table’s address, {plural(part.size, 'byte')}
                {expert && (
                    <>
                        , at <span className="mono">{addressPlus(type.methodTable, part.offset)}</span>
                    </>
                )}
                {bytes !== null && (
                    <>
                        : <span className="mono nowrap">{bytes.join(' ')}</span>
                    </>
                )}
            </p>
            <PartMeaning type={type} layout={layout} part={part} />
            {bytes !== null && [2, 4, 8].includes(part.size) && (
                <ByteOrder
                    bytes={bytes}
                    offset={part.offset}
                    hex={expert}
                    explain={part.kind === 'flags'}
                    decimal={DECIMAL.has(part.kind)}
                    signed={signed}
                    marked={bit === null ? null : Math.floor(bit / 8)}
                    label={`The bytes of ${title}, in memory and as a number`}
                />
            )}
            {part.bits !== null && part.value !== null && <PartBits layout={layout} part={part} bit={bit} onBit={onBit} />}
        </section>
    );
}

/** A pointer that leads to a type: a link to what the runtime keeps of it. */
function TypeTarget({ part }: { part: MethodTablePart }) {
    const address = part.target ?? part.value;
    if (address === null || BigInt(address) === 0n) {
        return null;
    }

    return (
        <PlaceLink to={runtimeTypePlace(address)} mono>
            {part.targetName ?? address}
        </PlaceLink>
    );
}

/** What a part's bytes mean, with the number they hold. */
function PartMeaning({ type, layout, part }: { type: RuntimeType; layout: MethodTableLayout; part: MethodTablePart }): ReactNode {
    const expert = useExpert();
    const n = partNumber(part);
    const zero = part.value !== null && BigInt(part.value) === 0n;
    const tests = typeTests(layout);
    const ptr = layout.pointerSize;
    switch (part.kind) {
        case 'gc-series-count': {
            const signed = signedOf(part) ?? 0;
            return signed < 0 ? (
                <p>
                    {minus(signed)}: negative, so the series repeat for each element of the array, {plural(-signed, 'run')} of references in each. The garbage
                    collector reads this number right in front of the method table: the descriptor grows down from here.
                </p>
            ) : (
                <p>
                    {plural(signed, 'series', 'series')} of references in each object. The garbage collector reads this number right in front of the method
                    table, then the series below it, each a size and a start: the descriptor grows down from here.
                </p>
            );
        }
        case 'gc-series-size': {
            const stored = signedOf(part) ?? 0;
            const base = baseSizeOf(layout);
            return tests.componentSize !== null ? (
                <p>
                    {minus(stored)}: the garbage collector adds the object’s size to it. An array’s size grows with its length, so the series runs to the end of
                    its elements, whatever their number.
                </p>
            ) : (
                <p>
                    {minus(stored)}: the series’ size less the object’s size, so the garbage collector adds the size back: {minus(stored)} + {count(base ?? 0)}{' '}
                    = {plural(stored + (base ?? 0), 'byte')}, {plural((stored + (base ?? 0)) / ptr, 'reference')}. The same rule makes an array’s series run to
                    its last element, whatever its length.
                </p>
            );
        }
        case 'gc-series-offset':
            return (
                <p>
                    {offsetText(n ?? 0, false)}: where the series’ first reference is, from an object’s address
                    {layout.gcDescriptor?.repeats === true && ', in its first element'}.
                </p>
            );
        case 'gc-repeating-run': {
            const value = BigInt(part.value ?? '0');
            const half = BigInt(part.size * 4);
            const refs = Number(value & ((1n << half) - 1n));
            const skip = Number(value >> half);
            return (
                <p>
                    Two numbers of {plural(part.size / 2, 'byte')}: in the lower half, {plural(refs, 'reference')} one after another; in the upper half,{' '}
                    {plural(skip, 'byte')} to skip after them, the rest of the element, to the next element’s first reference.
                </p>
            );
        }
        case 'flags':
            return (
                <p>
                    The flags the runtime and the garbage collector test on every object of the type: whether it is an array or a string, a struct or an
                    interface, whether its objects hold references or need finalizing.
                    {tests.componentSize !== null &&
                        ` Its lowest 16 bits are not flags here: they hold the component size, ${plural(tests.componentSize, 'byte')}.`}
                    {tests.componentSize !== null &&
                        expert &&
                        ' The runtime answers a test of those flags from a constant instead, enum_flag_StringArrayValues.'}{' '}
                    Bit by bit below.
                </p>
            );
        case 'base-size':
            return <BaseSizeMeaning type={type} layout={layout} n={n} />;
        case 'flags2':
            return <p>More flags, which the runtime reads less often: among others, which optional members the table has. Bit by bit below.</p>;
        case 'token':
            return n === null ? null : n === 0xffff ? <TokenOverflow /> : <TokenWords row={n} />;
        case 'flags2-and-token':
            return (
                <p>
                    One word for two things: more flags in its lowest 8 bits, and in the 24 above them the row of the type’s definition in its module’s metadata
                    {bitsOf(layout, 'token') !== null && (
                        <>
                            , <TokenWords row={bitsOf(layout, 'token')?.run.value ?? 0} inline />
                        </>
                    )}
                    . Before .NET 9 they were two numbers of 16 bits.
                </p>
            );
        case 'virtual-count':
            return n === null ? null : <p>{plural(n, 'virtual method')}, its base types’ included: the first slots of its methods, its virtual table.</p>;
        case 'interface-count':
            return n === null ? null : <p>{plural(n, 'interface')} in its interface map, those its base types implement included.</p>;
        case 'parent':
            return zero ? (
                <p>Zero: the type has no base type, as System.Object and interfaces.</p>
            ) : (
                <p>
                    The method table of its base type: <TypeTarget part={part} />.
                    {part.target !== null && ' This pointer leads to a cell that holds it: the base type is in another module (an NGen image).'} The runtime
                    walks these pointers to test a cast to a class.
                </p>
            );
        case 'module':
            return (
                <p>
                    The module that {layout.format === 'net9' || layout.format === 'net10' || layout.format === 'net11' ? 'defines' : 'loaded'} the type
                    {part.targetName !== null && (
                        <>
                            : <PlaceLink to={{ tab: 'modules', module: part.targetName }}>{part.targetName}</PlaceLink>
                        </>
                    )}
                    .
                    {part.target !== null && (
                        <>
                            {' '}
                            The slot holds its distance from the slot, not its address: the module is at <span className="mono">{part.target}</span>.
                        </>
                    )}
                </p>
            );
        case 'writeable-data':
            return (
                <p>
                    The data the runtime changes after it loads the type, such as its load state and its RuntimeType object: kept apart from the table, which it
                    no longer writes.
                </p>
            );
        case 'auxiliary-data':
            return (
                <p>
                    The data the runtime changes after it loads the type, such as whether its static constructor ran, and the loader module: kept apart from the
                    table, which it no longer writes.
                </p>
            );
        case 'class-or-canonical':
            return part.member === 'm_pCanonMT' ? (
                <p>
                    {canonicalTag(layout, part).bits}, so it is not an EEClass: it leads to the canonical method table, the instantiation over __Canon whose
                    EEClass and code every instantiation over reference types shares: <TypeTarget part={part} />.
                    {canonicalTag(layout, part).cell && ' The slot leads to a cell in another module, an NGen image, that holds that table’s address.'}
                </p>
            ) : (
                <p>
                    The type’s EEClass: what the runtime reads rarely, such as its fields’ descriptions and its metadata attributes, kept apart so that the
                    method table stays small{expert && type.eeClass === null && '. From .NET 9 the data access library no longer gives this address'}.
                </p>
            );
        case 'element-type':
            return (
                <p>
                    The type handle of its elements: <TypeTarget part={part} />. An array of structs holds the structs’ bytes; an array of references holds
                    addresses.
                </p>
            );
        case 'per-instance-info':
            return (
                <p>
                    Where its generic dictionaries are: the type arguments of each generic type in its hierarchy, which the code shared by reference types reads
                    at run time.
                </p>
            );
        case 'interface-map':
            return zero ? (
                <p>Zero: the type implements no interface.</p>
            ) : (
                <p>Where its interface map starts: the method tables of the interfaces it implements, listed below.</p>
            );
        case 'optional-member':
            return (
                <p>
                    {OPTIONAL_WORDS[part.member] ?? <span className="mono">{part.member}</span>}: an optional member, in this slot because the flags say the
                    type has it.
                </p>
            );
        case 'unused':
            return (
                <p>This type does not use the slot. An array keeps its element type here, a generic type its dictionaries, other types their interface map.</p>
            );
        case 'nullable-value': {
            const size = bitsOf(layout, 'nullable-value-size')?.run.value;
            const offset = bitsOf(layout, 'nullable-value-offset')?.run.value;
            return (
                <p>
                    In the interface map’s place, two numbers that box and unbox a Nullable without reading its fields: its value field takes{' '}
                    {plural(size ?? 0, 'byte')}, at offset {String(offset ?? 0)} in the struct, after its hasValue bool.
                </p>
            );
        }
        default:
            return null;
    }
}

/** m_wToken at its largest: before .NET 9 a row that does not fit in 16 bits is kept elsewhere. */
function TokenOverflow() {
    return (
        <p>
            0xFFFF, METHODTABLE_TOKEN_OVERFLOW: the row of the type’s definition does not fit in these 16 bits, so the runtime keeps it elsewhere. From .NET 9
            the row has 24 bits.
        </p>
    );
}

/** The row of a type's definition and the token it makes, TypeDef's table being 0x02. */
function TokenWords({ row, inline = false }: { row: number; inline?: boolean }) {
    const token = `0x${(0x02000000 + row).toString(16).padStart(8, '0')}`;
    const words =
        row === 0 ? (
            'row 0: the type has no definition of its own in metadata, as an array'
        ) : (
            <>
                row {count(row)} of its TypeDef table, so its token is <span className="mono">{token}</span>
            </>
        );
    return inline ? words : <p>The row of the type’s definition in its module’s metadata: {words}.</p>;
}

/** The base size of the table's objects, from its bytes. */
const baseSizeOf = (layout: MethodTableLayout): number | null => {
    const part = layout.parts.find((p) => p.kind === 'base-size');
    return part === undefined ? null : partNumber(part);
};

/** What the base size counts, and how an object's size follows from it. */
function BaseSizeMeaning({ type, layout, n }: { type: RuntimeType; layout: MethodTableLayout; n: number | null }) {
    const tests = typeTests(layout);
    const ptr = layout.pointerSize;
    if (n === null) {
        return null;
    }

    if (tests.interface) {
        return <p>{plural(n, 'byte')}: an interface has no objects of its own, so nothing is allocated by this size.</p>;
    }

    const pieces = baseSizePieces(type, layout, n);
    return (
        <>
            <p>
                {plural(n, 'byte')}: what a new object of the type takes, its header slot and method table pointer included
                {tests.componentSize !== null
                    ? `, before its ${tests.string ? 'characters' : 'elements'}. An object takes ${String(n)} + length × ${String(tests.componentSize)} bytes, rounded up to a multiple of ${String(ptr)}.`
                    : tests.valueType
                      ? tests.byRefLike
                          ? '. For a struct this is the size of a box, which the runtime never makes of a ref struct: in a local or in a field of another ref struct it takes only its own bytes, below.'
                          : tests.nullable
                            ? '. For a struct this is the size of a box, which the runtime never makes of a Nullable: stored in a field or an array, it takes only its own bytes, below.'
                            : '. For a struct this is the size of its box on the heap: stored in a field or an array, it takes only its own bytes, below.'
                      : '. Every object of the type has this size.'}
            </p>
            {pieces.length > 0 && (
                <p className="small">
                    {String(n)} = {pieces.map((piece) => `${piece.name} ${String(piece.bytes)}`).join(' + ')}
                    {pieces.at(-1)?.name === 'empty' && ': no object takes less than 3 pointers'}.
                </p>
            )}
            {n !== type.baseSize && (
                <p className="small">
                    SOS’s dumpmt and ClrMD give {count(type.baseSize)}
                    {tests.string && ': the runtime’s data access library subtracts the 2 bytes of the null character'}.
                </p>
            )}
        </>
    );
}

/** What a base size counts, piece by piece: the header slot and the method table pointer, then what the type adds. */
export function baseSizePieces(type: RuntimeType, layout: MethodTableLayout, n: number): { readonly name: string; readonly bytes: number }[] {
    const tests = typeTests(layout);
    const ptr = layout.pointerSize;
    const rest = n - 2 * ptr;
    if (tests.interface || rest < 0) {
        return [];
    }

    const pieces = [
        { name: 'header slot', bytes: ptr },
        { name: 'method table pointer', bytes: ptr },
    ];
    if (tests.string) {
        return rest === 6 ? [...pieces, { name: 'length', bytes: 4 }, { name: 'null character', bytes: 2 }] : [];
    }

    if (tests.array) {
        const padding = ptr - 4;
        const bounds = rest - 4 - padding;
        return [
            ...pieces,
            { name: 'length', bytes: 4 },
            ...(padding > 0 ? [{ name: 'padding', bytes: padding }] : []),
            ...(bounds > 0 ? [{ name: 'lengths and lower bounds of its dimensions', bytes: bounds }] : []),
        ];
    }

    const size = type.struct?.size ?? null;
    if (tests.valueType && size !== null && size <= rest) {
        return [...pieces, { name: 'the struct', bytes: size }, ...(rest > size ? [{ name: 'padding', bytes: rest - size }] : [])];
    }

    if (!tests.valueType && type.instanceFields === 0 && rest === ptr) {
        return [...pieces, { name: 'empty', bytes: rest }];
    }

    return [...pieces, { name: tests.valueType ? 'the struct, with padding' : 'its fields, with padding', bytes: rest }];
}

/** A part's bits: a strip of its bits under its bytes for a word of 4 bytes or fewer, and the runs in a table. */
function PartBits({ layout, part, bit, onBit }: { layout: MethodTableLayout; part: MethodTablePart; bit: number | null; onBit: (bit: number | null) => void }) {
    const expert = useExpert();
    const bits = part.bits ?? [];
    const value = part.value ?? '0x0';
    const run = bit === null ? undefined : runAt(bits, bit);
    const strip = part.size <= 4;
    // The plain view lists the runs that say something here, the expert view every run; either can show the other.
    const [every, setEvery] = useState(false);
    const telling = (r: MethodTableBits) => r.value !== 0 || r.meaning === 'category' || r.meaning === 'component-size' || r === run;
    const all = expert !== every;
    const rows = all ? bits : bits.filter(telling);
    const hidden = bits.length - bits.filter(telling).length;
    return (
        <>
            {strip && (
                <>
                    <p>
                        Its {part.size * 8} bits, highest first, under the byte each one is in; the shading changes where one run of bits ends and the next
                        begins. Choose a bit to see its mask and what its run says.
                    </p>
                    <FlagStrip part={part} bits={bits} value={value} bit={bit} onBit={onBit} />
                    <div aria-live="polite">{bit !== null && run !== undefined && <FlagDetail layout={layout} part={part} run={run} bit={bit} />}</div>
                </>
            )}
            <div className="table-wrap" role="region" aria-label={`Bits of ${part.member}`} tabIndex={0}>
                <table className="changes explore-table layout-bits">
                    <caption className="small mute">
                        {all
                            ? 'Bits from the highest'
                            : `The bits that are set, with the category${bits.some((r) => r.meaning === 'component-size') ? ' and the component size' : ''}, from the highest`}
                        , as {FORMAT_WORDS[layout.format]} defines them
                    </caption>
                    <thead>
                        <tr>
                            <th scope="col">Bits</th>
                            <th scope="col">Value</th>
                            <th scope="col">Holds</th>
                            {expert && <th scope="col">In methodtable.h</th>}
                        </tr>
                    </thead>
                    <tbody>
                        {rows.map((r) => (
                            <tr
                                key={r.high}
                                className={[r.value !== 0 ? 'set' : '', r === run ? 'chosen' : ''].filter((c) => c !== '').join(' ') || undefined}
                                onClick={strip ? () => onBit(r.high) : undefined}
                            >
                                <th scope="row" className="mono num">
                                    {r.high === r.low ? String(r.high) : `${String(r.high)}–${String(r.low)}`}
                                </th>
                                <td className="mono">{r.high - r.low < 8 ? <Digits run={r} /> : `0x${r.value.toString(16)}`}</td>
                                <td>
                                    {BIT_WORDS[r.meaning]}
                                    <RunValue layout={layout} run={r} />
                                </td>
                                {expert && (
                                    <td className="mono small">
                                        {r.name !== null && (
                                            <>
                                                {r.name}
                                                <br />
                                            </>
                                        )}
                                        {runMask(r, part.size)}
                                        {r.high > r.low && r.low > 0 && `, >> ${String(r.low)}`}
                                    </td>
                                )}
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
            {hidden > 0 && (
                <Button className="react-aria-Button link" onPress={() => setEvery(!every)}>
                    {all ? 'Show only the bits that are set' : `Show the ${plural(hidden, 'run')} of bits that are 0 too`}
                </Button>
            )}
        </>
    );
}

/** A run's bits, highest first, in fours from the lowest, each 1 marked as in the header word's table. */
function Digits({ run }: { run: MethodTableBits }) {
    const digits = runDigits(run);
    const groups: string[] = [];
    for (let end = digits.length; end > 0; end -= 4) {
        groups.unshift(digits.slice(Math.max(0, end - 4), end));
    }

    return (
        <span className="layout-cells" role="img" aria-label={`binary ${digits}`}>
            {groups.map((group, g) => (
                <span key={g} className="group">
                    {group.split('').map((digit, i) => (
                        <span key={i} className={digit === '1' ? 'bit one' : 'bit'}>
                            {digit}
                        </span>
                    ))}
                </span>
            ))}
        </span>
    );
}

/** What a run's number says, where it says more than its bits. */
function RunValue({ layout, run }: { layout: MethodTableLayout; run: MethodTableBits }): ReactNode {
    switch (run.meaning) {
        case 'unused':
            return null;
        case 'category':
            return <>: {CATEGORY_WORDS[layout.category]}.</>;
        case 'component-size':
            return <>: {plural(run.value, 'byte')}.</>;
        case 'token':
            return (
                <>
                    : <TokenWords row={run.value} inline />.
                </>
            );
        case 'generics':
            return <>: {GENERICS[run.value] ?? String(run.value)}.</>;
        case 'statics':
            return <>: {STATICS[run.value] ?? String(run.value)}.</>;
        case 'nullable-value-size':
            return <>: {plural(run.value, 'byte')}.</>;
        case 'nullable-value-offset':
            return <>: {String(run.value)}.</>;
        default:
            return run.high === run.low ? null : <>: {String(run.value)}.</>;
    }
}

/**
 * A word's bits, highest first, under the bytes they are in: the byte at the highest address holds the highest bits. The
 * bits are one list to the keyboard: the arrows move from bit to bit, and the bit reached is chosen.
 */
function FlagStrip({
    part,
    bits,
    value,
    bit,
    onBit,
}: {
    part: MethodTablePart;
    bits: readonly MethodTableBits[];
    value: string;
    bit: number | null;
    onBit: (bit: number | null) => void;
}) {
    const expert = useExpert();
    const strip = useRef<HTMLDivElement>(null);
    const top = part.size * 8 - 1;
    const current = bit ?? top;
    const move = (event: KeyboardEvent) => {
        const on = Number((event.target as HTMLElement).dataset.bit ?? current);
        if (event.key === 'Escape' && bit !== null) {
            event.preventDefault();
            onBit(null);
            return;
        }

        const next =
            event.key === 'ArrowRight'
                ? Math.max(0, on - 1)
                : event.key === 'ArrowLeft'
                  ? Math.min(top, on + 1)
                  : event.key === 'ArrowDown'
                    ? Math.max(0, on - 8)
                    : event.key === 'ArrowUp'
                      ? Math.min(top, on + 8)
                      : event.key === 'Home'
                        ? top
                        : event.key === 'End'
                          ? 0
                          : event.key === 'Enter' || event.key === ' '
                            ? on
                            : null;
        if (next === null) {
            return;
        }

        event.preventDefault();
        onBit(next);
        strip.current?.querySelector<HTMLElement>(`[data-bit="${String(next)}"]`)?.focus();
    };

    const bytes = Array.from({ length: part.size }, (_, i) => part.size - 1 - i);
    const byteOf = (index: number): string => ((BigInt(value) >> BigInt(index * 8)) & 0xffn).toString(16).padStart(2, '0');
    return (
        <div className="bit-strip mt-strip" role="listbox" aria-label={`Bits of ${part.member}, highest first`} ref={strip} onKeyDown={move}>
            {bytes.map((index) => (
                <div key={index} className="bit-strip-byte" role="group" aria-label={`Bits ${String(index * 8 + 7)} to ${String(index * 8)}`}>
                    <span className="bit-strip-label" aria-hidden="true">
                        <span>byte {offsetText(part.offset + index, expert)}</span>
                        <span className="mono">0x{byteOf(index)}</span>
                    </span>
                    <span className="bit-strip-bits">
                        {[7, 6, 5, 4, 3, 2, 1, 0].map((within) => {
                            const n = index * 8 + within;
                            const run = runAt(bits, n);
                            const order = run === undefined ? 0 : bits.indexOf(run);
                            const one = bitIn(value, n);
                            return (
                                <span
                                    key={n}
                                    role="option"
                                    aria-selected={n === bit}
                                    aria-label={
                                        run === undefined ? `Bit ${String(n)}: ${String(one)}` : `Bit ${String(n)}: ${String(one)}, ${BIT_WORDS[run.meaning]}`
                                    }
                                    tabIndex={n === current ? 0 : -1}
                                    data-bit={n}
                                    className={[
                                        'bit-cell',
                                        one === 1 ? 'one' : '',
                                        order % 2 === 1 ? 'alt' : '',
                                        n === run?.high && within !== 7 ? 'run-start' : '',
                                        bit !== null && run !== undefined && bit <= run.high && bit >= run.low ? 'in-run' : '',
                                        n === bit ? 'chosen' : '',
                                    ]
                                        .filter((c) => c !== '')
                                        .join(' ')}
                                    onClick={() => onBit(n)}
                                    data-value={one}
                                />
                            );
                        })}
                    </span>
                </div>
            ))}
        </div>
    );
}

/** The bit chosen: its value and mask, the byte it lies in, and what its run says. */
function FlagDetail({ layout, part, run, bit }: { layout: MethodTableLayout; part: MethodTablePart; run: MethodTableBits; bit: number }) {
    const expert = useExpert();
    const index = Math.floor(bit / 8);
    const within = bit % 8;
    const byte = Number((BigInt(part.value ?? '0') >> BigInt(index * 8)) & 0xffn);
    const digits = byte.toString(2).padStart(8, '0');
    const mask = `0x${(1n << BigInt(bit)).toString(16).padStart(part.size * 2, '0')}`;
    return (
        <div className="bit-detail">
            <p>
                <strong>Bit {bit}</strong> is {bitIn(part.value ?? '0', bit)}; its mask is <span className="mono">{mask}</span>. It is bit {within} of the byte
                at {offsetText(part.offset + index, expert)}, <span className="mono">0x{byte.toString(16).padStart(2, '0')}</span> ={' '}
                <span className="mono bit-detail-byte">
                    {digits.split('').map((digit, i) => (
                        <span key={i} className={[7 - i === within ? 'here' : '', i === 4 ? 'nibble' : ''].filter((c) => c !== '').join(' ') || undefined}>
                            {digit}
                        </span>
                    ))}
                </span>
                , as {bit} = 8 × {index} + {within}.
            </p>
            <p>
                {run.high > run.low && (
                    <>
                        It is one of bits {run.high}–{run.low}, <span className="mono">{runDigits(run)}</span>.{' '}
                    </>
                )}
                {BIT_WORDS[run.meaning]}
                <RunValue layout={layout} run={run} />
                {expert && run.name !== null && <span className="small mute mono"> {run.name}</span>}
            </p>
        </div>
    );
}

/**
 * The tests the runtime makes on the flags to tell what the type is, each with the bits it reads here and its answer: how
 * the garbage collector knows an object's size, and the runtime an array, a string, a struct or an interface.
 */
function TypeTestsTable({ type, layout }: { type: RuntimeType; layout: MethodTableLayout }) {
    const expert = useExpert();
    const tests = typeTests(layout);
    const category = tests.category === null ? null : tests.category.toString(2).padStart(4, '0');
    const categoryName = bitsOf(layout, 'category')?.run.name ?? null;
    const yes = (answer: boolean) => (answer ? 'yes' : 'no');
    const rows: { question: string; test: ReactNode; source: string; answer: ReactNode }[] = [
        {
            question: 'Does its size grow with a length?',
            test: <>bit 31, HasComponentSize, is 1</>,
            source: 'GetFlag(enum_flag_HasComponentSize)\n(m_dwFlags & 0x80000000) != 0',
            answer:
                tests.componentSize === null ? (
                    tests.interface ? (
                        'no: an interface has no objects of its own'
                    ) : tests.valueType ? (
                        'no'
                    ) : (
                        'no: every object of it takes the base size'
                    )
                ) : (
                    <>
                        yes: an array or a string. The garbage collector reads its length after the method table pointer, and the component size in bits 15–0:{' '}
                        {plural(tests.componentSize, 'byte')} for each {tests.string ? 'character' : 'element'}
                    </>
                ),
        },
        {
            question: 'What kind of type is it?',
            test: <>bits 19–16, the category{category !== null && <> = {category}</>}</>,
            source: `GetFlag(enum_flag_Category_Mask)${categoryName === null ? '' : ` == ${categoryName}`}\n(m_dwFlags & 0x000F0000) >> 16`,
            answer: CATEGORY_WORDS[layout.category],
        },
        {
            question: 'Is it an array?',
            test: <>the category’s two high bits are 10</>,
            source: 'GetFlag(enum_flag_Category_Array_Mask) == enum_flag_Category_Array\n(m_dwFlags & 0x000C0000) == 0x00080000',
            answer: tests.array
                ? `yes${tests.singleDimension ? ', of one dimension from 0: bit 17 is 1' : ', with several dimensions or a lower bound: bit 17 is 0'}`
                : 'no',
        },
        {
            question: 'Is it a string?',
            test: tests.stringBySize ? <>it has a component size of 2 and is not an array</> : <>it has a component size and is not an array</>,
            source: tests.stringBySize ? 'HasComponentSize() && !IsArray() && RawGetComponentSize() == 2' : 'HasComponentSize() && !IsArray()',
            answer: yes(tests.string),
        },
        {
            question: 'Is it a struct?',
            test: <>the category’s two high bits are 01</>,
            source: 'GetFlag(enum_flag_Category_ValueType_Mask) == enum_flag_Category_ValueType\n(m_dwFlags & 0x000C0000) == 0x00040000',
            answer: !tests.valueType
                ? 'no'
                : tests.byRefLike
                  ? 'yes, a ref struct: it lives only on the stack, never on the heap'
                  : tests.nullable
                    ? 'yes, Nullable<T>: on the heap only its value is boxed, never the Nullable itself'
                    : 'yes: its objects on the heap are boxes, copies of a struct behind a header and a method table pointer',
        },
        {
            question: 'Is it an interface?',
            test: <>the category is 1100</>,
            source: 'GetFlag(enum_flag_Category_Mask) == enum_flag_Category_Interface\n(m_dwFlags & 0x000F0000) == 0x000C0000',
            answer: yes(tests.interface),
        },
    ];
    if (tests.containsPointers !== null) {
        const found = bitsOf(layout, 'contains-pointers');
        const name = found?.run.name ?? 'enum_flag_ContainsPointers';
        const collectible = bitsOf(layout, 'collectible')?.run.value === 1;
        rows.push({
            question: 'Must the garbage collector look inside its objects?',
            test: (
                <>
                    bit {found?.run.high ?? 24}, {name.replace(/^enum_flag_/, '')}, is 1
                </>
            ),
            source: `GetFlag(${name})\n(m_dwFlags & ${found === null ? '0x01000000' : runMask(found.run, 4)}) != 0`,
            answer: (
                <>
                    {tests.containsPointers ? 'yes: the descriptor in front of the method table says where its references are' : 'no: it holds no references'}
                    {collectible &&
                        '. The type is collectible, so the garbage collector also keeps its assembly’s LoaderAllocator alive from each object of it, references or not'}
                </>
            ),
        });
    }

    if (tests.finalizer !== null) {
        const found = bitsOf(layout, 'finalizer');
        rows.push({
            question: 'Must its objects be finalized?',
            test: <>bit {found?.run.high ?? 20}, HasFinalizer, is 1</>,
            source: `GetFlag(enum_flag_HasFinalizer)\n(m_dwFlags & ${found === null ? '0x00100000' : runMask(found.run, 4)}) != 0`,
            answer: tests.finalizer ? 'yes: the runtime registers each new object with the finalization queue' : 'no',
        });
    }

    return (
        <section aria-labelledby="type-tests">
            <h4 id="type-tests">How the runtime tells what the type is</h4>
            <p className="small">
                The runtime and the garbage collector see an object only as a method table pointer. They tell what it is from the flags, bits at fixed places of
                the first 4 bytes of its method table
                {type.componentSize > 0 || tests.componentSize !== null ? ', and its size from the base size and, for an array or a string, its length' : ''}.
            </p>
            <div className="table-wrap">
                <table className="changes explore-table">
                    <thead>
                        <tr>
                            <th scope="col">Question</th>
                            <th scope="col">The test</th>
                            {expert && <th scope="col">In methodtable.h</th>}
                            <th scope="col">Here</th>
                        </tr>
                    </thead>
                    <tbody>
                        {rows.map((row) => (
                            <tr key={row.question}>
                                <th scope="row">{row.question}</th>
                                <td>{row.test}</td>
                                {expert && <td className="mono small mt-source">{row.source}</td>}
                                <td>{row.answer}</td>
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
        </section>
    );
}

/** Where the type's objects hold references, run by run, as the garbage collector reads the descriptor. */
function GcDescriptorPart({ type, layout }: { type: RuntimeType; layout: MethodTableLayout }) {
    const descriptor = layout.gcDescriptor;
    if (descriptor === null) {
        return null;
    }

    const ptr = layout.pointerSize;
    const elementSize = typeTests(layout).componentSize;
    return (
        <section aria-labelledby="gc-descriptor">
            <h4 id="gc-descriptor">Where its objects hold references</h4>
            <p className="small">
                The garbage collector does not read a type’s fields: it reads this descriptor, in front of the method table, and follows each reference it
                lists. It reads the series from the one stored highest, nearest the method table.
            </p>
            <ul className="plain-list">
                {descriptor.series.map((series, i) => {
                    const end = seriesEnd(series);
                    if (descriptor.repeats) {
                        const refs = series.stored;
                        return (
                            <li key={i}>
                                In each element, from {offsetText(series.offset, false)} for the first element: {plural(refs, 'reference')}, then{' '}
                                {plural(series.skip ?? 0, 'byte')} skipped
                                {elementSize !== null && `, so the pattern repeats every ${plural(elementSize, 'byte')}, an element’s size`}.
                            </li>
                        );
                    }

                    return (
                        <li key={i}>
                            {end === null ? (
                                <>From {offsetText(series.offset, false)} to the end of the elements: every element is a reference.</>
                            ) : (
                                <>
                                    From {offsetText(series.offset, false)} to {offsetText(end - 1, false)}: {plural((series.size ?? 0) / ptr, 'reference')}
                                    {series.size !== null &&
                                        ` (stored as ${minus(series.stored)}: its ${plural(series.size, 'byte')} less the base size, ${count(series.size - series.stored)})`}
                                    .
                                </>
                            )}
                        </li>
                    );
                })}
            </ul>
            <p className="small">
                <PlaceLink to={typePlace(type.name)}>Its objects</PlaceLink> show these references in their memory layout.
            </p>
        </section>
    );
}
