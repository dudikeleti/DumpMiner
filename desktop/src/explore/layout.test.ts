import { describe, expect, it } from 'vitest';
import type { ObjectLayout } from '../host/protocol';
import {
    arrayBounds,
    binary,
    bitOf,
    codePoints,
    codePointText,
    codeUnit,
    elementIndexes,
    indexText,
    unitAt,
    unitRange,
    elementSize,
    headerBits,
    hexBytes,
    layoutEnd,
    layoutRows,
    littleEndian,
    maskText,
    offsetText,
    partBytes,
    runOf,
    shownBytes,
} from './layout';

/** A one-field object on 64-bit as a .NET 11 dump holds it: header word 0x00020004, an int field 2, then padding. */
const thinLocked: ObjectLayout = {
    pointerSize: 8,
    boxed: false,
    headerWord: 'wide',
    parts: [
        { offset: -8, size: 4, kind: 'header-padding', field: null, count: null },
        { offset: -4, size: 4, kind: 'header-word', field: null, count: null },
        { offset: 0, size: 8, kind: 'method-table', field: null, count: null },
        { offset: 8, size: 4, kind: 'field', field: 'Id', count: null },
        { offset: 12, size: 4, kind: 'padding', field: null, count: null },
    ],
    bytes: '00000000040002006881fca81b7f00000200000000000000',
    element: null,
    alignedSize: 24,
};

/** An int[3] {1, 22, 3}: its length, 4 unused bytes, then its elements; 36 bytes, which no padding rounds up. */
const ints: ObjectLayout = {
    pointerSize: 8,
    boxed: false,
    headerWord: 'wide',
    parts: [
        { offset: -8, size: 4, kind: 'header-padding', field: null, count: null },
        { offset: -4, size: 4, kind: 'header-word', field: null, count: null },
        { offset: 0, size: 8, kind: 'method-table', field: null, count: null },
        { offset: 8, size: 4, kind: 'array-length', field: null, count: null },
        { offset: 12, size: 4, kind: 'padding', field: null, count: null },
        { offset: 16, size: 12, kind: 'elements', field: null, count: 3 },
    ],
    bytes: '0000000000000000a00afca81b7f00000300000000000000010000001600000003000000',
    element: null,
    alignedSize: 40,
};

/** A layout's part by its index, which the test knows it has. */
function partOf(layout: ObjectLayout, index: number) {
    const part = layout.parts[index];
    if (part === undefined) {
        throw new Error(`no part ${String(index)}`);
    }

    return part;
}

describe("an object's bytes, as the memory layout draws them", () => {
    it('ends where its last part ends, and draws from the header slot in front of the address', () => {
        expect(layoutEnd(thinLocked)).toBe(16);
        expect(shownBytes(thinLocked, 512)).toBe(24);
        expect(layoutEnd(ints)).toBe(28);
        expect(shownBytes(ints, 512)).toBe(36);
        // The engine sends at most its limit of an object's bytes, and the map draws those it has.
        expect(shownBytes({ ...ints, bytes: (ints.bytes ?? '').slice(0, 32) }, 512)).toBe(16);
        // Without the dump's bytes the map still shows where each part is, up to its limit.
        expect(shownBytes({ ...ints, bytes: null }, 512)).toBe(36);
        expect(shownBytes({ ...ints, bytes: null }, 20)).toBe(20);
    });

    it("cuts the bytes into rows of a pointer's bytes, each byte with its part, its offset and the element it is in", () => {
        const rows = layoutRows(ints, shownBytes(ints, 512));
        expect(rows.map((r) => r.offset)).toEqual([-8, 0, 8, 16, 24]);
        expect(rows[0]?.cells.map((c) => c.part)).toEqual([0, 0, 0, 0, 1, 1, 1, 1]);
        expect(rows[0]?.cells.filter((c) => c.starts).map((c) => c.offset)).toEqual([-8, -4]);
        expect(rows[2]?.cells.map((c) => c.byte).join('')).toBe('0300000000000000');
        const elements = rows.slice(3).flatMap((r) => r.cells);
        expect(elements.map((c) => c.element)).toEqual([0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2]);
        expect(elements.filter((c) => c.starts).map((c) => c.offset)).toEqual([16, 20, 24]);
        // The last row holds only the object's last 4 bytes.
        expect(rows[4]?.cells).toHaveLength(4);
        expect(layoutRows({ ...ints, bytes: null }, 36)[1]?.cells.every((c) => c.byte === null)).toBe(true);
    });

    it("reads a part's bytes, lowest address first, and their number in little-endian", () => {
        const word = partOf(thinLocked, 1);
        const bytes = partBytes(thinLocked, word);
        expect(bytes).toEqual(['04', '00', '02', '00']);
        expect(littleEndian(bytes ?? [])).toBe(0x00020004n);
        expect(littleEndian(['ff', 'ff', 'ff', 'ff', 'ff', 'ff', 'ff', 'ff'])).toBe(0xffffffffffffffffn);
        expect(partBytes({ ...thinLocked, bytes: null }, word)).toBeNull();
        // A part past the bytes the map holds has none.
        expect(partBytes({ ...ints, bytes: (ints.bytes ?? '').slice(0, 48) }, partOf(ints, 5))).toBeNull();
        expect(elementSize(partOf(ints, 5))).toBe(4);
    });

    it('writes an offset signed, in decimal or as SOS prints offsets', () => {
        expect(offsetText(-8, false)).toBe('\u22128');
        expect(offsetText(-4, true)).toBe('\u22120x4');
        expect(offsetText(0, false)).toBe('+0');
        expect(offsetText(56, true)).toBe('+0x38');
    });
});

