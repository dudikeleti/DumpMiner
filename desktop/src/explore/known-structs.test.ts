import { describe, expect, it } from 'vitest';
import type { InlineStruct, ObjectField } from '../host/protocol';
import { dateTimeOffsetText, dateTimeText, decimalText, fieldRows, guidText, holders, knownElement, timeSpanText, tokenModule } from './known-structs';

/** Each value's fields, as reflection reads them on .NET 11, and the value's own ToString() with the invariant culture. */
describe('a struct of the base library read from its fields', () => {
    it('reads a decimal with its scale, sign and all 96 bits', () => {
        const cases: [flags: string, hi: string, lo: string, text: string][] = [
            ['0', '0', '100', '100'],
            ['131072', '0', '150', '1.50'],
            ['-2147352576', '0', '150', '-1.50'],
            ['0', '0', '0', '0'],
            ['262144', '0', '1', '0.0001'],
            ['0', '4294967295', '18446744073709551615', '79228162514264337593543950335'],
            ['-2147483648', '4294967295', '18446744073709551615', '-79228162514264337593543950335'],
            ['589824', '0', '123456789987654321', '123456789.987654321'],
            ['-2147287040', '0', '0', '0.000'],
        ];
        for (const [flags, hi, lo, text] of cases) {
            expect(decimalText(BigInt(flags), (BigInt(hi) << 64n) | BigInt(lo))).toBe(text);
        }

        // A scale above 28, or a bit the runtime keeps zero, is no decimal.
        expect(decimalText(29n << 16n, 1n)).toBeNull();
        expect(decimalText(1n, 1n)).toBeNull();
    });

    it('reads a DateTime with its kind, to the tick', () => {
        expect(dateTimeText(5251015420278622471n)).toBe('2026-12-15 14:03:05.1234567 UTC');
        expect(dateTimeText(0n)).toBe('0001-01-01 00:00:00, no time zone');
        expect(dateTimeText(3155378975999999999n)).toBe('9999-12-31 23:59:59.9999999, no time zone');
        expect(dateTimeText(9844586175454775808n)).toBe('1969-07-20 20:17:40, local time');
        expect(dateTimeText(630822816005000000n)).toBe('2000-01-01 00:00:00.5, no time zone');
        expect(dateTimeText(3155378976000000000n)).toBeNull();
    });

    it('reads a DateTimeOffset as the clock time at its offset', () => {
        expect(dateTimeOffsetText(639329401850000000n, 60)).toBe('2026-12-15 15:03:05 +01:00');
        expect(dateTimeOffsetText(639028422000000000n, -330)).toBe('2026-01-01 00:00:00 -05:30');
        expect(dateTimeOffsetText(639028422000000000n, 15 * 60)).toBeNull();
    });

    it('reads a TimeSpan as TimeSpan.ToString() writes it', () => {
        expect(timeSpanText(300000000n)).toBe('00:00:30');
        expect(timeSpanText(1296000000005n)).toBe('1.12:00:00.0000005');
        expect(timeSpanText(-54000000000n)).toBe('-01:30:00');
        expect(timeSpanText(0n)).toBe('00:00:00');
        expect(timeSpanText(9223372036854775807n)).toBe('10675199.02:48:05.4775807');
        expect(timeSpanText(-9223372036854775808n)).toBe('-10675199.02:48:05.4775808');
    });

    it('reads a Guid from its signed fields', () => {
        expect(guidText(-132296786n, 32236n, 4560n, [167n, 101n, 0n, 160n, 201n, 30n, 107n, 246n])).toBe('f81d4fae-7dec-11d0-a765-00a0c91e6bf6');
        expect(
            guidText(
                -1n,
                -1n,
                -1n,
                Array.from({ length: 8 }, () => 255n),
            ),
        ).toBe('ffffffff-ffff-ffff-ffff-ffffffffffff');
        expect(
            guidText(
                0n,
                0n,
                0n,
                Array.from({ length: 8 }, () => 0n),
            ),
        ).toBe('00000000-0000-0000-0000-000000000000');
    });
});

const field = (name: string, type: string | null, value: string | null, offset: number, kind: ObjectField['kind'] = 'value'): ObjectField => ({
    name,
    storedName: null,
    declaringType: null,
    type,
    typeMethodTable: null,
    offset,
    token: null,
    kind,
    structNote: null,
    value,
    enumMember: null,
    address: null,
    objectType: null,
});

const names = (fields: readonly ObjectField[]) =>
    fieldRows(fields).map((row) => (row.kind === 'field' ? row.field.name : `${row.struct.name}: ${row.struct.type} = ${row.struct.value}`));

