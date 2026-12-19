// How an object's bytes are drawn: rows of a pointer's bytes from its header slot, each byte with the part it belongs
// to, and the header word cut into the bit fields the runtime gives it (syncblk.h).
import type { LayoutPart, ObjectLayout } from '../host/protocol';

/** A byte of the map: its offset from the object's address, its value as the dump holds it, and what it belongs to. */
export interface LayoutCell {
    readonly offset: number;
    /** Two hexadecimal digits; null when the dump lacks the object's bytes. */
    readonly byte: string | null;
    /** The index in the layout's parts of the part the byte belongs to. */
    readonly part: number;
    /** For a byte of an array's elements, the element's index. */
    readonly element: number | null;
    /** Whether the byte starts its part, or its element. */
    readonly starts: boolean;
}

/** A row of the map: a pointer's bytes, from its offset. */
export interface LayoutRow {
    readonly offset: number;
    readonly cells: readonly LayoutCell[];
}

/** Where the object's bytes end, from its address. */
export const layoutEnd = (layout: ObjectLayout): number => Math.max(...layout.parts.map((p) => p.offset + p.size));

/** The size of each element of an array's elements part. */
export const elementSize = (part: LayoutPart): number => (part.count !== null && part.count > 0 ? part.size / part.count : part.size);

/** How many of the object's bytes the map draws: all of them, or as many as the dump gave, at most the layout's limit. */
export function shownBytes(layout: ObjectLayout, limit: number): number {
    const total = layoutEnd(layout) + layout.pointerSize;
    return Math.min(total, layout.bytes === null ? limit : layout.bytes.length / 2);
}

/** The part a byte belongs to: the first that covers it, as an explicit layout can put two fields at the same bytes. */
export function partAt(layout: ObjectLayout, offset: number): number {
    return layout.parts.findIndex((p) => offset >= p.offset && offset < p.offset + p.size);
}

/** The rows of the bytes the map draws, a pointer's bytes to a row, from the header slot. */
export function layoutRows(layout: ObjectLayout, shown: number): LayoutRow[] {
    const start = -layout.pointerSize;
    const rows: LayoutRow[] = [];
    for (let row = 0; row < shown; row += layout.pointerSize) {
        const cells: LayoutCell[] = [];
        for (let i = row; i < Math.min(row + layout.pointerSize, shown); i++) {
            const offset = start + i;
            const index = partAt(layout, offset);
            const part = layout.parts[index];
            const element = part?.kind === 'elements' ? Math.floor((offset - part.offset) / elementSize(part)) : null;
            const starts = part !== undefined && (offset === part.offset || (element !== null && (offset - part.offset) % elementSize(part) === 0));
            cells.push({ offset, byte: layout.bytes?.slice(i * 2, i * 2 + 2) ?? null, part: index, element, starts });
        }

        rows.push({ offset: start + row, cells });
    }

    return rows;
}

/** A part's bytes as the dump holds them, lowest address first; null when the map does not hold them all. */
export function partBytes(layout: ObjectLayout, part: LayoutPart): string[] | null {
    const first = part.offset + layout.pointerSize;
    if (layout.bytes === null || (first + part.size) * 2 > layout.bytes.length) {
        return null;
    }

    return Array.from({ length: part.size }, (_, i) => layout.bytes?.slice((first + i) * 2, (first + i) * 2 + 2) ?? '');
}

/** Little-endian bytes read as one unsigned number; precise up to 53 bits. */
export function littleEndian(bytes: readonly string[]): bigint {
    return bytes.reduceRight((value, byte) => (value << 8n) | BigInt(Number.parseInt(byte, 16)), 0n);
}

/** What a run of the header word's bits holds. */
export type HeaderBitKey =
    | 'unused'
    | 'string-chars'
    | 'finalizer-run'
    | 'gc-reserve'
    | 'spin-lock'
    | 'hash-or-index'
    | 'is-hash-code'
    | 'hash-code'
    | 'sync-block-index'
    | 'app-domain'
    | 'former-app-domain'
    | 'recursion'
    | 'thread-id';