describe("the header word's bits, as each runtime lays them out (syncblk.h)", () => {
    const keys = (word: number, layout: ObjectLayout['headerWord']) =>
        headerBits(word, layout).map((b) => `${String(b.high)}-${String(b.low)} ${b.key}=${String(b.value)}`);

    it('reads a thin lock of .NET 7.0.11, 8.0 and later: the thread ID in bits 0-15, the recursion in 16-21', () => {
        expect(keys(0x00020004, 'wide')).toEqual([
            '31-31 unused=0',
            '30-30 finalizer-run=0',
            '29-29 gc-reserve=0',
            '28-28 spin-lock=0',
            '27-27 hash-or-index=0',
            '26-22 unused=0',
            '21-16 recursion=2',
            '15-0 thread-id=4',
        ]);
        expect(keys(0x0000ffff, 'wide').at(-1)).toBe('15-0 thread-id=65535');
    });

    it('reads a thin lock of .NET up to 7.0.10 and of .NET Framework: the thread ID in bits 0-9, the recursion in 10-15', () => {
        // Thread 4 entered 3 times, as .NET 6 writes it: (2 << 10) | 4.
        expect(keys(0x00000804, 'narrow').slice(-3)).toEqual(['26-16 former-app-domain=0', '15-10 recursion=2', '9-0 thread-id=4']);
        expect(keys(0x00050804, 'narrow-with-app-domain').slice(-3)).toEqual(['26-16 app-domain=5', '15-10 recursion=2', '9-0 thread-id=4']);
    });

    it('reads a hash code or a sync block index, whatever the runtime, once bit 27 is set', () => {
        // RuntimeHelpers.GetHashCode returned 58225482 for this object of the probe dump.
        for (const layout of ['wide', 'narrow', 'narrow-with-app-domain'] as const) {
            expect(keys(0x0f78734a, layout).slice(-3)).toEqual(['27-27 hash-or-index=1', '26-26 is-hash-code=1', '25-0 hash-code=58225482']);
            expect(keys(0x08000001, layout).slice(-2)).toEqual(['26-26 is-hash-code=0', '25-0 sync-block-index=1']);
        }
    });

    it("reads a string's bits 31 and 30 as one note of its characters on .NET Framework and .NET Core up to 3.1", () => {
        // STRING_STATE_FAST_OPS (0x80000000) on a string a thread holds, as .NET Framework lays out a thin lock.
        expect(headerBits(0x80000804, 'narrow-with-app-domain', true).map((b) => `${String(b.high)}-${String(b.low)} ${b.key}=${String(b.value)}`)).toEqual([
            '31-30 string-chars=2',
            '29-29 gc-reserve=0',
            '28-28 spin-lock=0',
            '27-27 hash-or-index=0',
            '26-16 app-domain=0',
            '15-10 recursion=2',
            '9-0 thread-id=4',
        ]);
        expect(headerBits(0xc0000000, 'narrow', true)[0]?.value).toBe(3);
        expect(headerBits(0x40000000, 'wide')[1]?.key).toBe('finalizer-run');
    });

    it('finds the run a bit is in, its value and its mask', () => {
        const runs = headerBits(0x0f78734a, 'wide');
        expect(runOf(runs, 27)?.key).toBe('hash-or-index');
        expect(runOf(runs, 0)?.key).toBe('hash-code');
        expect(runOf(runs, 25)).toBe(runOf(runs, 0));
        expect([bitOf(0x0f78734a, 27), bitOf(0x0f78734a, 31), bitOf(0x80000000, 31)]).toEqual([1, 0, 1]);
        expect([maskText(27), maskText(0), maskText(31)]).toEqual(['0x08000000', '0x00000001', '0x80000000']);
        expect([hexBytes(0x08000003n, 4), hexBytes(0x7f3a3a206e18n, 8), hexBytes(5n, 2)]).toEqual(['0x08000003', '0x00007f3a3a206e18', '0x0005']);
    });

    it('reads the flags above, and gives every bit to one run', () => {
        expect(keys(0x40000000, 'wide').slice(0, 2)).toEqual(['31-31 unused=0', '30-30 finalizer-run=1']);
        expect(keys(0x80000000, 'wide')[0]).toBe('31-31 unused=1');
        for (const word of [0, 0x00020004, 0x0f78734a, 0x08000001, 0xffffffff]) {
            for (const layout of ['wide', 'narrow', 'narrow-with-app-domain'] as const) {
                for (const strings of [false, true]) {
                    const runs = headerBits(word, layout, strings);
                    expect(runs.reduce((sum, run) => sum + run.high - run.low + 1, 0)).toBe(32);
                    expect(runs.map(binary).join('')).toBe((word >>> 0).toString(2).padStart(32, '0'));
                }
            }
        }
    });
});

