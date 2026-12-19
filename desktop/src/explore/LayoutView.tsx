import { useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { LayoutPart, ObjectField, ObjectLayout, ObjectReport } from '../host/protocol';
import { count, plural } from '../report/format';
import { TypeName } from '../report/names';
import { Sos } from '../report/Evidence';
import { ByteOrder } from './ByteOrder';
import { MethodTableLink, ObjectLink, ThreadLink } from './links';
import { Value } from './ObjectView';
import { StructElementFields } from './StructLayoutView';
import { SyncBlockEntryView } from './SyncBlockView';
import {
    arrayBounds,
    binary,
    bitOf,
    codePoints,
    codePointText,
    codeUnit,
    elementIndexes,
    elementSize,
    headerBits,
    layoutEnd,
    layoutRows,
    littleEndian,
    maskText,
    offsetText,
    partAt,
    partBytes,
    runOf,
    shownBytes,
    indexText,
    unitAt,
    unitRange,
    type ArrayBounds,
    type HeaderBits,
    type HeaderBitKey,
    type LayoutRow,
} from './layout';

/** The most bytes the map draws; the engine sends no more. */
const MAX_BYTES = 512;

type Report = ObjectReport & { readonly layout: ObjectLayout };

/** What fills a part's bytes: the runtime's own, a value, a reference, or nothing (padding). */
type Fill = 'runtime' | 'value' | 'reference' | 'padding';

/**
 * How the object lies in memory, byte by byte, from its header word in front of it: a map of its bytes, each part named
 * beside them, and what the part chosen holds, the header word bit by bit.
 */
export function LayoutView({ report, at }: { report: Report; at?: number | undefined }) {
    const { layout } = report;
    const expert = useExpert();
    const shown = shownBytes(layout, MAX_BYTES);
    const rows = layoutRows(layout, shown);
    // The part a reference into the object points to is described first; otherwise the header word.
    const [chosen, setChosen] = useState(() => {
        const pointed = at === undefined ? -1 : partAt(layout, at);
        return Math.max(0, pointed >= 0 ? pointed : layout.parts.findIndex((p) => p.kind === 'header-word'));
    });
    // The map's first byte is the header slot's, a pointer in front of the object's address.
    const mapped = at !== undefined && at + layout.pointerSize >= 0 && at + layout.pointerSize < shown;
    const part = layout.parts[chosen];
    // The element or character of the part chosen that the description shows: the one a byte pressed is in, else the first.
    const [unit, setUnit] = useState(() => (at === undefined || part === undefined ? 0 : unitAt(part, at)));
    const choose = (index: number, offset?: number) => {
        const next = layout.parts[index];
        setChosen(index);
        setUnit(next === undefined || offset === undefined ? 0 : unitAt(next, offset));
    };
    const range = part === undefined ? null : unitRange(part, unit);
    // The bit of the header word chosen, whose byte the map and the byte order mark while the header word is described.
    const [bit, setBit] = useState<number | null>(null);
    const marked = part?.kind === 'header-word' && bit !== null ? part.offset + Math.floor(bit / 8) : null;
    const total = layoutEnd(layout) + layout.pointerSize;
    return (
        <section aria-labelledby="layout" className="layout">
            <h3 id="layout">{count(report.target?.size ?? total)} bytes, from the header slot</h3>
            {!expert && (
                <p className="layout-intro">
                    How the object lies in memory, byte by byte: what the runtime keeps with it, and where each of its parts is. Details gives the same values
                    in words and is the place to start; this view shows how .NET stores an object.
                </p>
            )}
            <p className="layout-intro">
                <Intro report={report} />
            </p>
            {at !== undefined && <Pointed report={report} at={at} mapped={mapped} />}
            <Legend layout={layout} report={report} pointed={mapped} />
            <ByteMap report={report} rows={rows} chosen={chosen} onChoose={choose} hex={expert} at={at} marked={marked} unit={range} />
            {shown < total && (
                <p className="small mute">
                    The map shows the first {count(shown)} of its {count(total)} bytes.
                </p>
            )}
            <Rounded report={report} />
            {layout.bytes === null && <p className="small mute">The dump lacks these bytes, so the map shows where each part is, not what it holds.</p>}
            {part !== undefined && <PartDetail report={report} part={part} bit={bit} onBit={setBit} unit={unit} onUnit={setUnit} />}
        </section>
    );
}

/** What the object is made of, in a few sentences. */
function Intro({ report }: { report: Report }) {
    const { layout, target } = report;
    const bits = layout.pointerSize * 8;
    const padding = layout.parts.filter((p) => p.kind === 'padding').reduce((sum, p) => sum + p.size, 0);
    const lead = `On ${String(bits)}-bit, they start with the header, ${plural(layout.pointerSize, 'byte')} in front of the object’s address: a reference to the object points at its method table pointer, not at its first byte`;
    const unused =
        padding > 0 ? ` ${padding === 1 ? 'One byte is' : `${count(padding)} of the bytes are`} padding: nothing uses ${padding === 1 ? 'it' : 'them'}.` : '';
    if (layout.boxed && target !== null) {
        return (
            <>
                {lead}. It is a boxed <TypeName type={target.type} />: a copy of a struct on the heap, behind a header and a method table pointer. Where a
                struct is stored in a field or an array, it is only its fields.{unused}
            </>
        );
    }

    if (report.elements !== null) {
        return (
            <>
                {lead}. An array keeps its length,{' '}
                {layout.parts.some((p) => p.kind === 'array-bounds') ? 'then the length and the lower bound of each dimension, ' : ''}then its elements one
                after another.{unused}
            </>
        );
    }

    if (report.text !== null) {
        return <>{lead}. A string keeps its length, then its characters in UTF-16 and a null character.</>;
    }

    return (
        <>
            {lead}. The runtime’s own bytes come first, then the fields, in the order the runtime chose.{unused}
        </>
    );
}

/**
 * The bytes the heap gives the object beyond its size: it rounds every object's size up, to a multiple of a pointer's
 * size on the small object heap and of 8 bytes on the large and pinned object heaps (Align in gcpriv.h), so the next
 * object starts there. Only an array's or a string's size can need it.
 */
function Rounded({ report }: { report: Report }) {
    const size = report.target?.size ?? null;
    const aligned = report.layout.alignedSize;
    if (size === null || aligned <= size) {
        return null;
    }

    return (
        <p className="small">
            The object is {plural(size, 'byte')}, header slot included. The heap rounds an object’s size up, here to {count(aligned)}: the next object, or free
            space, starts {plural(aligned - size, 'byte')} after this one’s last byte, and nothing uses {aligned - size === 1 ? 'that byte' : 'those bytes'}.
        </p>
    );
}

const FILL_WORDS: Readonly<Record<Fill, string>> = {
    runtime: 'The runtime’s own bytes',
    value: 'Values',
    reference: 'References',
    padding: 'Padding',
};

/**
 * Where a reference into the object points: the byte, the part it is in, and what such a reference is. A ref, an in, out
 * or ref argument and a span hold an address inside an object, which the garbage collector reports as an interior
 * pointer: it keeps the whole object alive, and moves the pointer with the object.
 */
function Pointed({ report, at, mapped }: { report: Report; at: number; mapped: boolean }) {
    const expert = useExpert();
    const part = report.layout.parts[partAt(report.layout, at)];
    const address = addressAt(report, at);
    const where = (
        <>
            {offsetText(at, expert)} from {part === undefined ? 'this object’s' : 'its'} address
            {address !== null && (
                <>
                    , at <span className="mono">{address}</span>
                </>
            )}
        </>
    );
    return (
        <p className="layout-pointed">
            {part === undefined ? (
                <>A reference points {where}, past its last part.</>
            ) : (
                <>
                    A reference points inside this object: {where}, in {pointedWords(report, part, at)}
                    {!mapped && ', beyond the bytes the map shows'}.
                </>
            )}{' '}
            A <span className="mono">ref</span> local or return, an <span className="mono">in</span>, <span className="mono">out</span> or{' '}
            <span className="mono">ref</span> argument, or a <span className="mono">Span&lt;T&gt;</span> holds an address like this, an interior pointer: the
            garbage collector keeps the whole object alive for it, and moves it with the object.
        </p>
    );
}

/** The part of the object a byte is in, as a sentence names it: its field, its element, its character. */
function pointedWords(report: Report, part: LayoutPart, at: number): ReactNode {
    switch (part.kind) {
        case 'field':
        case 'unlisted-struct':
            return (
                <>
                    its field <span className="mono">{part.field ?? ''}</span>
                </>
            );
        case 'elements':
            return `its element ${elementText(report, unitAt(part, at))}`;
        case 'characters':
            return `its character [${String(Math.floor((at - part.offset) / 2))}]`;
        case 'padding':
            return 'padding';
        default:
            return `its ${partTitle(report, part, false).toLowerCase()}`;
    }
}

/** The fills the map uses, named, the line under a struct's fields where the object holds one, and the byte a reference points to. */
function Legend({ layout, report, pointed }: { layout: ObjectLayout; report: Report; pointed: boolean }) {
    const used = new Set(layout.parts.map((p) => fillOf(p, report)));
    return (
        <ul className="layout-legend" aria-label="Colors of the map">
            {(['runtime', 'value', 'reference', 'padding'] as const)
                .filter((fill) => used.has(fill))
                .map((fill) => (
                    <li key={fill}>
                        <span className={`layout-swatch fill-${fill}`} aria-hidden="true" />
                        {FILL_WORDS[fill]}
                    </li>
                ))}
            {layout.parts.some(inStruct) && (
                <li>
                    <span className="layout-swatch in-struct" aria-hidden="true" />
                    Underlined: the fields of a struct the object holds, stored in the object itself
                </li>
            )}
            {pointed && (
                <li>
                    <span className="layout-swatch pointed" aria-hidden="true" />
                    Outlined: the byte the reference points to
                </li>
            )}
        </ul>
    );
}

/** Whether a part is a field of a struct held inline, named after the field that holds it: Where.X. */
const inStruct = (part: LayoutPart): boolean => part.kind === 'field' && part.field?.includes('.') === true;

/** The field a part is, from the object's fields. */
const fieldOf = (report: Report, part: LayoutPart): ObjectField | null => report.fields?.find((f) => f.name === part.field && f.offset === part.offset) ?? null;

/** What fills a part. */
function fillOf(part: LayoutPart, report: Report): Fill {
    switch (part.kind) {
        case 'padding':
            return 'padding';
        case 'field':
            return fieldOf(report, part)?.kind === 'reference' ? 'reference' : 'value';
        case 'unlisted-struct':
        case 'characters':
            return 'value';
        case 'elements':
            return report.elements?.items[0]?.kind === 'reference' ? 'reference' : 'value';
        default:
            return 'runtime';
    }
}

/**
 * The bytes, a pointer's bytes to a row, with the offset of each row and the parts that start in it. The parts are one
 * list to the keyboard: the arrows move between them, and the part reached is the one described below the map. A byte
 * pressed with the mouse chooses its part.
 */
function ByteMap({
    report,
    rows,
    chosen,
    onChoose,
    hex,
    at,
    marked,
    unit,
}: {
    report: Report;
    rows: readonly LayoutRow[];
    /** Chooses a part, and the element or character a byte pressed is in. */
    chosen: number;
    onChoose: (part: number, offset?: number) => void;
    hex: boolean;
    at: number | undefined;
    /** The byte of the header word's chosen bit. */
    marked: number | null;
    /** The bytes of the element or character chosen. */
    unit: { readonly start: number; readonly size: number } | null;
}) {
    const { layout } = report;
    const list = useRef<HTMLDivElement>(null);
    const startRow = new Map<number, number>();
    for (const [index, part] of layout.parts.entries()) {
        const row = rows.findIndex((r) => r.cells.some((c) => c.offset === part.offset));
        startRow.set(index, row === -1 ? rows.length : row);
    }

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

    const partsIn = (row: number) => layout.parts.flatMap((part, index) => (startRow.get(index) === row ? [{ part, index }] : []));
    const beyond = partsIn(rows.length);
    return (
        <div className="layout-map" role="listbox" aria-label="Parts of the object, in address order" aria-orientation="vertical" ref={list} onKeyDown={move}>
            {rows.map((row, r) => (
                <div className="layout-row" role="presentation" key={row.offset}>
                    <span className="layout-offset mono" aria-hidden="true">
                        {offsetText(row.offset, hex)}
                    </span>
                    <span className="layout-bytes mono" aria-hidden="true">
                        {row.cells.map((cell) => {
                            const part = layout.parts[cell.part];
                            const fill = part === undefined ? 'padding' : fillOf(part, report);
                            return (
                                <span
                                    key={cell.offset}
                                    className={[
                                        'layout-byte',
                                        `fill-${fill}`,
                                        cell.starts ? 'starts' : '',
                                        part !== undefined && inStruct(part) ? 'in-struct' : '',
                                        cell.part === chosen ? 'chosen' : '',
                                        cell.offset === at ? 'pointed' : '',
                                        cell.offset === marked || (unit !== null && cell.offset >= unit.start && cell.offset < unit.start + unit.size)
                                            ? 'marked'
                                            : '',
                                    ]
                                        .filter((c) => c !== '')
                                        .join(' ')}
                                    onClick={() => onChoose(cell.part, cell.offset)}
                                >
                                    {cell.byte ?? '··'}
                                </span>
                            );
                        })}
                    </span>
                    <span className="layout-names">
                        {partsIn(r).map(({ part, index }) => (
                            <PartName key={index} report={report} part={part} index={index} chosen={chosen} onChoose={onChoose} />
                        ))}
                        <RowNote report={report} row={row} />
                    </span>
                </div>
            ))}
            {beyond.length > 0 && (
                <div className="layout-row" role="presentation">
                    <span className="layout-offset mono" aria-hidden="true">
                        …
                    </span>
                    <span className="layout-names">
                        {beyond.map(({ part, index }) => (
                            <PartName key={index} report={report} part={part} index={index} chosen={chosen} onChoose={onChoose} />
                        ))}
                    </span>
                </div>
            )}
        </div>
    );
}

/** A part's name beside its first bytes: an option of the list, chosen when the keyboard or the mouse reaches it. */
function PartName({
    report,
    part,
    index,
    chosen,
    onChoose,
}: {
    report: Report;
    part: LayoutPart;
    index: number;
    chosen: number;
    onChoose: (part: number) => void;
}) {
    const expert = useExpert();
    const selected = index === chosen;
    return (
        <span
            role="option"
            aria-selected={selected}
            aria-label={`${partTitle(report, part, expert)}: ${rangeText(part, expert)}, ${plural(part.size, 'byte')}`}
            tabIndex={selected ? 0 : -1}
            data-part={index}
            className={`layout-name fill-${fillOf(part, report)}${selected ? ' chosen' : ''}`}
            onClick={() => onChoose(index)}
        >
            {partTitle(report, part, expert)}
        </span>
    );
}

/** Beside a row of elements or characters, which ones its bytes hold. */
function RowNote({ report, row }: { report: Report; row: LayoutRow }) {
    const elements = row.cells.filter((c) => c.element !== null && c.starts).map((c) => c.element ?? 0);
    if (elements.length > 0) {
        const first = elements[0] ?? 0;
        const last = elements[elements.length - 1] ?? first;
        return (
            <span className="layout-note mute" aria-hidden="true">
                {first === last ? elementText(report, first) : `${elementText(report, first)}–${elementText(report, last)}`}
            </span>
        );
    }

    const characters = report.layout.parts.find((p) => p.kind === 'characters');
    if (characters === undefined || report.text?.value == null) {
        return null;
    }

    const indexes = row.cells.filter(
        (c) => c.offset >= characters.offset && c.offset < characters.offset + characters.size && (c.offset - characters.offset) % 2 === 0,
    );
    const text = indexes.map((c) => report.text?.value?.[(c.offset - characters.offset) / 2] ?? '').join('');
    return text === '' ? null : (
        <span className="layout-note mono mute" aria-hidden="true">
            {JSON.stringify(text)}
        </span>
    );
}

/** A part's name, as the map and the description name it: in the expert view, a field by its name as metadata stores it. */
function partTitle(report: Report, part: LayoutPart, expert: boolean): string {
    switch (part.kind) {
        case 'header-padding':
            return 'Unused half of the header slot';
        case 'header-word':
            return 'Header word';
        case 'method-table':
            return 'Method table pointer';
        case 'field':
        case 'unlisted-struct':
            return (expert ? fieldOf(report, part)?.storedName : null) ?? part.field ?? 'Field';
        case 'padding':
            return 'Padding';
        case 'array-length':
            return 'Length';
        case 'array-bounds':
            return (report.layout.parts.find((p) => p.kind === 'array-bounds')?.count ?? 0) === 1 ? 'Length and lower bound' : 'Dimensions';
        case 'element-type':
            return 'Element type';
        case 'elements':
            return part.count === 1 ? 'Element' : `Elements (${count(part.count ?? 0)})`;
        case 'string-length':
            return 'Length';
        case 'characters':
            return `Characters (${count(part.count ?? 0)})`;
        case 'terminator':
            return 'Null character';
        default:
            return 'Bytes';
    }
}

/** Where a part is: from its first byte to its last, from the object's address. */
const rangeText = (part: LayoutPart, hex: boolean): string =>
    part.size === 1 ? `byte ${offsetText(part.offset, hex)}` : `bytes ${offsetText(part.offset, hex)} to ${offsetText(part.offset + part.size - 1, hex)}`;

/** The address of a byte of the object. */
function addressAt(report: Report, offset: number): string | null {
    if (report.target === null) {
        return null;
    }

    const value = BigInt(report.target.address) + BigInt(offset);
    return `0x${value.toString(16)}`;
}

/** The parts whose bytes hold one number, which the byte order reads; with a count of something, in decimal too. */
const NUMBERS: ReadonlySet<LayoutPart['kind']> = new Set(['header-word', 'method-table', 'field', 'array-length', 'string-length']);

/** A field's types whose bytes are a whole number, read in decimal too; not IntPtr, which mostly holds an address or a handle. */
const INTEGERS = /^System\.(S?Byte|U?Int(16|32|64)|Char)$/;

/** The whole numbers among them that are signed. */
const SIGNED = /^System\.(SByte|Int16|Int32|Int64)$/;

/** A field's types whose bytes are a floating-point value. */
const FLOATS = /^System\.(Half|Single|Double)$/;

/** What the part chosen holds, in words, with its bytes read as a number; the header word bit by bit. */
function PartDetail({
    report,
    part,
    bit,
    onBit,
    unit,
    onUnit,
}: {
    report: Report;
    part: LayoutPart;
    bit: number | null;
    onBit: (bit: number) => void;
    /** The element or character of the part described. */
    unit: number;
    onUnit: (unit: number) => void;
}) {
    const expert = useExpert();
    const bytes = partBytes(report.layout, part);
    const field = fieldOf(report, part);
    // A number of 2, 4 or 8 bytes: not a struct's bytes, which hold several values, nor a byte alone.
    const number = bytes !== null && [2, 4, 8].includes(part.size) && NUMBERS.has(part.kind) && field?.kind !== 'struct';
    const valueType = field?.kind === 'value' ? (field.type ?? '') : '';
    const decimal = part.kind === 'array-length' || part.kind === 'string-length' || INTEGERS.test(valueType);
    const address = addressAt(report, part.offset);
    const named = part.kind === 'field' || part.kind === 'unlisted-struct';
    const title = partTitle(report, part, expert);
    return (
        <section className="layout-detail" aria-labelledby="layout-part">
            <h4 id="layout-part">
                <span className={named ? 'mono' : undefined}>{title}</span>
                {named && part.field !== null && title !== part.field && <span className="small mute"> (shown as {part.field})</span>}
            </h4>
            <p className="small mute">
                {rangeText(part, expert)} from the object’s address, {plural(part.size, 'byte')}
                {expert && address !== null && (
                    <>
                        , at <span className="mono">{address}</span>
                    </>
                )}
                {bytes !== null && bytes.length <= 16 && (
                    <>
                        :{' '}
                        <span className="mono">
                            {[bytes.slice(0, 8), bytes.slice(8)]
                                .filter((group) => group.length > 0)
                                .map((group, g) => (
                                    <span key={g} className="nowrap">
                                        {g > 0 && ' '}
                                        {group.join(' ')}
                                    </span>
                                ))}
                        </span>
                    </>
                )}
            </p>
            <Meaning report={report} part={part} bytes={bytes} />
            {number && (
                <ByteOrder
                    bytes={bytes}
                    offset={part.offset}
                    hex={expert}
                    explain
                    decimal={decimal}
                    signed={SIGNED.test(valueType)}
                    float={FLOATS.test(valueType)}
                    marked={part.kind === 'header-word' && bit !== null ? Math.floor(bit / 8) : null}
                    label={`The bytes of ${title}, in memory and as a number`}
                />
            )}
            {part.kind === 'header-word' && bytes !== null && <HeaderWordBits report={report} part={part} bytes={bytes} bit={bit} onBit={onBit} />}
            {part.kind === 'elements' && <ElementDetail report={report} part={part} unit={unit} onUnit={onUnit} />}
            {part.kind === 'characters' && <CharacterDetail report={report} part={part} unit={unit} onUnit={onUnit} />}
        </section>
    );
}

/** What a part's bytes mean. */
function Meaning({ report, part, bytes }: { report: Report; part: LayoutPart; bytes: readonly string[] | null }) {
    const { layout } = report;
    const expert = useExpert();
    const number = bytes === null ? null : littleEndian(bytes);
    switch (part.kind) {
        case 'header-padding':
            return (
                <p>
                    Unused. On 64-bit the header word sits in a slot the size of a pointer, and takes only the 4 bytes nearest the object; the runtime zeroes
                    these 4 when it allocates the object and never writes them again
                    {bytes?.some((b) => b !== '00') ? <>. They are not all zero, so something overwrote them.</> : '.'}
                </p>
            );
        case 'header-word':
            return (
                <p>
                    The runtime keeps the object’s lock, its hash code and a few flags in these 4 bytes, in front of the object. A reference to the object
                    points past them, at the method table pointer. <HeaderState report={report} />
                </p>
            );
        case 'method-table':
            return (
                <p>
                    The object’s address points here. These bytes hold the address of its type’s method table, the runtime’s description of its type, which
                    every object starts with
                    {report.methodTable !== null && (
                        <>
                            : <MethodTableLink methodTable={report.methodTable} />
                        </>
                    )}
                    . That view shows it byte by byte: the flags from which the runtime tells an array, a string or a struct, and the size it allocates for each
                    object.
                </p>
            );
        case 'field':
            return <FieldMeaning report={report} part={part} />;
        case 'unlisted-struct':
            return (
                <p>
                    A struct whose fields are not listed, so its size is not known: these are its bytes up to the next field. The Details view says why its
                    fields are not listed.
                </p>
            );
        case 'padding':
            return <p>{paddingWords(report, part)}</p>;
        case 'array-length':
            return <ArrayLengthMeaning report={report} number={number} />;
        case 'array-bounds':
            return <BoundsMeaning report={report} part={part} />;
        case 'element-type':
            return (
                <p>
                    The method table of the type of its elements
                    {number !== null && (
                        <>
                            , <MethodTableLink methodTable={`0x${number.toString(16)}`} />
                        </>
                    )}
                    . .NET Framework keeps it in an array of references, between the length and the elements; .NET Core reads it from the array’s own method
                    table instead.
                </p>
            );
        case 'elements':
            return <ElementsMeaning report={report} part={part} />;
        case 'string-length':
            return <StringLengthMeaning report={report} number={number} />;
        case 'characters':
            return (
                <p>
                    The characters in UTF-16: code units of 2 bytes, each stored lowest byte first; a character from U+10000 up takes two. Press a character in
                    the map, or step through them below.
                    {expert && <span className="small mute mono"> StringObject::m_FirstChar</span>}
                </p>
            );
        case 'terminator':
            return (
                <p>
                    A null character, 2 bytes of zero, after the last character: the runtime keeps it so that native code can read the string where it is, as a
                    C string. The length does not count it.
                </p>
            );
        default:
            return layout.bytes === null ? null : <p>Bytes this version of DumpMiner does not name.</p>;
    }
}

/** What this header word holds, in a sentence: the state the bits below spell out. */
function HeaderState({ report }: { report: Report }): ReactNode {
    const header = report.header;
    if (header === null) {
        return null;
    }

    const monitor = header.monitor;
    switch (header.content) {
        case 'empty':
            return 'This one holds no lock, no hash code and no sync block index.';
        case 'thin-lock':
            return monitor === null ? (
                'This one holds a thin lock.'
            ) : (
                <>
                    This one holds a thin lock:{' '}
                    {monitor.owner !== null ? (
                        <>
                            thread <ThreadLink id={monitor.owner.managedThreadId} />
                        </>
                    ) : (
                        `managed thread ${String(monitor.ownerThreadId ?? '?')}`
                    )}{' '}
                    holds the object’s lock, entered {plural(monitor.acquisitions, 'time')}, with no sync block, so SOS syncblk does not list it.
                </>
            );
        case 'hash-code':
            return `This one holds the object’s hash code, ${String(header.hashCode ?? '')}.`;
        case 'sync-block':
            return `This one holds the index of the object’s sync block, ${String(header.syncBlockIndex ?? '')}, which keeps its lock, its hash code and any interop data.`;
        default:
            return null;
    }
}

/** What padding is for: inside an object, keeping the next field aligned; at its end, filling the object to its size. */
function paddingWords(report: Report, part: LayoutPart): string {
    const { layout } = report;
    const end = layoutEnd(layout);
    const ptr = layout.pointerSize;
    if (report.elements !== null && part.offset === ptr + 4) {
        return `Unused: on ${String(ptr * 8)}-bit the length, 4 bytes, sits in a slot of ${String(ptr)}.`;
    }

    if (part.offset + part.size === end && report.text !== null) {
        return `Unused: the smallest object the heap holds is ${String(3 * ptr)} bytes, header slot included, so these bytes fill the string up to it.`;
    }

    if (part.offset + part.size === end && report.fields !== null) {
        return `No field uses these bytes. The runtime gives an object a size that is a multiple of ${String(ptr)} bytes, and at least ${String(3 * ptr)}.`;
    }

    return 'No field uses these bytes. The runtime puts each field at an offset its size divides, a long at a multiple of 8, so a gap is left after a smaller field.';
}

/** An element's indexes, as C# writes them: [5][11] in an array of two dimensions, [3] in one of one. */
function elementText(report: Report, position: number): string {
    const bounds = arrayBounds(report.layout);
    return bounds === null ? `[${String(position)}]` : indexText(elementIndexes(position, bounds));
}

/** Whether an array keeps bounds though it has one dimension: a T[*], whose index can start at other than 0. */
const isShifted = (layout: ObjectLayout): boolean => layout.parts.find((p) => p.kind === 'array-bounds')?.count === 1;

/** An array's length: of all its dimensions together. */
function ArrayLengthMeaning({ report, number }: { report: Report; number: bigint | null }) {
    const expert = useExpert();
    const bounds = arrayBounds(report.layout);
    const dimensions = bounds !== null && bounds.lengths.length > 1 ? bounds.lengths : null;
    return (
        <p>
            {number === null ? 'The number of elements' : `The number of elements: ${count(Number(number))}`}
            {dimensions !== null && `, of all ${String(dimensions.length)} dimensions together, ${dimensions.map(String).join(' × ')}`}. It takes 4 bytes
            {report.layout.pointerSize === 8 && ', and the 4 after it are unused, so that what follows starts 8 bytes in'}.
            {expert && <span className="small mute mono"> ArrayBase::m_NumComponents</span>}
        </p>
    );
}

/** The lengths and lower bounds of an array's dimensions, as a table, and how an element's indexes find it in storage. */
function BoundsMeaning({ report, part }: { report: Report; part: LayoutPart }) {
    const expert = useExpert();
    const bounds = arrayBounds(report.layout);
    const rank = part.count ?? 0;
    const elements = report.layout.parts.find((p) => p.kind === 'elements');
    return (
        <>
            {isShifted(report.layout) ? (
                <p>
                    A one-dimensional array whose index can start at a number other than 0: the runtime’s <span className="mono">T[*]</span>, a type of its own
                    beside <span className="mono">T[]</span>. C# cannot declare one; <span className="mono">Array.CreateInstance</span> with lower bounds makes
                    it. It keeps its length and its lower bound, 4 bytes each, as an array of several dimensions does.
                </p>
            ) : (
                <p>
                    The length of each of its {rank} dimensions, then the lower bound of each, the first index of that dimension: 4 bytes each. C# arrays start
                    each dimension at 0; <span className="mono">Array.CreateInstance</span> can give another lower bound.
                </p>
            )}
            {bounds !== null && (
                <div className="table-wrap" role="region" aria-label="Dimensions of the array" tabIndex={0}>
                    <table className="changes explore-table layout-dimensions">
                        <thead>
                            <tr>
                                <th scope="col">Dimension</th>
                                <th scope="col" className="num">
                                    Length
                                </th>
                                <th scope="col" className="num">
                                    Lower bound
                                </th>
                                <th scope="col">Indexes</th>
                                {expert && <th scope="col">Stored at</th>}
                            </tr>
                        </thead>
                        <tbody>
                            {bounds.lengths.map((length, d) => {
                                const lower = bounds.lowerBounds[d] ?? 0;
                                return (
                                    <tr key={d}>
                                        <th scope="row" className="num">
                                            {d}
                                        </th>
                                        <td className="num">{count(length)}</td>
                                        <td className="num">{count(lower)}</td>
                                        <td className="mono">
                                            {length === 0 ? 'none' : length === 1 ? String(lower) : `${String(lower)} to ${String(lower + length - 1)}`}
                                        </td>
                                        {expert && (
                                            <td className="mono">
                                                {offsetText(part.offset + 4 * d, true)}, {offsetText(part.offset + 4 * (rank + d), true)}
                                            </td>
                                        )}
                                    </tr>
                                );
                            })}
                        </tbody>
                    </table>
                </div>
            )}
            {bounds !== null && elements !== undefined && <StorageOrder bounds={bounds} elements={elements} />}
            {expert && (
                <p className="small mute">
                    The lengths follow the array’s base, at <span className="mono">GetBoundsPtr()</span>; the lower bounds right after them, at{' '}
                    <span className="mono">GetLowerBoundsPtr()</span> (object.h).
                    {isShifted(report.layout) &&
                        ' SOS dumparray reads a T[*] as a T[]: it prints a wrong number of elements, at wrong addresses. The map and the Details view read the bounds.'}
                </p>
            )}
        </>
    );
}

/** Where an element's indexes put it: row by row, the last index changing fastest. */
function StorageOrder({ bounds, elements }: { bounds: ArrayBounds; elements: LayoutPart }) {
    const expert = useExpert();
    const size = elementSize(elements);
    const names = ['a', 'b', 'c', 'd', 'e', 'f', 'g', 'h'];
    const rank = bounds.lengths.length;
    const name = (d: number) => names[d] ?? `i${String(d)}`;
    // The position in storage of element [a][b]...: (a − lb0) × len1 × len2... + (b − lb1) × len2... + ...
    const terms = bounds.lengths.map((_, d) => {
        const index = (bounds.lowerBounds[d] ?? 0) === 0 ? name(d) : `(${name(d)} − ${String(bounds.lowerBounds[d] ?? 0)})`;
        const stride = bounds.lengths.slice(d + 1).reduce((product, length) => product * length, 1);
        return stride === 1 ? index : `${index} × ${count(stride)}`;
    });
    return (
        <p>
            {rank > 1 ? 'Its elements are stored row by row, the last index changing fastest: element ' : 'Element '}
            <span className="mono">{bounds.lengths.map((_, d) => `[${name(d)}]`).join('')}</span> is number <span className="mono">{terms.join(' + ')}</span> in
            storage, from 0, and starts at{' '}
            <span className="mono">
                {offsetText(elements.offset, expert)} + {String(size)} ×
            </span>{' '}
            that number.
        </p>
    );
}

/** The elements: how many, how big, where each one is, and what each holds. */
function ElementsMeaning({ report, part }: { report: Report; part: LayoutPart }) {
    const reference = fillOf(part, report) === 'reference';
    const bounds = arrayBounds(report.layout);
    const multi = bounds !== null && (bounds.lengths.length > 1 || isShifted(report.layout));
    // A struct's shape says where an element starts and what each holds, with the chosen element's fields below.
    const shaped = report.layout.element !== null;
    return (
        <p>
            {plural(part.count ?? 0, 'element')} of {plural(elementSize(part), 'byte')}, one after another with nothing between them
            {multi ? (
                ', in the order the dimensions say'
            ) : shaped ? null : (
                <>
                    : element [<i>i</i>] starts at {offsetText(part.offset, false)} + {String(elementSize(part))} × <i>i</i>
                </>
            )}
            .{' '}
            {shaped
                ? null
                : reference
                  ? `Each holds a reference: the address of an object stored elsewhere on the heap, or 0 for null, whatever that object’s size. `
                  : report.elements?.items[0]?.kind === 'struct'
                    ? 'Each holds a struct, its fields stored in the array itself. '
                    : 'Each holds its value in the array itself. '}
            Press an element in the map, or step through them below.
        </p>
    );
}

/** A string's length: UTF-16 code units, which a character from U+10000 up takes two of. */
function StringLengthMeaning({ report, number }: { report: Report; number: bigint | null }) {
    const expert = useExpert();
    const text = report.text;
    const units = text?.value != null && !text.truncated ? Array.from({ length: text.value.length }, (_, i) => text.value?.charCodeAt(i) ?? 0) : null;
    const points = units === null ? null : codePoints(units);
    return (
        <p>
            {number === null ? 'The number of characters' : `The number of characters: ${count(Number(number))}`}, counted as{' '}
            <span className="mono">String.Length</span> counts them, in UTF-16 code units of 2 bytes. The null character after them is not counted.
            {units !== null && points !== null && points < units.length && (
                <>
                    {' '}
                    A character from U+10000 up, such as most emoji, takes two code units, a surrogate pair: these {plural(units.length, 'code unit')} are{' '}
                    {plural(points, 'Unicode character')}.
                </>
            )}
            {expert && <span className="small mute mono"> StringObject::m_StringLength</span>}
        </p>
    );
}

/** Steps through the elements or characters of a part: the one shown, the previous and the next. */
function Stepper({ noun, unit, last, onUnit, children }: { noun: string; unit: number; last: number; onUnit: (unit: number) => void; children: ReactNode }) {
    return (
        <div className="layout-stepper">
            <Button className="react-aria-Button quiet" isDisabled={unit <= 0} onPress={() => onUnit(unit - 1)} aria-label={`Previous ${noun}`}>
                ‹ Previous
            </Button>
            <h5 aria-live="polite">{children}</h5>
            <Button className="react-aria-Button quiet" isDisabled={unit >= last} onPress={() => onUnit(unit + 1)} aria-label={`Next ${noun}`}>
                Next ›
            </Button>
        </div>
    );
}

/** One element: where it is, its bytes read as a number, and what it holds. */
function ElementDetail({ report, part, unit, onUnit }: { report: Report; part: LayoutPart; unit: number; onUnit: (unit: number) => void }) {
    const expert = useExpert();
    const size = elementSize(part);
    const offset = part.offset + unit * size;
    const element: LayoutPart = { offset, size, kind: 'elements', field: null, count: 1 };
    const bytes = partBytes(report.layout, element);
    const item = report.elements?.items.find((i) => i.index === unit) ?? null;
    const reference = fillOf(part, report) === 'reference';
    const address = addressAt(report, offset);
    const value = bytes === null ? null : littleEndian(bytes);
    const elementType = report.elements?.elementType ?? '';
    const bounds = arrayBounds(report.layout);
    const multi = bounds !== null && bounds.lengths.length > 1;
    return (
        <div className="layout-unit">
            <Stepper noun="element" unit={unit} last={(part.count ?? 1) - 1} onUnit={onUnit}>
                Element <span className="mono">{elementText(report, unit)}</span>
                {multi && <span className="small mute"> (number {count(unit)} in storage)</span>}
            </Stepper>
            <p className="small mute">
                {rangeText(element, expert)} from the object’s address: {offsetText(part.offset, expert)} + {String(size)} × {count(unit)}
                {expert && address !== null && (
                    <>
                        , at <span className="mono">{address}</span>
                    </>
                )}
                {bytes !== null && bytes.length <= 16 && (
                    <>
                        : <span className="mono">{bytes.join(' ')}</span>
                    </>
                )}
            </p>
            {item !== null ? (
                <p>
                    {reference ? (item.address === null ? 'A null reference: no object. ' : 'A reference to ') : 'Its value: '}
                    {!(reference && item.address === null) && <Value item={item} quote />}
                    {item.kind === 'struct' &&
                        report.layout.element === null &&
                        ' A struct stored in the array itself, its fields one after another in these bytes.'}
                </p>
            ) : reference && value !== null ? (
                <p>
                    {value === 0n ? (
                        'A null reference: no object.'
                    ) : (
                        <>
                            A reference to <ObjectLink address={`0x${value.toString(16)}`} />
                        </>
                    )}
                </p>
            ) : (
                <p className="small mute">The Details view lists its value, a page of elements at a time.</p>
            )}
            {report.layout.element !== null && (
                <StructElementFields report={report} part={part} element={report.layout.element} unit={unit} name={elementText(report, unit)} />
            )}
            {bytes !== null && [2, 4, 8].includes(size) && item?.kind !== 'struct' && (
                <ByteOrder
                    bytes={bytes}
                    offset={offset}
                    hex={expert}
                    decimal={!reference && INTEGERS.test(elementType)}
                    signed={SIGNED.test(elementType)}
                    float={FLOATS.test(elementType)}
                    label={`The bytes of element ${elementText(report, unit)}, in memory and as a number`}
                />
            )}
        </div>
    );
}

/** One UTF-16 code unit of a string: its bytes, the character, and the other half of a surrogate pair. */
function CharacterDetail({ report, part, unit, onUnit }: { report: Report; part: LayoutPart; unit: number; onUnit: (unit: number) => void }) {
    const expert = useExpert();
    const offset = part.offset + unit * 2;
    const bytes = partBytes(report.layout, { offset, size: 2, kind: 'characters', field: null, count: 1 });
    const text = report.text?.value ?? '';
    // A code unit from the map's bytes where it has them, else from the text the Details view reads.
    const unitAtIndex = (i: number): number | undefined => {
        const own = partBytes(report.layout, { offset: part.offset + i * 2, size: 2, kind: 'characters', field: null, count: 1 });
        return own !== null ? Number(littleEndian(own)) : i < text.length ? text.charCodeAt(i) : undefined;
    };
    const units = [unitAtIndex(unit - 1), unitAtIndex(unit), unitAtIndex(unit + 1)];
    const code = units[1];
    const what = codeUnit(units, 1);
    const shown = (codePoint: number) => (codePoint < 0x20 || (codePoint >= 0x7f && codePoint < 0xa0) ? null : String.fromCodePoint(codePoint));
    return (
        <div className="layout-unit">
            <Stepper noun="character" unit={unit} last={(part.count ?? 1) - 1} onUnit={onUnit}>
                Character <span className="mono">[{count(unit)}]</span>
                {code !== undefined && <span className="mono"> {codePointText(code)}</span>}
                {what.kind === 'single' && shown(what.codePoint) !== null && <span className="mono"> “{shown(what.codePoint)}”</span>}
            </Stepper>
            <p className="small mute">
                {rangeText({ offset, size: 2, kind: 'characters', field: null, count: 1 }, expert)} from the object’s address: {offsetText(part.offset, expert)}{' '}
                + 2 × {count(unit)}
                {bytes !== null && (
                    <>
                        : <span className="mono">{bytes.join(' ')}</span>
                    </>
                )}
            </p>
            {what.kind === 'high' || what.kind === 'low' ? (
                <p>
                    {what.kind === 'high' ? 'The first' : 'The second'} half of a surrogate pair, {what.kind === 'high' ? 'a high' : 'a low'} surrogate (
                    {what.kind === 'high' ? 'D800 to DBFF' : 'DC00 to DFFF'}). With the code unit {what.kind === 'high' ? 'after' : 'before'} it, they are one
                    character, <span className="mono">{codePointText(what.codePoint)}</span>
                    {shown(what.codePoint) !== null && <span className="mono"> “{shown(what.codePoint)}”</span>}: 0x10000 + (0x
                    {what.high.toString(16).toUpperCase()} − 0xD800) × 0x400 + (0x{what.low.toString(16).toUpperCase()} − 0xDC00).
                </p>
            ) : what.kind === 'lone' && code !== undefined ? (
                <p>Half of a surrogate pair without its other half: not valid UTF-16, though a string can hold it.</p>
            ) : (
                <p>A character of the Basic Multilingual Plane, one code unit: its number is its code point.</p>
            )}
            {bytes !== null && (
                <ByteOrder bytes={bytes} offset={offset} hex={expert} label={`The bytes of character ${String(unit)}, in memory and as a number`} />
            )}
        </div>
    );
}

/** A field: its type and value, and whether it holds its value or an object's address, or is part of a struct held inline. */
function FieldMeaning({ report, part }: { report: Report; part: LayoutPart }) {
    const field = fieldOf(report, part);
    if (field === null) {
        return null;
    }

    const holder = report.structs?.findLast((s) => field.name.startsWith(`${s.name}.`)) ?? null;
    const reference = field.kind === 'reference';
    return (
        <>
            <p>
                {/* A reference names the type of its object after its address: the declared type only when it is another. */}
                {field.type !== null && !(reference && field.address !== null && field.objectType === field.type) && (
                    <>
                        <span className="mono">
                            <TypeName type={field.type} />
                        </span>
                        :{' '}
                    </>
                )}
                <Value item={field} quote />
            </p>
            <p>
                {reference
                    ? field.address === null
                        ? `A reference that is null: ${String(part.size)} zero bytes, the address of no object.`
                        : `A reference: these ${String(part.size)} bytes are the address of an object stored elsewhere on the heap, whatever that object’s size.`
                    : 'A value, stored in the object itself.'}
                {report.layout.boxed && (
                    <>
                        {' '}
                        In the struct itself it is at {offsetText(part.offset - report.layout.pointerSize, false)}: a box puts the struct’s bytes after its
                        method table pointer, so every field is {plural(report.layout.pointerSize, 'byte')} further from the box’s address than from the
                        struct’s first byte.
                    </>
                )}
                {holder !== null && (
                    <>
                        {' '}
                        It is a field of the struct <span className="mono">
                            {holder.type === null ? holder.name : <TypeName type={holder.type} />}
                        </span> that <span className="mono">{holder.name}</span> holds: a struct’s fields are stored inside the object that holds it, not in an
                        object of their own.
                    </>
                )}
            </p>
        </>
    );
}

/** What each run of the header word's bits is called, plainly and as syncblk.h names it. */
const BIT_WORDS: Readonly<Record<HeaderBitKey, readonly [plain: string, runtime: string]>> = {
    unused: ['Unused', ''],
    'string-chars': ['What the runtime found in the string’s characters', 'BIT_SBLK_STRING_HIGH_CHAR_MASK'],
    'finalizer-run': ['Finalizer suppressed', 'BIT_SBLK_FINALIZER_RUN'],
    'gc-reserve': ['Reserved for the garbage collector, which marks an object it pins while it collects', 'BIT_SBLK_GC_RESERVE'],
    'spin-lock': ['Spin lock, held while the runtime puts a sync block index in the word', 'BIT_SBLK_SPIN_LOCK'],
    'hash-or-index': ['Holds a hash code or a sync block index', 'BIT_SBLK_IS_HASH_OR_SYNCBLKINDEX'],
    'is-hash-code': ['It is a hash code', 'BIT_SBLK_IS_HASHCODE'],
    'hash-code': ['Hash code', 'MASK_HASHCODE'],
    'sync-block-index': ['Sync block index', 'MASK_SYNCBLOCKINDEX'],
    'app-domain': ['App domain index', 'SBLK_MASK_APPDOMAININDEX'],
    'former-app-domain': ['Unused since .NET Core 3.0, which dropped the app domain index they held', ''],
    recursion: ['Lock recursion level, the entries beyond the first', 'SBLK_MASK_LOCK_RECLEVEL'],
    'thread-id': ['Lock owner’s managed thread ID', 'SBLK_MASK_LOCK_THREADID'],
};

/**
 * What .NET Framework and .NET Core up to 3.1 note in a string's bits 31 and 30, by their value, and the name object.h
 * gives it. The runtime writes the note the first time it looks at the characters for String.IsFastSort, which .NET
 * Core 3.x calls only on Linux and macOS, or IsAscii (.NET Framework).
 */
const STRING_CHARS: readonly (readonly [words: string, runtime: string])[] = [
    ['its characters not examined yet', 'STRING_STATE_UNDETERMINED'],
    ['a character from 0x80 up', 'STRING_STATE_HIGH_CHARS'],
    ['only characters below 0x80, none that sorts specially, so a culture-aware comparison may compare it ordinally', 'STRING_STATE_FAST_OPS'],
    [
        'only characters below 0x80, but one that culture-aware sorting weighs specially (an apostrophe, a hyphen, a control character)',
        'STRING_STATE_SPECIAL_SORT',
    ],
];

/**
 * The name syncblk.h gives a run of bits in the runtimes of a layout: bit 31 is BIT_SBLK_AGILE_IN_PROGRESS up to .NET
 * Core 2.2, nameless in .NET Core 3.x and BIT_SBLK_UNUSED from .NET 5; the unused bits under the flags have no name.
 */
function runtimeName(run: HeaderBits, layout: ObjectLayout['headerWord']): string {
    if (run.key !== 'unused' || run.high !== 31) {
        return BIT_WORDS[run.key][1];
    }

    return layout === 'narrow-with-app-domain' ? 'BIT_SBLK_AGILE_IN_PROGRESS' : layout === 'narrow' ? 'BIT_SBLK_UNUSED from .NET 5' : 'BIT_SBLK_UNUSED';
}

/** The runs that hold a number, which a shift brings down to bit 0. */
const NUMBERED: ReadonlySet<HeaderBitKey> = new Set(['string-chars', 'hash-code', 'sync-block-index', 'app-domain', 'recursion', 'thread-id']);

/** A run's mask in the word, and for a number the shift that brings it down to bit 0. */
function maskOf(run: HeaderBits): string {
    const width = run.high - run.low + 1;
    const mask = (width === 32 ? 0xffffffff : ((1 << width) - 1) << run.low) >>> 0;
    return `0x${mask.toString(16).toUpperCase().padStart(8, '0')}${NUMBERED.has(run.key) && run.low > 0 ? `, >> ${String(run.low)}` : ''}`;
}

const LAYOUT_WORDS: Readonly<Record<ObjectLayout['headerWord'], string>> = {
    wide: '.NET 7.0.11, 8.0 and later',
    narrow: '.NET Core 3.0 to .NET 7.0.10 and the .NET 8 previews',
    'narrow-with-app-domain': '.NET Framework and .NET Core up to 2.2',
};

/**
 * The header word bit by bit: its 32 bits under the byte each lies in, each one a choice that says its mask, its byte and
 * what it does; each run of bits named with what it holds; and the sync block that an index leads to.
 */
function HeaderWordBits({
    report,
    part,
    bytes,
    bit,
    onBit,
}: {
    report: Report;
    part: LayoutPart;
    bytes: readonly string[];
    bit: number | null;
    onBit: (bit: number) => void;
}) {
    const expert = useExpert();
    const word = Number(littleEndian(bytes));
    const strings = report.header?.stringChars != null;
    const runs = headerBits(word, report.layout.headerWord, strings);
    const run = bit === null ? undefined : runOf(runs, bit);
    const syncBlock = report.header?.syncBlock ?? null;
    return (
        <>
            <p>
                The number’s 32 bits, highest first, under the byte each one is in; the shading changes where one run of bits ends and the next begins. Choose a
                bit to see its mask, its byte and what its run does.
            </p>
            <BitStrip part={part} bytes={bytes} word={word} runs={runs} bit={bit} onBit={onBit} />
            <div aria-live="polite">
                {bit !== null && run !== undefined && <BitDetail report={report} part={part} bytes={bytes} word={word} run={run} bit={bit} />}
            </div>
            <div className="table-wrap" role="region" aria-label="Bits of the header word" tabIndex={0}>
                <table className="changes explore-table layout-bits">
                    <caption className="small mute">
                        Bits from the highest, laid out{strings && ' for a string'} as in {LAYOUT_WORDS[report.layout.headerWord]}
                    </caption>
                    <thead>
                        <tr>
                            <th scope="col">Bits</th>
                            <th scope="col">Value</th>
                            <th scope="col">Holds</th>
                            {expert && <th scope="col">In syncblk.h</th>}
                        </tr>
                    </thead>
                    <tbody>
                        {runs.map((r) => (
                            // A row pressed chooses its highest bit; the keyboard chooses bits in the strip above.
                            <tr
                                key={r.high}
                                className={[r.value !== 0 ? 'set' : '', r === run ? 'chosen' : ''].filter((c) => c !== '').join(' ') || undefined}
                                onClick={() => onBit(r.high)}
                            >
                                <th scope="row" className="mono num">
                                    {r.high === r.low ? String(r.high) : `${String(r.high)}–${String(r.low)}`}
                                </th>
                                <td className="mono">{r.high - r.low < 8 ? <BinaryDigits run={r} /> : `0x${r.value.toString(16)}`}</td>
                                <td>
                                    {BIT_WORDS[r.key][0]}
                                    <BitValue report={report} run={r} />
                                </td>
                                {expert && (
                                    <td className="mono small">
                                        {runtimeName(r, report.layout.headerWord) === '' ? (
                                            <span className="mute">no name</span>
                                        ) : (
                                            runtimeName(r, report.layout.headerWord)
                                        )}
                                        <br />
                                        {maskOf(r)}
                                    </td>
                                )}
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
            {syncBlock !== null && report.target !== null ? (
                <SyncBlockEntryView entry={syncBlock} object={report.target.address} />
            ) : (
                expert && report.header?.syncBlockIndex != null && <Sos commands={[`syncblk ${String(report.header.syncBlockIndex)}`]} />
            )}
            {expert && report.header?.content === 'thin-lock' && report.target !== null && (
                <Sos commands={[`dumpobj ${report.target.address}`, 'dumpheap -thinlock']} />
            )}
        </>
    );
}

/**
 * The header word's 32 bits, highest first, under the four bytes they are in: the byte at the highest address holds the
 * highest bits. The bits are one list to the keyboard: the arrows move from bit to bit, and the bit reached is chosen.
 */
function BitStrip({
    part,
    bytes,
    word,
    runs,
    bit,
    onBit,
}: {
    part: LayoutPart;
    bytes: readonly string[];
    word: number;
    runs: readonly HeaderBits[];
    bit: number | null;
    onBit: (bit: number) => void;
}) {
    const expert = useExpert();
    const strip = useRef<HTMLDivElement>(null);
    const current = bit ?? 31;
    // The arrows move along the bits and choose the one reached, up and down a byte; Enter and Space choose the bit the
    // keyboard is on, which Tab alone does not.
    const move = (event: KeyboardEvent) => {
        const on = Number((event.target as HTMLElement).dataset.bit ?? current);
        const next =
            event.key === 'ArrowRight'
                ? Math.max(0, on - 1)
                : event.key === 'ArrowLeft'
                  ? Math.min(31, on + 1)
                  : event.key === 'ArrowDown'
                    ? Math.max(0, on - 8)
                    : event.key === 'ArrowUp'
                      ? Math.min(31, on + 8)
                      : event.key === 'Home'
                        ? 31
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

    return (
        <div className="bit-strip" role="listbox" aria-label="Bits of the header word, highest first" ref={strip} onKeyDown={move}>
            {[3, 2, 1, 0].map((index) => (
                <div key={index} className="bit-strip-byte" role="group" aria-label={`Bits ${String(index * 8 + 7)} to ${String(index * 8)}`}>
                    <span className="bit-strip-label" aria-hidden="true">
                        <span>byte {offsetText(part.offset + index, expert)}</span>
                        <span className="mono">0x{bytes[index]}</span>
                    </span>
                    <span className="bit-strip-bits">
                        {[7, 6, 5, 4, 3, 2, 1, 0].map((within) => {
                            const n = index * 8 + within;
                            const run = runOf(runs, n);
                            const order = run === undefined ? 0 : runs.indexOf(run);
                            const value = bitOf(word, n);
                            // The style draws the bit's number and value from data-bit and data-value: its name says them whole.
                            return (
                                <span
                                    key={n}
                                    role="option"
                                    aria-selected={n === bit}
                                    aria-label={`Bit ${String(n)}: ${String(value)}, ${run === undefined ? '' : BIT_WORDS[run.key][0]}`}
                                    tabIndex={n === current ? 0 : -1}
                                    data-bit={n}
                                    className={[
                                        'bit-cell',
                                        value === 1 ? 'one' : '',
                                        order % 2 === 1 ? 'alt' : '',
                                        n === run?.high && within !== 7 ? 'run-start' : '',
                                        bit !== null && run !== undefined && bit <= run.high && bit >= run.low ? 'in-run' : '',
                                        n === bit ? 'chosen' : '',
                                    ]
                                        .filter((c) => c !== '')
                                        .join(' ')}
                                    onClick={() => onBit(n)}
                                    data-value={value}
                                />
                            );
                        })}
                    </span>
                </div>
            ))}
        </div>
    );
}

/** The bit chosen: its value and mask, the byte it lies in and its place there, and what its run of bits says. */
function BitDetail({
    report,
    part,
    bytes,
    word,
    run,
    bit,
}: {
    report: Report;
    part: LayoutPart;
    bytes: readonly string[];
    word: number;
    run: HeaderBits;
    bit: number;
}) {
    const expert = useExpert();
    const index = Math.floor(bit / 8);
    const within = bit % 8;
    const byte = bytes[index] ?? '00';
    const digits = Number.parseInt(byte, 16).toString(2).padStart(8, '0');
    const width = run.high - run.low + 1;
    return (
        <div className="bit-detail">
            <p>
                <strong>Bit {bit}</strong> is {bitOf(word, bit)}; its mask is <span className="mono">{maskText(bit)}</span>. It is bit {within} of byte {index}{' '}
                counted from the number’s lowest, the byte at {offsetText(part.offset + index, expert)}, <span className="mono">0x{byte}</span> ={' '}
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
                {width > 1 && (
                    <>
                        It is one of bits {run.high}–{run.low}, <span className="mono">{binary(run)}</span>.{' '}
                    </>
                )}
                {BIT_WORDS[run.key][0]}
                <BitValue report={report} run={run} />
                {expert && (
                    <span className="small mute mono"> {[runtimeName(run, report.layout.headerWord), maskOf(run)].filter((t) => t !== '').join(' ')}</span>
                )}
            </p>
        </div>
    );
}

/** A run's bits, highest first, in fours from the lowest as binary is read, each 1 marked. A line breaks between fours only. */
function BinaryDigits({ run }: { run: HeaderBits }) {
    const digits = binary(run);
    const groups: string[] = [];
    for (let end = digits.length; end > 0; end -= 4) {
        groups.unshift(digits.slice(Math.max(0, end - 4), end));
    }

    return (
        <span className="layout-cells" role="img" aria-label={`binary ${digits}`}>
            {groups.map((group, g) => (
                <span key={g} className="group">
                    {group.split('').map((bit, i) => (
                        <span key={i} className={bit === '1' ? 'bit one' : 'bit'}>
                            {bit}
                        </span>
                    ))}
                </span>
            ))}
        </span>
    );
}

/** What a run's number says, where it says more than its bits. */
function BitValue({ report, run }: { report: Report; run: HeaderBits }): ReactNode {
    const expert = useExpert();
    const monitor = report.header?.monitor ?? null;
    const wide = report.layout.headerWord === 'wide';
    switch (run.key) {
        case 'string-chars': {
            const [words, state] = STRING_CHARS[run.value] ?? STRING_CHARS[0] ?? ['', ''];
            return (
                <>
                    : {words}
                    {expert && <span className="small mute mono"> {state}</span>}. These runtimes keep this note in bits 31–30, reusing the finalizer bit, which
                    a string never needs.
                </>
            );
        }
        case 'finalizer-run':
            return run.value === 1 ? ': GC.SuppressFinalize was called, so the finalizer will not run.' : ': no.';
        case 'gc-reserve':
            return run.value === 1
                ? ': yes. The garbage collector sets it only while it collects, so a collection was most likely under way when the dump was written; on an object in a frozen segment (the non-GC heap) the runtime never clears it.'
                : ': no.';
        case 'spin-lock':
            return run.value === 1 ? ': yes, so a thread was giving the object a sync block when the dump was written.' : ': no.';
        case 'hash-or-index':
        case 'is-hash-code':
            return run.value === 1 ? ': yes.' : ': no.';
        case 'hash-code':
            return expert
                ? `: ${String(run.value)} (0x${run.value.toString(16)}), as RuntimeHelpers.GetHashCode returns it: 26 bits at most.`
                : `: ${String(run.value)}, as RuntimeHelpers.GetHashCode returns it.`;
        case 'sync-block-index':
            return run.value === 0
                ? ': 0.'
                : report.header?.syncBlock != null
                  ? `: ${String(run.value)}, the object’s entry in the sync block table, below.`
                  : `: ${String(run.value)}. The object’s lock, hash code or interop data are in that sync block.`;
        case 'recursion':
            return run.value === 0 ? (
                ': 0.'
            ) : (
                <>
                    : {run.value}, so the thread entered it {run.value + 1} times.
                    {expert &&
                        wide &&
                        ' SOS dumpobj reads bits 15–10 here, as runtimes before .NET 7.0.11 lay them out, so its Recursive is wrong for this dump.'}
                </>
            );
        case 'thread-id': {
            // SOS dumpobj masks the thread ID with bits 9-0 whatever the runtime: past 1,023 it names another thread.
            const sos =
                expert && wide && run.value > 0x3ff
                    ? ' SOS dumpobj reads only bits 9–0 here, as runtimes before .NET 7.0.11 lay them out, so it names another thread.'
                    : '';
            return run.value === 0 ? (
                ': 0, no thread holds the lock.'
            ) : monitor?.owner?.managedThreadId === run.value ? (
                <>
                    : thread <ThreadLink id={run.value} />, which holds the lock.{sos}
                </>
            ) : (
                `: ${String(run.value)}, a thread the dump does not have.${sos}`
            );
        }
        case 'app-domain':
            return `: ${String(run.value)}.`;
        case 'former-app-domain':
            return run.value === 0 ? null : `: ${String(run.value)}.`;
        default:
            return null;
    }
}
