import type { ReactNode } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it } from 'vitest';
import { setExpert } from '../app/expert';
import type { ObjectReport } from '../host/protocol';
import { textOf } from '../testing/text';
import {
    bitIn,
    boxSize,
    firstElementOffset,
    runDigits,
    runMask,
    tablePartBytes,
    tableRows,
    typeTests,
    type MethodTableBits,
    type MethodTableLayout,
    type MethodTablePart,
    type RuntimeType,
    type StructShape,
} from './method-table';
import { baseSizePieces, MethodTableMemory } from './MethodTableView';
import { StructElementFields, StructPlacements } from './StructLayoutView';

afterEach(() => setExpert(false));

/** A part of a synthetic table, its value as 0x and its size's hexadecimal digits. */
function part(
    offset: number,
    size: number,
    kind: MethodTablePart['kind'],
    member: string,
    value: bigint,
    extra: Partial<MethodTablePart> = {},
): MethodTablePart {
    return {
        offset,
        size,
        kind,
        member,
        value: `0x${BigInt.asUintN(size * 8, value)
            .toString(16)
            .padStart(size * 2, '0')}`,
        bits: null,
        target: null,
        targetName: null,
        ...extra,
    };
}

const run = (high: number, low: number, meaning: MethodTableBits['meaning'], name: string | null, value: number): MethodTableBits => ({
    high,
    low,
    meaning,
    name,
    value,
});

/** The parts' bytes, lowest address first, as the dump holds them. */
const bytesOf = (parts: readonly MethodTablePart[]): string =>
    parts
        .map((p) =>
            BigInt(p.value ?? '0')
                .toString(16)
                .padStart(p.size * 2, '0')
                .match(/../g)
                ?.toReversed()
                .join(''),
        )
        .join('');

/** A layout of 64-bit .NET 11 from its parts. */
function layoutOf(
    parts: MethodTablePart[],
    category: MethodTableLayout['category'],
    gcDescriptor: MethodTableLayout['gcDescriptor'] = null,
): MethodTableLayout {
    return { pointerSize: 8, format: 'net11', formatKnown: true, category, parts, bytes: bytesOf(parts), gcDescriptor };
}

/** The fixed part after the flags and the base size, with one slot that differs by type. */
const fixed = (slot: MethodTablePart, flags2 = 0n) => [
    part(8, 4, 'flags2-and-token', 'm_dwFlags2', flags2, {
        bits: [run(31, 8, 'token', 'enum_flag_TokenMask', Number(flags2 >> 8n)), run(7, 0, 'unused', null, Number(flags2 & 0xffn))],
    }),
    part(12, 2, 'virtual-count', 'm_wNumVirtuals', 4n),
    part(14, 2, 'interface-count', 'm_wNumInterfaces', 0n),
    part(16, 8, 'parent', 'm_pParentMethodTable', 0x7f0000a01000n, { targetName: 'System.ValueType' }),
    part(24, 8, 'module', 'm_pModule', 0x7f0000b02000n, { targetName: 'Shapes.dll' }),
    part(32, 8, 'auxiliary-data', 'm_pAuxiliaryData', 0x7f0000c03000n),
    part(40, 8, 'class-or-canonical', 'm_pEEClass', 0x7f0000c04000n),
    slot,
    part(56, 8, 'interface-map', 'm_pInterfaceMap', 0n),
];

/** The flags of a struct, of a struct's array, of a string and of a ref struct, with the runs .NET 11 names. */
const flagsOf = (value: number, componentSize: boolean, low: MethodTableBits[] = []) =>
    part(0, 4, 'flags', 'm_dwFlags', BigInt(value), {
        bits: [
            run(31, 31, 'has-component-size', 'enum_flag_HasComponentSize', value >>> 31),
            run(30, 25, 'unused', null, 0),
            run(24, 24, 'contains-pointers', 'enum_flag_ContainsGCPointers', (value >>> 24) & 1),
            run(23, 21, 'unused', null, 0),
            run(20, 20, 'finalizer', 'enum_flag_HasFinalizer', (value >>> 20) & 1),
            run(19, 16, 'category', 'enum_flag_Category_ValueType', (value >>> 16) & 0xf),
            ...(componentSize ? [run(15, 0, 'component-size', 'component size', value & 0xffff)] : low),
        ],
    });

