import type { ReactNode } from 'react';
import { useExpert } from '../app/expert';
import type { LayoutPart, ObjectLayout, ObjectReport } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { count, plural } from '../report/format';
import { TypeName } from '../report/names';
import { offsetText } from './layout';
import { PlaceLink } from './links';
import { firstElementOffset, typeTests, type RuntimeType, type StructShape } from './method-table';
import { runtimeTypePlace, typePlace } from './places';
import './struct-layout.css';

type Shape = NonNullable<ObjectLayout['element']> | StructShape;
type ShapePart = Shape['parts'][number];
type ShapeField = Shape['fields'][number];

/** The most of a struct's bytes the placements draw; a larger struct's other bytes are counted, not drawn. */
const MAX_DRAWN = 64;

/** What fills a byte of a struct: a value, a reference, or nothing. */
type Fill = 'value' | 'reference' | 'padding';

const FILL_WORDS: Readonly<Record<Fill, string>> = {
    value: 'A value: a number, a bool, a char, an enum or a pointer',
    reference: 'A reference: an object’s address',
    padding: 'Padding',
};

const fieldOf = (shape: Shape, part: ShapePart): ShapeField | undefined => shape.fields.find((f) => f.name === part.field);

/** A ref field, as Span's: a managed pointer, which the garbage collector follows as it follows a reference. */
const isRefField = (field: ShapeField | undefined): boolean => field?.type?.startsWith('ref ') === true;

function fillOf(shape: Shape, part: ShapePart | undefined): Fill {
    if (part === undefined || part.kind === 'padding') {
        return 'padding';
    }

    const field = fieldOf(shape, part);
    return field?.kind === 'reference' || isRefField(field) ? 'reference' : 'value';
}

/** The fields in offset order, each with its part: what the field tables list. */
const fieldParts = (shape: Shape): { part: ShapePart; field: ShapeField | undefined }[] =>
    shape.parts.filter((p) => p.kind !== 'padding').map((part) => ({ part, field: fieldOf(shape, part) }));

/** Why DumpMiner cannot tell a struct's size, in words. */
function unknownSizeWords(shape: Shape): string {
    switch (shape.sizeNote) {
        case 'no-metadata':
            return ' DumpMiner cannot tell its size: its type is laid out sequentially or explicitly, so the packing and size in its metadata decide it, and neither the dump nor a file of the same build of its module holds that metadata. A heap dump of Windows leaves out the pages of modules; with the module’s file where the process loaded it, or in the symbol cache, DumpMiner reads it from there.';
        default:
            return ' DumpMiner cannot tell its size: its type sets its size or packing in a way the runtime does not record, as for a struct aligned for vector instructions.';
    }
}

/** Where a struct's size comes from, in words. */
function sizeWords(shape: Shape): string {
    switch (shape.sizeFrom) {
        case 'array-element':
            return 'the component size of an array of it, which the runtime keeps in the array’s method table';
        case 'fields':
            return 'its fields, laid out as the runtime lays out a struct, and checked against the base size in its method table';
        default:
            return '';
    }
}

/** Where a struct can be stored: a ref struct only on the stack, and Nullable<T> never in a box of its own. */
export interface StructRules {
    /** A ref struct (IsByRefLike): never boxed, never an array's element. */
    readonly byRefLike: boolean;
    /** Nullable<T>: boxing it boxes its value, or gives null. */
    readonly nullable: boolean;
}

/** The rules of a type, from its method table's flags; none when the dump lacks them. */
export function structRules(type: RuntimeType): StructRules {
    const layout = type.layout;
    return {
        byRefLike: layout !== null && typeTests(layout).byRefLike,
        nullable: layout !== null && typeTests(layout).nullable,
    };
}

/**
 * A struct wherever it is stored, its first byte lined up in one column: in a box on the heap after the header and the
 * method table pointer, in an array one element after another, and in a field of the object or struct that holds it.
 * Its own bytes are the same in each place, only its fields; what is in front of them changes, and so does the offset
 * of each field from the address a tool prints.
 */