/** An int[2, 3] whose indexes start at 5 and 10, as a .NET 11 dump holds it: lengths then lower bounds, then 0, 1, 2, 10, 11, 12. */
const grid: ObjectLayout = {
    pointerSize: 8,
    boxed: false,
    headerWord: 'wide',
    parts: [
        { offset: -8, size: 4, kind: 'header-padding', field: null, count: null },
        { offset: -4, size: 4, kind: 'header-word', field: null, count: null },
        { offset: 0, size: 8, kind: 'method-table', field: null, count: null },
        { offset: 8, size: 4, kind: 'array-length', field: null, count: null },
        { offset: 12, size: 4, kind: 'padding', field: null, count: null },
        { offset: 16, size: 16, kind: 'array-bounds', field: null, count: 2 },
        { offset: 32, size: 24, kind: 'elements', field: null, count: 6 },
    ],
    bytes:
        '0000000000000000' +
        '606eec524b7f0000' +
        '0600000000000000' +
        '02000000030000000500000' +
        '00a000000' +
        '00000000010000000200000' +
        '00a0000000b0000000c000000',
    element: null,
    alignedSize: 64,
};

describe("an array's dimensions and elements", () => {
    it('reads the lengths, then the lower bounds, of each dimension', () => {
        expect(arrayBounds(grid)).toEqual({ lengths: [2, 3], lowerBounds: [5, 10] });
    });

    it('gives an array without bounds one dimension from 0', () => {
        expect(arrayBounds(ints)).toEqual({ lengths: [3], lowerBounds: [0] });
    });

    it('finds the indexes of an element in storage, the last changing fastest', () => {
        const bounds = { lengths: [2, 3], lowerBounds: [5, 10] };
        expect([0, 1, 2, 3, 4, 5].map((i) => indexText(elementIndexes(i, bounds)))).toEqual(['[5][10]', '[5][11]', '[5][12]', '[6][10]', '[6][11]', '[6][12]']);
        expect(indexText(elementIndexes(3, { lengths: [2, 2, 2], lowerBounds: [0, 0, 0] }))).toEqual('[0][1][1]');
        expect(indexText(elementIndexes(2, { lengths: [4], lowerBounds: [7] }))).toEqual('[9]');
    });

    it('finds the element a byte is in, and the bytes of an element', () => {
        const elements = partOf(grid, 6);
        expect([32, 35, 36, 55].map((offset) => unitAt(elements, offset))).toEqual([0, 0, 1, 5]);
        expect(unitRange(elements, 4)).toEqual({ start: 48, size: 4 });
        expect(unitRange(partOf(grid, 3), 0)).toBeNull();
    });
});

describe("a string's code units", () => {
    // "a😀b": U+1F600 takes a surrogate pair.
    const units = [0x61, 0xd83d, 0xde00, 0x62];

    it('pairs a high surrogate with the low one after it', () => {
        expect(codeUnit(units, 1)).toEqual({ kind: 'high', codePoint: 0x1f600, high: 0xd83d, low: 0xde00 });
        expect(codeUnit(units, 2)).toEqual({ kind: 'low', codePoint: 0x1f600, high: 0xd83d, low: 0xde00 });
        expect(codeUnit(units, 0)).toEqual({ kind: 'single', codePoint: 0x61 });
    });

    it('calls a surrogate without its other half lone', () => {
        expect(codeUnit([0xd83d, 0x62], 0)).toEqual({ kind: 'lone' });
        expect(codeUnit([0x61, 0xde00], 1)).toEqual({ kind: 'lone' });
    });

    it('counts a surrogate pair as one character', () => {
        expect(codePoints(units)).toBe(3);
        expect(codePointText(0x61)).toBe('U+0061');
        expect(codePointText(0x1f600)).toBe('U+1F600');
    });
});