describe('fieldRows', () => {
    it('makes each struct of a known layout one row, the struct that holds others first, and leaves the rest as they are', () => {
        const fields = [
            field('Name', null, null, 8, 'reference'),
            field('Balance._flags', 'System.Int32', '131072', 16),
            field('Balance._hi32', 'System.UInt32', '0', 20),
            field('Balance._lo64', 'System.UInt64', '150', 24),
            field('Opened._dateTime._dateData', 'System.UInt64', '639329401850000000', 32),
            field('Opened._offsetMinutes', 'System.Int32', '60', 40),
            field('Limit.hasValue', 'System.Boolean', 'true', 48),
            field('Limit.value._ticks', 'System.Int64', '300000000', 56),
            field('Pair.Left._dateData', 'System.UInt64', '0', 64),
            field('Pair.Right', 'System.Int32', '7', 72),
            field('Count', 'System.Int32', '3', 76),
        ];
        expect(names(fields)).toEqual([
            'Name',
            'Balance: System.Decimal = 1.50',
            'Opened: System.DateTimeOffset = 2026-12-15 15:03:05 +01:00',
            'Limit: System.Nullable<System.TimeSpan> = 00:00:30',
            'Pair.Left: System.DateTime = 0001-01-01 00:00:00, no time zone',
            'Pair.Right',
            'Count',
        ]);
        const balance = fieldRows(fields)[1];
        expect(balance?.kind === 'known' && balance.struct.offset).toBe(16);
        expect(balance?.kind === 'known' && balance.struct.parts.map((p) => p.name)).toEqual(['Balance._flags', 'Balance._hi32', 'Balance._lo64']);
    });

    it('gives each field that holds a struct a row of its own, with the struct of a known layout, and names the module of its fields', () => {
        const holder = (name: string, offset: number, typeModule: string): InlineStruct => ({
            name,
            storedName: null,
            declaringType: null,
            type: null,
            typeMethodTable: null,
            typeModule,
            offset,
            token: null,
            address: `0x${(0x1000 + offset).toString(16)}`,
        });
        const fields = [
            field('Name', null, null, 8, 'reference'),
            field('Balance._flags', 'System.Int32', '131072', 16),
            field('Balance._hi32', 'System.UInt32', '0', 20),
            field('Balance._lo64', 'System.UInt64', '150', 24),
            field('Opened._dateTime._dateData', 'System.UInt64', '639329401850000000', 32),
            field('Opened._offsetMinutes', 'System.Int32', '60', 40),
            field('Pair.Left._dateData', 'System.UInt64', '0', 64),
            field('Pair.Right', 'System.Int32', '7', 72),
        ];
        const structs = holders([
            holder('Balance', 16, 'System.Private.CoreLib.dll'),
            holder('Opened', 32, 'System.Private.CoreLib.dll'),
            holder('Opened._dateTime', 32, 'System.Private.CoreLib.dll'),
            holder('Pair', 64, 'Shop.dll'),
            holder('Pair.Left', 64, 'System.Private.CoreLib.dll'),
        ]);
        const rows = fieldRows(fields, structs).map((row) =>
            row.kind === 'field'
                ? row.field.name
                : row.kind === 'struct'
                  ? `${row.holder.name} at ${row.holder.address}`
                  : `${row.struct.name} at ${row.holder?.address ?? '?'}`,
        );
        expect(rows).toEqual(['Name', 'Balance at 0x1010', 'Opened at 0x1020', 'Pair at 0x1040', 'Pair.Left at 0x1040', 'Pair.Right']);
        expect(fields.map((f) => tokenModule(f, structs))).toEqual([
            null,
            'System.Private.CoreLib.dll',
            'System.Private.CoreLib.dll',
            'System.Private.CoreLib.dll',
            'System.Private.CoreLib.dll',
            'System.Private.CoreLib.dll',
            'System.Private.CoreLib.dll',
            'Shop.dll',
        ]);
    });

    it('reads a nullable without a value as null, and one of a plain value as that value', () => {
        expect(names([field('A.hasValue', 'System.Boolean', 'false', 8), field('A.value', 'System.Int32', '0', 12)])).toEqual([
            'A: System.Nullable<System.Int32> = null',
        ]);
        expect(names([field('A.hasValue', 'System.Boolean', 'true', 8), field('A.value', 'System.Int32', '42', 12)])).toEqual([
            'A: System.Nullable<System.Int32> = 42',
        ]);
    });

    it('leaves the fields as they are when a name, a type or a value does not fit the layout', () => {
        const unreadable = [field('D._flags', 'System.Int32', null, 8), field('D._hi32', 'System.UInt32', '0', 12), field('D._lo64', 'System.UInt64', '1', 16)];
        expect(names(unreadable)).toEqual(['D._flags', 'D._hi32', 'D._lo64']);
        const otherType = [field('T._ticks', 'System.UInt64', '1', 8)];
        expect(names(otherType)).toEqual(['T._ticks']);
        const more = [field('T._ticks', 'System.Int64', '1', 8), field('T._other', 'System.Int64', '1', 16)];
        expect(names(more)).toEqual(['T._ticks', 'T._other']);
        const invalid = [field('D._flags', 'System.Int32', '1', 8), field('D._hi32', 'System.UInt32', '0', 12), field('D._lo64', 'System.UInt64', '1', 16)];
        expect(names(invalid)).toEqual(['D._flags', 'D._hi32', 'D._lo64']);
    });

    it("reads .NET Framework's decimal, whose fields are named and ordered differently", () => {
        const fields = [
            field('M.flags', 'System.Int32', '-2147352576', 8),
            field('M.hi', 'System.Int32', '0', 12),
            field('M.lo', 'System.Int32', '-1', 16),
            field('M.mid', 'System.Int32', '1', 20),
        ];
        // lo = 0xffffffff, mid = 1: 0x1_ffff_ffff = 8589934591, scale 2.
        expect(names(fields)).toEqual(['M: System.Decimal = -85899345.91']);
    });
});

describe('knownElement', () => {
    it('reads a struct array element of a known layout, whose fields have no name before them', () => {
        const element = [
            field('_a', 'System.Int32', '0', 0),
            field('_b', 'System.Int16', '0', 4),
            field('_c', 'System.Int16', '0', 6),
            ...'defghijk'.split('').map((c, i) => field(`_${c}`, 'System.Byte', '0', 8 + i)),
        ];
        expect(knownElement(element)?.value).toBe('00000000-0000-0000-0000-000000000000');
        expect(knownElement([field('Value', null, null, 0, 'reference')])).toBeNull();
    });
});