/** Shapes.Nested[]: 32-byte structs with one reference each, at +8 in the struct; the descriptor repeats per element. */
const nestedArray = layoutOf(
    [
        part(-24, 8, 'gc-repeating-run', 'val_serie[0]', (24n << 32n) | 1n),
        part(-16, 8, 'gc-series-offset', 'series[0].startoffset', 24n),
        part(-8, 8, 'gc-series-count', 'NumSeries', -1n),
        flagsOf(0x810a0020, true),
        part(4, 4, 'base-size', 'm_BaseSize', 24n),
        ...fixed(part(48, 8, 'element-type', 'm_ElementTypeHnd', 0x7f0000d05000n, { targetName: 'Shapes.Nested' })),
    ],
    'single-dimension-array',
    { repeats: true, series: [{ offset: 24, size: 8, stored: 1, skip: 24 }] },
);

/** Shapes.Nested: its box, 48 bytes, holds one reference at +16, after the method table pointer and 8 bytes of fields. */
const nested = layoutOf(
    [
        part(-24, 8, 'gc-series-size', 'series[0].seriessize', -40n),
        part(-16, 8, 'gc-series-offset', 'series[0].startoffset', 16n),
        part(-8, 8, 'gc-series-count', 'NumSeries', 1n),
        flagsOf(0x01040000, false, [
            run(15, 12, 'unused', null, 0),
            run(11, 11, 'register-passed-struct', 'enum_flag_IsRegStructPassed', 0),
            run(10, 0, 'unused', null, 0),
        ]),
        part(4, 4, 'base-size', 'm_BaseSize', 48n),
        ...fixed(part(48, 8, 'unused', 'm_pPerInstInfo', 0n), 9n << 8n),
    ],
    'value-type',
    { repeats: false, series: [{ offset: 16, size: 8, stored: -40, skip: null }] },
);

/** System.String: a component size of 2, and 22 bytes stored as its base size, the null character's 2 included. */
const string = layoutOf(
    [flagsOf(0x80000002, true), part(4, 4, 'base-size', 'm_BaseSize', 22n), ...fixed(part(48, 8, 'unused', 'm_pPerInstInfo', 0n), 0x90n << 8n)],
    'class',
);

/** A ref struct: IsByRefLike set in the low flags. */
const span = layoutOf(
    [
        flagsOf(0x00041000, false, [run(15, 13, 'unused', null, 0), run(12, 12, 'by-ref-like', 'enum_flag_IsByRefLike', 1), run(11, 0, 'unused', null, 0)]),
        part(4, 4, 'base-size', 'm_BaseSize', 32n),
        ...fixed(part(48, 8, 'per-instance-info', 'm_pPerInstInfo', 0x7f0000e06000n)),
    ],
    'value-type',
);

const structShape = (name: string, size: number | null, parts: StructShape['parts'], fields: StructShape['fields']): StructShape => ({
    type: name,
    methodTable: '0x7f0000d05000',
    size,
    sizeFrom: size === null ? null : 'fields',
    sizeNote: size === null ? 'other-layout' : null,
    parts,
    fields,
});

const field = (name: string, type: string, kind: 'value' | 'reference'): StructShape['fields'][number] => ({
    name,
    storedName: null,
    type,
    typeMethodTable: null,
    kind,
    structNote: null,
});

const nestedShape = structShape(
    'Shapes.Nested',
    32,
    [
        { offset: 0, size: 2, kind: 'field', field: 'T', count: null },
        { offset: 2, size: 1, kind: 'field', field: 'S.B', count: null },
        { offset: 3, size: 5, kind: 'padding', field: null, count: null },
        { offset: 8, size: 8, kind: 'field', field: 'M.C', count: null },
        { offset: 16, size: 8, kind: 'field', field: 'M.B', count: null },
        { offset: 24, size: 4, kind: 'field', field: 'M.A', count: null },
        { offset: 28, size: 1, kind: 'field', field: 'M.D', count: null },
        { offset: 29, size: 3, kind: 'padding', field: null, count: null },
    ],
    [
        field('S.B', 'System.Byte', 'value'),
        field('M.A', 'System.Int32', 'value'),
        field('M.B', 'System.Int64', 'value'),
        field('M.C', 'System.Object', 'reference'),
        field('M.D', 'System.Byte', 'value'),
        field('T', 'System.Int16', 'value'),
    ],
);