export function StructPlacements({ type, pointerSize }: { type: RuntimeType; pointerSize: number }) {
    const expert = useExpert();
    const shape = type.struct;
    if (shape === null) {
        return null;
    }

    const rules = structRules(type);
    const size = shape.size;
    const element = firstElementOffset(pointerSize);
    const boxed = !rules.byRefLike && !rules.nullable;
    const columns: PlaceColumn[] = [];
    if (boxed) {
        columns.push({ heading: 'Boxed, from the box’s address', at: (offset) => offsetText(pointerSize + offset, expert) });
    }

    if (!rules.byRefLike && size !== null) {
        columns.push({
            heading: 'In element [i], from the array’s address',
            at: (offset) => (
                <span className="nowrap">
                    {offsetText(element + offset, expert)} + {expert ? `0x${size.toString(16)}` : String(size)} × <i>i</i>
                </span>
            ),
        });
    }

    return (
        <section aria-labelledby="struct-places" className="struct-places">
            <h3 id="struct-places">As a struct, wherever it is stored</h3>
            <p className="layout-intro">
                A struct’s bytes are only its fields: no header word and no method table pointer. Wherever it is stored they are the same
                {size === null ? ' bytes' : ` ${plural(size, 'byte')}`}, from its first field at offset 0; what is in front of them changes, and with it where
                offset 0 is from the address a tool prints.
                {size === null ? unknownSizeWords(shape) : ` The size comes from ${sizeWords(shape)}.`}
                {rules.byRefLike &&
                    ' It is a ref struct: it lives only on the stack, in a local, an argument or a field of another ref struct, never in a box or an array.'}
                {rules.nullable &&
                    ' It is never boxed as itself: boxing a Nullable boxes its value, an object of its value’s type, or gives null when it has no value.'}
            </p>
            <PlacementRows shape={shape} pointerSize={pointerSize} box={boxed ? type.baseSize : null} rules={rules} />
            <StructFieldTable shape={shape} columns={columns} />
            {!rules.byRefLike && (
                <p className="small">
                    {boxed && (
                        <>
                            <PlaceLink to={typePlace(type.name)}>Its boxes on the heap</PlaceLink> ·{' '}
                        </>
                    )}
                    <PlaceLink to={typePlace(`${type.name}[]`)}>Arrays of it</PlaceLink>
                </p>
            )}
            {expert && (
                <Sos
                    commands={[`dumpvc ${shape.methodTable ?? type.methodTable} <address of its first byte>`, ...(boxed ? ['dumpobj <address of a box>'] : [])]}
                    note={`dumpvc reads a struct where it is stored, from the address of its first byte: ${firstBytes(boxed, rules, pointerSize)}.${boxed ? ' dumpobj reads a box from its own address.' : ''}`}
                />
            )}
        </section>
    );
}

/** The addresses of a struct's first byte in the places it can be, as one list in words. */
function firstBytes(boxed: boolean, rules: StructRules, pointerSize: number): string {
    const places = [
        ...(boxed ? [`a box’s address + ${String(pointerSize)}`] : []),
        rules.byRefLike ? 'a local’s address' : 'an element’s address',
        'the holder’s address + the field’s offset',
    ];
    return `${places.slice(0, -1).join(', ')}, or ${places.at(-1) ?? ''}`;
}

/** A row of the placements: where the struct is, what is in front of it, and what follows it. */
interface Placement {
    readonly where: string;
    readonly first: ReactNode;
    readonly before: readonly { readonly name: string; readonly bytes: number | null }[];
    readonly after: string | null;
}

/**
 * The struct's bytes in a box, in an array and in a field, one row each, their first bytes in one column; a struct's
 * box takes a multiple of a pointer's bytes, at least 3 pointers, so it can end in padding.
 */
