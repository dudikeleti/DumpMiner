// How a method table's bytes are drawn and read: rows of a pointer's bytes from the first byte of the garbage
// collector's descriptor in front of it, each byte with the part it belongs to, and the tests the runtime makes on its
// flags to tell an array, a string, a struct or an interface (methodtable.h).
import type { RuntimeReport } from '../host/protocol';

export type RuntimeType = NonNullable<RuntimeReport['type']>;
export type MethodTableLayout = NonNullable<RuntimeType['layout']>;
export type MethodTablePart = MethodTableLayout['parts'][number];
export type MethodTableBits = NonNullable<MethodTablePart['bits']>[number];
export type BitMeaning = MethodTableBits['meaning'];
export type StructShape = NonNullable<RuntimeType['struct']>;

/** A byte of the map: its offset from the table's address, its value as the dump holds it, and the part it belongs to. */
export interface TableCell {
    readonly offset: number;
    /** Two hexadecimal digits; null when the dump lacks the table's bytes. */
    readonly byte: string | null;
    /** The index in the layout's parts of the part the byte belongs to; -1 for none. */
    readonly part: number;
    /** Whether the byte starts its part. */
    readonly starts: boolean;
}

/** A row of the map: a pointer's bytes, from its offset. */
export interface TableRow {
    readonly offset: number;
    readonly cells: readonly TableCell[];
}

/** Where the bytes start, from the table's address: the descriptor's first byte, or the table's own. */
export const tableStart = (layout: MethodTableLayout): number => Math.min(0, ...layout.parts.map((p) => p.offset));

/** Where the parts end, from the table's address: the end of the fixed part. */
export const tableEnd = (layout: MethodTableLayout): number => Math.max(0, ...layout.parts.map((p) => p.offset + p.size));

/** The rows of the parts' bytes, a pointer's bytes to a row, from the descriptor's first byte. */
export function tableRows(layout: MethodTableLayout): TableRow[] {
    const start = tableStart(layout);
    const end = tableEnd(layout);
    const rows: TableRow[] = [];
    for (let row = start; row < end; row += layout.pointerSize) {
        const cells: TableCell[] = [];
        for (let offset = row; offset < Math.min(row + layout.pointerSize, end); offset++) {
            const part = layout.parts.findIndex((p) => offset >= p.offset && offset < p.offset + p.size);
            const i = offset - start;
            cells.push({
                offset,
                byte: layout.bytes === null ? null : layout.bytes.slice(i * 2, i * 2 + 2),
                part,
                starts: part >= 0 && layout.parts[part]?.offset === offset,
            });
        }

        rows.push({ offset: row, cells });
    }

    return rows;
}

/** A part's bytes as the dump holds them, lowest address first; null when the dump lacks them. */
export function tablePartBytes(layout: MethodTableLayout, part: MethodTablePart): string[] | null {
    const first = part.offset - tableStart(layout);
    if (layout.bytes === null || first < 0 || (first + part.size) * 2 > layout.bytes.length) {
        return null;
    }

    return Array.from({ length: part.size }, (_, i) => layout.bytes?.slice((first + i) * 2, (first + i) * 2 + 2) ?? '');
}

/** The run of bits that holds a meaning, in the part of the flags that has it. */
export function bitsOf(layout: MethodTableLayout, meaning: BitMeaning): { readonly part: MethodTablePart; readonly run: MethodTableBits } | null {
    for (const part of layout.parts) {
        const run = part.bits?.find((b) => b.meaning === meaning);
        if (run !== undefined) {
            return { part, run };
        }
    }

    return null;
}

/** A number of the part's bytes, read lowest byte first: precise to 53 bits, as the parts that are counts need. */
export function partNumber(part: MethodTablePart): number | null {
    return part.value === null ? null : Number(BigInt(part.value));
}

/** A part's value read as a signed number of its size, in two's complement: the descriptor's counts and sizes. */
export function signedOf(part: MethodTablePart): number | null {
    return part.value === null ? null : Number(BigInt.asIntN(part.size * 8, BigInt(part.value)));
}

/** The runtimes whose String test is only that a type has a component size and is no array (methodtable.h up to 2.2). */
const OLD_STRING_TEST: ReadonlySet<MethodTableLayout['format']> = new Set(['framework', 'core1', 'core20', 'core21']);