/** A runtime type around a layout, with the values the data access library gives. */
function typeOf(name: string, layout: MethodTableLayout, baseSize: number, componentSize: number, struct: RuntimeType['struct'] = null): RuntimeType {
    return { name, methodTable: '0x7f0000d05000', baseSize, componentSize, layout, struct } as unknown as RuntimeType;
}

const text = (node: ReactNode) => textOf(renderToStaticMarkup(node));

describe('method table bytes', () => {
    it('draws the bytes a pointer to a row from the descriptor, and reads each part where it lies', () => {
        const rows = tableRows(nestedArray);
        expect(rows.map((r) => r.offset)).toEqual([-24, -16, -8, 0, 8, 16, 24, 32, 40, 48, 56]);
        expect(rows[0]?.cells.map((c) => c.byte).join('')).toBe('0100000018000000');
        expect(rows[3]?.cells.filter((c) => c.starts).map((c) => c.offset)).toEqual([0, 4]);
        const flags = nestedArray.parts.find((p) => p.kind === 'flags');
        expect(flags && tablePartBytes(nestedArray, flags)).toEqual(['20', '00', '0a', '81']);
        expect(flags && tablePartBytes({ ...nestedArray, bytes: null }, flags)).toBeNull();
    });

    it("tells an array, a string, a struct and a ref struct by methodtable.h's tests", () => {
        expect(typeTests(nestedArray)).toMatchObject({
            componentSize: 32,
            array: true,
            singleDimension: true,
            string: false,
            valueType: false,
            containsPointers: true,
        });
        expect(typeTests(nested)).toMatchObject({ componentSize: null, array: false, valueType: true, byRefLike: false, nullable: false });
        expect(typeTests(string)).toMatchObject({ componentSize: 2, string: true, stringBySize: true, valueType: false });
        expect(typeTests(span)).toMatchObject({ valueType: true, byRefLike: true });
        // Up to .NET Core 2.2 a string is any type with a component size that is no array, whatever the size.
        const old = { ...string, format: 'core21' as const, parts: string.parts.map((p) => (p.kind === 'flags' ? flagsOf(0x80000004, true) : p)) };
        expect(typeTests(old)).toMatchObject({ string: true, stringBySize: false });
        expect(typeTests({ ...old, format: 'core3' })).toMatchObject({ string: false });
    });

    it('reads bits, masks and sizes', () => {
        expect(runDigits(run(19, 16, 'category', null, 0xa))).toBe('1010');
        expect(runMask(run(19, 16, 'category', null, 0xa), 4)).toBe('0x000F0000');
        expect(runMask(run(63, 32, 'nullable-value-size', null, 4), 8)).toBe('0xFFFFFFFF00000000');
        expect(bitIn('0x810a0020', 31)).toBe(1);
        expect(bitIn('0x810a0020', 30)).toBe(0);
        // A box is the struct's bytes after the method table pointer, rounded up to a pointer, at least 3 pointers.
        expect([boxSize(1, 8), boxSize(8, 8), boxSize(32, 8), boxSize(12, 4)]).toEqual([24, 24, 48, 20]);
        expect([firstElementOffset(8), firstElementOffset(4)]).toEqual([16, 8]);
    });

    it('says how the runtime tells an array of structs, and where its elements hold references', () => {
        const shown = text(<MethodTableMemory type={typeOf('Shapes.Nested[]', nestedArray, 24, 32)} />);
        expect(shown).toContain('which every object of it points to');
        expect(shown).toContain('read as .NET 11 lays it out, the latest layout DumpMiner knows');
        // The flags are described first, with the component size their low bits hold.
        expect(shown).toContain('Flags m_dwFlagsbytes +0 to +3 from the method table’s address, 4 bytes: 20 00 0a 81');
        expect(shown).toContain('Its lowest 16 bits are not flags here: they hold the component size, 32 bytes.');
        expect(shown).toContain('= 0x810a0020');
        // The plain view lists the bits that are set; the others are a button away.
        expect(shown).toContain('The bits that are set, with the category and the component size, from the highest');
        // A single bit's row says nothing after its meaning: the bit's value is in its own column.
        expect(shown).toContain('241Its objects hold references: the garbage collector’s descriptor is in front of the table19–16');
        expect(shown).toContain('Show the 3 runs of bits that are 0 too');
        expect(shown).toContain('Is it an array?the category’s two high bits are 10yes, of one dimension from 0: bit 17 is 1');
        expect(shown).toContain('Is it a string?it has a component size of 2 and is not an arrayno');
        expect(shown).toContain('bit 24, ContainsGCPointers, is 1yes');
        expect(shown).toContain(
            'In each element, from +24 for the first element: 1 reference, then 24 bytes skipped, so the pattern repeats every 32 bytes, an element’s size.',
        );
        expect(shown).not.toContain('dumpmt');

        setExpert(true);
        const expert = text(<MethodTableMemory type={typeOf('Shapes.Nested[]', nestedArray, 24, 32)} />);
        expect(expert).toContain('enum_flag_HasComponentSize0x80000000');
        expect(expert).toContain('GetFlag(enum_flag_Category_Array_Mask) == enum_flag_Category_Array\n(m_dwFlags & 0x000C0000) == 0x00080000');
        expect(expert).toContain('The runtime answers a test of those flags from a constant instead, enum_flag_StringArrayValues.');
        expect(expert).toContain('in WinDbg and cdb: dq 0x7f0000d04fe8 L0n11.');
        expect(expert).toContain('dumpmt 0x7f0000d05000');
        expect(expert).toContain('dq -c 11 0x7f0000d04fe8');
        expect(expert).toContain('Bits from the highest');
    });

    it("explains a struct's base size as its box's, and a string's as SOS gives it", () => {
        const struct = text(<MethodTableMemory type={typeOf('Shapes.Nested', nested, 48, 0)} />);
        expect(struct).toContain('which each box of it points to');
        expect(struct).toContain('From +16 to +23: 1 reference (stored as −40: its 8 bytes less the base size, 48).');
        expect(struct).toContain('Is it a struct?the category’s two high bits are 01yes: its objects on the heap are boxes');

        const ref = text(<MethodTableMemory type={typeOf('System.Span<System.Int32>', span, 32, 0)} />);
        expect(ref).toContain('yes, a ref struct: it lives only on the stack, never on the heap');
        expect(ref).toContain('which no object points to: a ref struct is never boxed');
        expect(ref).toContain('A ref struct, which lives only on the stack');
        expect(ref).not.toContain('lives only on the stack: yes');
    });

    it('adds a base size up from its pieces', () => {
        const pieces = (type: RuntimeType, layout: MethodTableLayout, n: number) => baseSizePieces(type, layout, n).map((p) => `${p.name} ${String(p.bytes)}`);
        expect(pieces(typeOf('Shapes.Nested[]', nestedArray, 24, 32), nestedArray, 24)).toEqual([
            'header slot 8',
            'method table pointer 8',
            'length 4',
            'padding 4',
        ]);
        expect(pieces(typeOf('System.String', string, 20, 2), string, 22)).toEqual(['header slot 8', 'method table pointer 8', 'length 4', 'null character 2']);
        expect(pieces(typeOf('Shapes.Nested', nested, 48, 0, nestedShape), nested, 48)).toEqual(['header slot 8', 'method table pointer 8', 'the struct 32']);
        const object = layoutOf(
            [flagsOf(0, false), part(4, 4, 'base-size', 'm_BaseSize', 24n), ...fixed(part(48, 8, 'unused', 'm_pPerInstInfo', 0n))],
            'class',
        );
        expect(pieces({ ...typeOf('System.Object', object, 24, 0), instanceFields: 0 }, object, 24)).toEqual([
            'header slot 8',
            'method table pointer 8',
            'empty 8',
        ]);
    });
});