/** A run of the header word's bits, from its highest bit to its lowest, and the number it holds. */
export interface HeaderBits {
    readonly high: number;
    readonly low: number;
    readonly key: HeaderBitKey;
    readonly value: number;
}

/**
 * The header word's bit fields, highest first, as the runtime that wrote it lays them out. A string's bits 31 and 30 are
 * one field on .NET Framework and .NET Core up to 3.1 (`strings`), which note there what they found in its characters.
 */
export function headerBits(word: number, layout: ObjectLayout['headerWord'], strings = false): HeaderBits[] {
    const bits = (high: number, low: number, key: HeaderBitKey): HeaderBits => ({ high, low, key, value: (word >>> low) & (2 ** (high - low + 1) - 1) });
    const top = strings ? [bits(31, 30, 'string-chars')] : [bits(31, 31, 'unused'), bits(30, 30, 'finalizer-run')];
    const flags = [...top, bits(29, 29, 'gc-reserve'), bits(28, 28, 'spin-lock'), bits(27, 27, 'hash-or-index')];
    if ((word & 0x08000000) !== 0) {
        const hash = (word & 0x04000000) !== 0;
        return [...flags, bits(26, 26, 'is-hash-code'), bits(25, 0, hash ? 'hash-code' : 'sync-block-index')];
    }

    return layout === 'wide'
        ? [...flags, bits(26, 22, 'unused'), bits(21, 16, 'recursion'), bits(15, 0, 'thread-id')]
        : [
              ...flags,
              bits(26, 16, layout === 'narrow-with-app-domain' ? 'app-domain' : 'former-app-domain'),
              bits(15, 10, 'recursion'),
              bits(9, 0, 'thread-id'),
          ];
}

/** The bits of a run as binary digits, highest first. */
export const binary = (bits: HeaderBits): string => bits.value.toString(2).padStart(bits.high - bits.low + 1, '0');

/** An offset from the object's address, signed: decimal, or hexadecimal as SOS prints offsets. */
export function offsetText(offset: number, hex: boolean): string {
    const sign = offset < 0 ? '\u2212' : '+';
    const size = Math.abs(offset);
    return `${sign}${hex ? `0x${size.toString(16)}` : String(size)}`;
}

/** The run of bits a bit belongs to. */
export const runOf = (runs: readonly HeaderBits[], bit: number): HeaderBits | undefined => runs.find((run) => bit <= run.high && bit >= run.low);

/** A bit's own value, 0 or 1, in a 32-bit word. */
export const bitOf = (word: number, bit: number): number => (word >>> bit) & 1;

/** A 32-bit mask with only this bit set, as 0x and 8 hexadecimal digits. */
export const maskText = (bit: number): string => `0x${(2 ** bit).toString(16).padStart(8, '0')}`;

/** A number as 0x and two hexadecimal digits for each of its bytes. */
export const hexBytes = (value: bigint, bytes: number): string => `0x${value.toString(16).padStart(bytes * 2, '0')}`;

/** An array's dimensions as its bounds part holds them: the length of each, then the lower bound, its first index, of each. */
export interface ArrayBounds {
    readonly lengths: readonly number[];
    readonly lowerBounds: readonly number[];
}

/** A 4-byte signed number from little-endian bytes. */
const int32 = (bytes: readonly string[]): number => Number(BigInt.asIntN(32, littleEndian(bytes)));

/**
 * The lengths and lower bounds of an array's dimensions: from its bounds part, 4 bytes each (object.h, GetBoundsPtr and
 * GetLowerBoundsPtr); one dimension from 0 for an array without one (T[]). Null when the map lacks the bounds' bytes.
 */
export function arrayBounds(layout: ObjectLayout): ArrayBounds | null {
    const bounds = layout.parts.find((p) => p.kind === 'array-bounds');
    if (bounds === undefined) {
        const elements = layout.parts.find((p) => p.kind === 'elements');
        return { lengths: [elements?.count ?? 0], lowerBounds: [0] };
    }

    const bytes = partBytes(layout, bounds);
    const rank = bounds.count ?? 0;
    if (bytes?.length !== rank * 8) {
        return null;
    }

    const at = (i: number) => int32(bytes.slice(i * 4, i * 4 + 4));
    return { lengths: Array.from({ length: rank }, (_, d) => at(d)), lowerBounds: Array.from({ length: rank }, (_, d) => at(rank + d)) };
}