/** What the flags say a type is, by the tests the runtime makes on them. */
export interface TypeTests {
    /** HasComponentSize: the type's objects grow with a length. */
    readonly componentSize: number | null;
    /** The four category bits, 19 to 16. */
    readonly category: number | null;
    readonly array: boolean;
    /** For an array, whether of one dimension from 0 (T[]): category bit 17. */
    readonly singleDimension: boolean;
    readonly valueType: boolean;
    readonly interface: boolean;
    readonly string: boolean;
    /** Whether a string is also told by its component size of 2, from .NET Core 3.0. */
    readonly stringBySize: boolean;
    readonly containsPointers: boolean | null;
    readonly finalizer: boolean | null;
    /** A ref struct (IsByRefLike), which lives only on the stack: it has no box. */
    readonly byRefLike: boolean;
    /** Nullable<T>, whose box is its value's box, or null. */
    readonly nullable: boolean;
}

/**
 * The tests of methodtable.h: IsArray is (flags & 0x000C0000) == 0x00080000, IsValueType (flags & 0x000C0000) ==
 * 0x00040000, IsInterface (flags & 0x000F0000) == 0x000C0000, IsString HasComponentSize and not IsArray, and from .NET
 * Core 3.0 a component size of 2.
 */
export function typeTests(layout: MethodTableLayout): TypeTests {
    const has = bitsOf(layout, 'has-component-size')?.run.value === 1;
    const size = has ? (bitsOf(layout, 'component-size')?.run.value ?? null) : null;
    const category = bitsOf(layout, 'category')?.run.value ?? null;
    // No category bits read as a class's, 0000.
    const bits = category ?? 0;
    const array = (bits & 0xc) === 0x8;
    const stringBySize = !OLD_STRING_TEST.has(layout.format);
    const flag = (meaning: BitMeaning): boolean | null => {
        const found = bitsOf(layout, meaning);
        return found === null ? null : found.run.value === 1;
    };
    return {
        componentSize: size,
        category,
        array,
        singleDimension: array && (bits & 0x2) !== 0,
        valueType: (bits & 0xc) === 0x4,
        interface: bits === 0xc,
        string: has && !array && (!stringBySize || size === 2),
        stringBySize,
        containsPointers: flag('contains-pointers'),
        finalizer: flag('finalizer'),
        byRefLike: flag('by-ref-like') === true,
        nullable: layout.category === 'nullable',
    };
}

/** A run's bits as binary digits, highest first. */
export const runDigits = (run: MethodTableBits): string =>
    (run.high - run.low >= 31 ? BigInt(run.value) : BigInt(run.value) & ((1n << BigInt(run.high - run.low + 1)) - 1n))
        .toString(2)
        .padStart(run.high - run.low + 1, '0');

/** A run's mask in its word, as 0x and the word's hexadecimal digits. */
export function runMask(run: MethodTableBits, bytes: number): string {
    const width = BigInt(run.high - run.low + 1);
    const mask = ((1n << width) - 1n) << BigInt(run.low);
    return `0x${mask
        .toString(16)
        .toUpperCase()
        .padStart(bytes * 2, '0')}`;
}

/** The run a bit belongs to. */
export const runAt = (bits: readonly MethodTableBits[], bit: number): MethodTableBits | undefined => bits.find((b) => bit <= b.high && bit >= b.low);

/** A bit's own value, 0 or 1, in a word given as 0x and hexadecimal digits. */
export const bitIn = (value: string, bit: number): number => Number((BigInt(value) >> BigInt(bit)) & 1n);

/** Where a series of the descriptor ends, from the object's address, or null when it runs to the end of the elements. */
export const seriesEnd = (series: { readonly offset: number; readonly size: number | null }): number | null =>
    series.size === null ? null : series.offset + series.size;

/** An address plus a number of bytes, as 0x and hexadecimal digits. */
export const addressPlus = (address: string, bytes: number): string => `0x${(BigInt(address) + BigInt(bytes)).toString(16)}`;

/**
 * Where the first element of an array of one dimension from 0 starts, from the array's address: after the method table
 * pointer and the length, which a pointer's room holds on 64-bit and 32-bit alike.
 */
export const firstElementOffset = (pointerSize: number): number => 2 * pointerSize;

/** The size of a struct's box: its fields after the method table pointer, rounded up to a pointer, at least 3 pointers. */
export function boxSize(size: number, pointerSize: number): number {
    const aligned = Math.ceil(size / pointerSize) * pointerSize;
    return Math.max(aligned + 2 * pointerSize, 3 * pointerSize);
}