function PlacementRows({ shape, pointerSize, box, rules }: { shape: Shape; pointerSize: number; box: number | null; rules: StructRules }) {
    const expert = useExpert();
    const size = shape.size;
    const element = firstElementOffset(pointerSize);
    const end = size ?? Math.max(0, ...shape.parts.map((p) => p.offset + p.size));
    const shown = Math.min(end, MAX_DRAWN);
    const padding = box === null || size === null ? 0 : box - 2 * pointerSize - size;
    const sizeText = size === null ? 'its size' : expert ? `0x${size.toString(16)}` : String(size);
    const rows: Placement[] = [];
    if (box !== null) {
        rows.push({
            where: 'Boxed: an object on the heap',
            first: <>the box’s address {offsetText(pointerSize, expert)}</>,
            before: [
                { name: 'Header', bytes: pointerSize },
                { name: 'Method table', bytes: pointerSize },
            ],
            after: padding > 0 ? `${plural(padding, 'byte')} of padding: a box of it takes ${String(box)}` : null,
        });
    }

    if (!rules.byRefLike) {
        rows.push({
            where: `Element [i] of an array, ${shape.type}[]`,
            first: (
                <>
                    the array’s address {offsetText(element, expert)} + {sizeText} × <i>i</i>
                </>
            ),
            before: [
                { name: 'Header', bytes: pointerSize },
                { name: 'Method table', bytes: pointerSize },
                { name: 'Length', bytes: 4 },
                ...(element - pointerSize > 4 ? [{ name: 'Padding', bytes: element - pointerSize - 4 }] : []),
                { name: '[0] … [i − 1]', bytes: null },
            ],
            after: '[i + 1] …',
        });
    }

    rows.push({
        where: rules.byRefLike ? 'A field of another ref struct, or a local on the stack' : 'A field of an object or of another struct',
        first: rules.byRefLike ? <>the local’s address, or the holder’s address + the field’s offset</> : <>the holder’s address + the field’s offset</>,
        before: [{ name: 'Fields before it', bytes: null }],
        after: 'Fields after it',
    });
    const label = (row: Placement) =>
        `${row.where}: ${row.before.map((b) => (b.bytes === null ? b.name : `${b.name}, ${plural(b.bytes, 'byte')}`)).join(', ')}, then the struct’s bytes`;
    const used = new Set(
        Array.from({ length: shown }, (_, offset) =>
            fillOf(
                shape,
                shape.parts.find((p) => offset >= p.offset && offset < p.offset + p.size),
            ),
        ),
    );
    return (
        <>
            <ul className="layout-legend" aria-label="Colors of the struct’s bytes">
                {(['value', 'reference', 'padding'] as const)
                    .filter((fill) => used.has(fill))
                    .map((fill) => (
                        <li key={fill}>
                            <span className={`layout-swatch fill-${fill}`} aria-hidden="true" />
                            {fill === 'reference' && shape.fields.some(isRefField)
                                ? 'A reference, or a ref field: an address the garbage collector follows'
                                : FILL_WORDS[fill]}
                        </li>
                    ))}
            </ul>
            <div className="struct-rows">
                <div className="struct-row struct-ruler" aria-hidden="true">
                    <span className="mute small struct-ruler-label">In front of it</span>
                    <span className="struct-bytes">
                        {Array.from({ length: shown }, (_, offset) => (
                            <span key={offset} className={`struct-ruler-at mono${offset > 0 && offset % pointerSize === 0 ? ' word' : ''}`}>
                                {offset % pointerSize === 0 ? offsetText(offset, expert) : ''}
                            </span>
                        ))}
                    </span>
                    <span className="mute small">After it</span>
                </div>
                <div className="struct-row struct-names" aria-hidden="true">
                    <span className="mute small struct-ruler-label">Its fields</span>
                    <StructNames shape={shape} shown={shown} pointerSize={pointerSize} />
                    <span />
                </div>
                {rows.map((row) => (
                    <div key={row.where} className="struct-row" role="group" aria-label={label(row)}>
                        <span className="struct-where">
                            <span>{row.where}</span>
                            <span className="small mute"> · offset 0 at {row.first}</span>
                        </span>
                        <span className="struct-before" aria-hidden="true">
                            {row.before.map((b) => (
                                <span key={b.name} className={`struct-block${b.bytes === null ? ' open' : ' fill-runtime'}`}>
                                    {b.name}
                                    {b.bytes !== null && <span className="small mute"> {b.bytes}</span>}
                                </span>
                            ))}
                        </span>
                        <StructBytes shape={shape} shown={shown} pointerSize={pointerSize} />
                        <span className="struct-after" aria-hidden="true">
                            {end > shown && <span className="struct-block open">{plural(end - shown, 'more byte')}</span>}
                            {row.after !== null && <span className="struct-block open">{row.after}</span>}
                        </span>
                    </div>
                ))}
            </div>
        </>
    );
}