/** The indexes of the element at a position in storage, as C# writes them: the last index changes fastest. */
export function elementIndexes(position: number, bounds: ArrayBounds): number[] {
    const indexes: number[] = [];
    let rest = position;
    for (let d = bounds.lengths.length - 1; d >= 0; d--) {
        const length = Math.max(1, bounds.lengths[d] ?? 1);
        indexes.unshift((bounds.lowerBounds[d] ?? 0) + (rest % length));
        rest = Math.floor(rest / length);
    }

    return indexes;
}

/** An element's indexes in brackets, as dumparray prints them: [5][11]. */
export const indexText = (indexes: readonly number[]): string => indexes.map((i) => `[${String(i)}]`).join('');

/** The element, or the character, of a part a byte is in; 0 for any other part. */
export function unitAt(part: LayoutPart, offset: number): number {
    const size = part.kind === 'elements' ? elementSize(part) : part.kind === 'characters' ? 2 : 0;
    return size === 0 ? 0 : Math.max(0, Math.min((part.count ?? 1) - 1, Math.floor((offset - part.offset) / size)));
}

/** The bytes of an element or a character of a part: from its offset, this many. */
export function unitRange(part: LayoutPart, unit: number): { readonly start: number; readonly size: number } | null {
    const size = part.kind === 'elements' ? elementSize(part) : part.kind === 'characters' ? 2 : 0;
    return size === 0 ? null : { start: part.offset + unit * size, size };
}

/** What a UTF-16 code unit is to the code units around it. */
export type CodeUnit =
    | { readonly kind: 'single'; readonly codePoint: number }
    | { readonly kind: 'high' | 'low'; readonly codePoint: number; readonly high: number; readonly low: number }
    | { readonly kind: 'lone' };

const isHigh = (unit: number): boolean => unit >= 0xd800 && unit <= 0xdbff;
const isLow = (unit: number): boolean => unit >= 0xdc00 && unit <= 0xdfff;

/**
 * The character a code unit is, or is half of: a code point from U+10000 up takes two, a high surrogate (D800–DBFF)
 * then a low one (DC00–DFFF), and is 0x10000 + (high − 0xD800) × 0x400 + (low − 0xDC00). A surrogate without its other
 * half is lone: a string can hold one, though it is not valid UTF-16. Undefined where a code unit is not known.
 */
export function codeUnit(units: readonly (number | undefined)[], index: number): CodeUnit {
    const unit = units[index];
    const before = units[index - 1];
    const after = units[index + 1];
    const pair = (high: number, low: number) => 0x10000 + (high - 0xd800) * 0x400 + (low - 0xdc00);
    if (unit === undefined) {
        return { kind: 'lone' };
    }

    if (isHigh(unit)) {
        return after !== undefined && isLow(after) ? { kind: 'high', codePoint: pair(unit, after), high: unit, low: after } : { kind: 'lone' };
    }

    if (isLow(unit)) {
        return before !== undefined && isHigh(before) ? { kind: 'low', codePoint: pair(before, unit), high: before, low: unit } : { kind: 'lone' };
    }

    return { kind: 'single', codePoint: unit };
}

/** A code point as Unicode writes it: U+ and at least four hexadecimal digits. */
export const codePointText = (codePoint: number): string => `U+${codePoint.toString(16).toUpperCase().padStart(4, '0')}`;

/** How many code points a string's code units make: a surrogate pair is one. */
export function codePoints(units: readonly number[]): number {
    let points = 0;
    for (let i = 0; i < units.length; i++) {
        points++;
        const next = units[i + 1];
        if (isHigh(units[i] ?? 0) && next !== undefined && isLow(next)) {
            i++;
        }
    }

    return points;
}