describe('a struct wherever it is stored', () => {
    it('lines up its first byte in a box, an array element and a field, with each field’s offset from each address', () => {
        const shown = text(<StructPlacements type={typeOf('Shapes.Nested', nested, 48, 0, nestedShape)} pointerSize={8} />);
        expect(shown).toContain('they are the same 32 bytes, from its first field at offset 0');
        expect(shown).toContain('Boxed: an object on the heap · offset 0 at the box’s address +8');
        expect(shown).toContain('Element [i] of an array, Shapes.Nested[] · offset 0 at the array’s address +16 + 32 × i');
        expect(shown).toContain('Header 8Method table 8Length 4Padding 4');
        // The legend names the fills, and each field's name is over its bytes.
        expect(shown).toContain('A value: a number, a bool, a char, an enum or a pointerA reference: an object’s addressPadding');
        expect(shown).toContain('Its fieldsTS.BM.CM.BM.AM.D');
        // Field, type, bytes, in the struct, in a box, in element i.
        expect(shown).toContain('M.Cobject (a reference: the address of an object)8+8+16+24 + 32 × i');
        expect(shown).toContain('M.Dbyte1+28+36+44 + 32 × i');
        expect(shown).toContain('5 bytes of padding between them keep each aligned; 3 bytes after the last keep the next copy’s fields aligned');
        expect(shown).toContain('Its boxes on the heap');
    });

    it('draws no box for a ref struct or a Nullable, and no array for a ref struct', () => {
        const ref = text(
            <StructPlacements type={typeOf('System.Span<System.Int32>', span, 32, 0, { ...nestedShape, type: 'System.Span<System.Int32>' })} pointerSize={8} />,
        );
        expect(ref).toContain('It is a ref struct');
        expect(ref).not.toContain('Boxed');
        expect(ref).not.toContain('Element [i]');
        expect(ref).toContain('A field of another ref struct, or a local on the stack · offset 0 at the local’s address, or the holder’s address');

        const nullable = layoutOf(nested.parts, 'nullable');
        const shown = text(<StructPlacements type={typeOf('System.Nullable<Shapes.Nested>', nullable, 48, 0, nestedShape)} pointerSize={8} />);
        expect(shown).toContain('It is never boxed as itself');
        expect(shown).not.toContain('Boxed');
        expect(shown).toContain('Element [i] of an array');
        expect(shown).not.toContain('Its boxes on the heap');
    });

    it('names a ref field as C# does, and fills it as an address the garbage collector follows', () => {
        const spanShape = structShape(
            'System.Span<System.Int32>',
            16,
            [
                { offset: 0, size: 8, kind: 'field', field: '_reference', count: null },
                { offset: 8, size: 4, kind: 'field', field: '_length', count: null },
                { offset: 12, size: 4, kind: 'padding', field: null, count: null },
            ],
            [field('_reference', 'ref System.Int32', 'value'), field('_length', 'System.Int32', 'value')],
        );
        setExpert(true);
        const shown = text(<StructPlacements type={typeOf('System.Span<System.Int32>', span, 32, 0, spanShape)} pointerSize={8} />);
        expect(shown).toContain('A reference, or a ref field: an address the garbage collector follows');
        expect(shown).toContain('ref System.Int32 (a ref field: a managed pointer');
        expect(shown).toContain(
            'dumpvc reads a struct where it is stored, from the address of its first byte: a local’s address, or the holder’s address + the field’s offset.',
        );
    });

    it('says why a struct has no size: the metadata that sets its packing is in neither the dump nor a file', () => {
        const unknown: StructShape = { ...nestedShape, size: null, sizeFrom: null, sizeNote: 'no-metadata' };
        const shown = text(<StructPlacements type={typeOf('Shapes.Nested', nested, 48, 0, unknown)} pointerSize={8} />);
        expect(shown).toContain(
            'DumpMiner cannot tell its size: its type is laid out sequentially or explicitly, so the packing and size in its metadata decide it',
        );
        expect(shown).not.toContain('aligned for vector instructions');
        expect(shown).not.toContain('The size comes from');
    });

    it("lists an array element's fields from the array's address", () => {
        const report = { target: { address: '0x7f0010000000' } } as unknown as ObjectReport;
        const elements = { offset: 16, size: 96, kind: 'elements' as const, field: null, count: 3 };
        setExpert(true);
        const shown = text(<StructElementFields report={report} part={elements} element={nestedShape} />);
        expect(shown).toContain('Element i starts at +0x10 + 0x20 × i');
        expect(shown).toContain('M.CSystem.Object (a reference: the address of an object)8+0x8+0x18');
        expect(shown).toContain('dumpvc 0x7f0000d05000 0x7f0010000010');
    });
});