/** Each field's name over its bytes, as wide as they are; a name too long for them is cut, whole in its title. */
function StructNames({ shape, shown, pointerSize }: { shape: Shape; shown: number; pointerSize: number }) {
    const expert = useExpert();
    return (
        <span className="struct-bytes">
            {shape.parts
                .filter((part) => part.offset < shown)
                .map((part) => {
                    const size = Math.min(part.offset + part.size, shown) - part.offset;
                    const words = Array.from({ length: size - 1 }, (_, i) => part.offset + 1 + i).filter((offset) => offset % pointerSize === 0).length;
                    const name = part.kind === 'padding' ? '' : ((expert ? fieldOf(shape, part)?.storedName : null) ?? part.field ?? '');
                    return (
                        <span
                            key={part.offset}
                            className={`struct-name mono${part.offset > 0 && part.offset % pointerSize === 0 ? ' word' : ''}`}
                            style={{ inlineSize: `calc(${String(size)} * 0.9rem + ${String((size - 1) * 2 + 3 * words)}px)` }}
                            title={name === '' ? undefined : name}
                        >
                            {name}
                        </span>
                    );
                })}
        </span>
    );
}

/** The struct's first bytes, each filled as what it holds, an edge where each field starts. */
function StructBytes({ shape, shown, pointerSize }: { shape: Shape; shown: number; pointerSize: number }) {
    const partAt = (offset: number) => shape.parts.find((p) => offset >= p.offset && offset < p.offset + p.size);
    return (
        <span className="struct-bytes" aria-hidden="true">
            {Array.from({ length: shown }, (_, offset) => {
                const part = partAt(offset);
                return (
                    <span
                        key={offset}
                        className={[
                            'struct-byte',
                            `fill-${fillOf(shape, part)}`,
                            part?.offset === offset ? 'starts' : '',
                            offset > 0 && offset % pointerSize === 0 ? 'word' : '',
                        ]
                            .filter((c) => c !== '')
                            .join(' ')}
                        title={part?.field ?? (part === undefined ? undefined : 'padding')}
                    />
                );
            })}
        </span>
    );
}

/** A column of the field table: its heading and where a field at an offset in the struct is there. */
interface PlaceColumn {
    readonly heading: string;
    readonly at: (offset: number) => ReactNode;
}

