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