/** The struct's fields in offset order: their type and size, their offset in the struct, and where else they are. */
function StructFieldTable({ shape, columns }: { shape: Shape; columns: readonly PlaceColumn[] }) {
    const expert = useExpert();
    const parts = fieldParts(shape);
    const lastField = Math.max(0, ...shape.parts.filter((p) => p.kind !== 'padding').map((p) => p.offset + p.size));
    const between = shape.parts.filter((p) => p.kind === 'padding' && p.offset < lastField).reduce((sum, p) => sum + p.size, 0);
    const tail = shape.parts.filter((p) => p.kind === 'padding' && p.offset >= lastField).reduce((sum, p) => sum + p.size, 0);
    return (
        <>
            <div className="table-wrap">
                <table className="changes explore-table struct-fields">
                    <caption className="small mute">
                        Its fields in offset order
                        {between > 0 && `; ${plural(between, 'byte')} of padding between them keep${between === 1 ? 's' : ''} each aligned`}
                        {tail > 0 && `; ${plural(tail, 'byte')} after the last keep${tail === 1 ? 's' : ''} the next copy’s fields aligned`}
                    </caption>
                    <thead>
                        <tr>
                            <th scope="col">Field</th>
                            <th scope="col">Type</th>
                            <th scope="col">Bytes</th>
                            <th scope="col">In the struct</th>
                            {columns.map((c) => (
                                <th key={c.heading} scope="col">
                                    {c.heading}
                                </th>
                            ))}
                        </tr>
                    </thead>
                    <tbody>
                        {parts.map(({ part, field }) => (
                            <tr key={`${part.offset}-${part.field ?? ''}`}>
                                <th scope="row" className="mono">
                                    {(expert ? field?.storedName : null) ?? part.field}
                                </th>
                                <td className="mono">
                                    <FieldType field={field} />
                                </td>
                                <td className="num">{count(part.size)}</td>
                                <td className="mono num">{offsetText(part.offset, expert)}</td>
                                {columns.map((c) => (
                                    <td key={c.heading} className="mono">
                                        {c.at(part.offset)}
                                    </td>
                                ))}
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
        </>
    );
}

/** A field's type, linked to what the runtime keeps of it, and what it holds when that is not its value. */
function FieldType({ field }: { field: ShapeField | undefined }) {
    if (field === undefined || field.type === null) {
        return <span className="mute">not described</span>;
    }

    // A ref field's type as C# writes it, the type it points to named as any other.
    const name = isRefField(field) ? (
        <>
            ref <TypeName type={field.type.slice('ref '.length)} />
        </>
    ) : (
        <TypeName type={field.type} />
    );
    return (
        <>
            {field.typeMethodTable === null ? (
                name
            ) : (
                <PlaceLink to={runtimeTypePlace(field.typeMethodTable)} mono>
                    {name}
                </PlaceLink>
            )}
            {field.kind === 'reference' && <span className="small mute"> (a reference: the address of an object)</span>}
            {isRefField(field) && (
                <span className="small mute">
                    {' '}
                    (a ref field: a managed pointer into an object, the stack or other memory, which the garbage collector updates)
                </span>
            )}
            {field.kind === 'struct' && <span className="small mute"> (a struct whose fields are not listed)</span>}
        </>
    );
}

/**
 * The fields of each element of an array of structs, where the object's layout describes its elements: each element is
 * the struct's bytes, no header and no method table pointer, and element i starts at the first element's offset plus i
 * times the element's size.
 */
export function StructElementFields({
    report,
    part,
    element,
    unit = 0,
    name = '[0]',
}: {
    report: ObjectReport;
    part: LayoutPart;
    element: NonNullable<ObjectLayout['element']>;
    /** The element whose fields the table places, by its position in storage, and as its indexes name it. */
    unit?: number;
    name?: string;
}) {
    const expert = useExpert();
    const size = element.size ?? (part.count !== null && part.count > 0 ? part.size / part.count : null);
    const start = part.offset + unit * (size ?? 0);
    return (
        <div className="struct-elements">
            <p>
                Each element is a{' '}
                <span className="mono">
                    <TypeName type={element.type} />
                </span>
                {size !== null && ` of ${plural(size, 'byte')}`}: only its fields, no header word and no method table pointer, as in any place a struct is
                stored but a box. Element <i>i</i> starts at {offsetText(part.offset, expert)} +{' '}
                {size === null ? 'its size' : expert ? `0x${size.toString(16)}` : String(size)} × <i>i</i>; a field at offset <i>f</i> in the struct is at that
                address + <i>f</i>.
                {element.methodTable !== null && (
                    <>
                        {' '}
                        <PlaceLink to={runtimeTypePlace(element.methodTable)}>The struct wherever it is stored</PlaceLink>
                    </>
                )}
            </p>
            <StructFieldTable
                shape={element}
                columns={[{ heading: `In element ${name}, from the array’s address`, at: (offset) => offsetText(start + offset, expert) }]}
            />
            {expert && report.target !== null && element.methodTable !== null && (
                <Sos
                    commands={[`dumpvc ${element.methodTable} 0x${(BigInt(report.target.address) + BigInt(start)).toString(16)}`]}
                    note={`dumpvc reads element ${name} from the address of its first byte.`}
                />
            )}
        </div>
    );
}
