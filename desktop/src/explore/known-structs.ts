import type { InlineStruct, ObjectField } from '../host/protocol';

/**
 * A struct of the base library the page reads as one value. The object report lists a struct a field holds as the
 * struct's own fields, named after the field that holds it (`Balance._flags`, `Balance._hi32`, `Balance._lo64`), and
 * does not name the struct's type; these layouts are matched on every name and declared type, so only the struct the
 * runtime source declares that way matches.
 */
export interface KnownStruct {
    /** The field that holds the struct; empty for a struct array element, which is the struct. */
    readonly name: string;
    readonly type: string;
    readonly value: string;
    /** Where the struct starts: where its first field is. */
    readonly offset: number;
    /** The struct's fields as the report lists them. */
    readonly parts: readonly ObjectField[];
}

export type FieldRow =
    { readonly kind: 'field'; readonly field: ObjectField } | { readonly kind: 'known'; readonly struct: KnownStruct; readonly holder: InlineStruct | null };

/** A row of an object's fields: a field, a known struct, or a field that holds a struct of no known layout. */
export type ObjectFieldRow = FieldRow | { readonly kind: 'struct'; readonly holder: InlineStruct };

/** The fields of an object that hold a struct inline, by the type that declares each, then its name. */
export type Holders = ReadonlyMap<string, InlineStruct>;

const holderKey = (declaringType: string | null, name: string): string => `${declaringType ?? ''}\u0000${name}`;

export function holders(structs: readonly InlineStruct[]): Holders {
    return new Map(structs.map((s) => [holderKey(s.declaringType, s.name), s]));
}

/** The fields that hold the struct a field is in, outermost first: Balance for Balance._flags. */
function holdersOf(field: ObjectField, structs: Holders): InlineStruct[] {
    const found: InlineStruct[] = [];
    for (let dot = field.name.indexOf('.'); dot >= 0; dot = field.name.indexOf('.', dot + 1)) {
        const holder = structs.get(holderKey(field.declaringType, field.name.slice(0, dot)));
        if (holder !== undefined) {
            found.push(holder);
        }
    }

    return found;
}

/** The module whose metadata holds a field's token: that of the struct it is in, or null for a field of the object itself. */
export function tokenModule(field: ObjectField, structs: Holders): string | null {
    return tokenHolder(field, structs)?.typeModule ?? null;
}

/** The struct whose type declares a field, the innermost one it is in; null for a field of the object itself. */
export function tokenHolder(field: ObjectField, structs: Holders): InlineStruct | null {
    return holdersOf(field, structs).at(-1) ?? null;
}

type Part = readonly [name: string, types: readonly string[]];

/** The fields of a struct, named relative to the struct, in the order its type declares them. */
interface Layout {
    readonly type: string;
    readonly parts: readonly Part[];
    /** The struct's value from its fields' values, in order; null when they make no valid value. */
    readonly read: (part: (index: number) => bigint) => string | null;
}

const INT32 = ['System.Int32'];
const UINT32 = ['System.UInt32'];
const UINT64 = ['System.UInt64'];
const INT64 = ['System.Int64'];
const INT16 = ['System.Int16'];
const BYTE = ['System.Byte'];

const LAYOUTS: readonly Layout[] = [
    // .NET (Core) 3.0 and later: src/libraries/System.Private.CoreLib/src/System/Decimal.cs.
    {
        type: 'System.Decimal',
        parts: [
            ['_flags', INT32],
            ['_hi32', UINT32],
            ['_lo64', UINT64],
        ],
        read: (part) => decimalText(part(0), (part(1) << 64n) | part(2)),
    },
    // .NET Framework: reference source mscorlib/system/decimal.cs.
    {
        type: 'System.Decimal',
        parts: [
            ['flags', INT32],
            ['hi', INT32],
            ['lo', INT32],
            ['mid', INT32],
        ],
        read: (part) => decimalText(part(0), (unsigned32(part(1)) << 64n) | (unsigned32(part(3)) << 32n) | unsigned32(part(2))),
    },
    { type: 'System.DateTime', parts: [['_dateData', UINT64]], read: (part) => dateTimeText(part(0)) },
    { type: 'System.DateTime', parts: [['dateData', UINT64]], read: (part) => dateTimeText(part(0)) },
    {
        type: 'System.DateTimeOffset',
        parts: [
            ['_dateTime._dateData', UINT64],
            ['_offsetMinutes', [...INT32, ...INT16]],
        ],
        read: (part) => dateTimeOffsetText(part(0), Number(part(1))),
    },
    {
        type: 'System.DateTimeOffset',
        parts: [
            ['m_dateTime.dateData', UINT64],
            ['m_offsetMinutes', INT16],
        ],
        read: (part) => dateTimeOffsetText(part(0), Number(part(1))),
    },
    { type: 'System.TimeSpan', parts: [['_ticks', INT64]], read: (part) => timeSpanText(part(0)) },
    {
        type: 'System.Guid',
        parts: [['_a', INT32], ['_b', INT16], ['_c', INT16], ...'defghijk'.split('').map((c): Part => [`_${c}`, BYTE])],
        read: (part) =>
            guidText(
                part(0),
                part(1),
                part(2),
                Array.from({ length: 8 }, (_, i) => part(3 + i)),
            ),
    },
];

/**
 * The fields as the page shows them: each run of fields that is a struct of a known layout becomes one row, the
 * outermost such struct first; every other field stays as it is. When the fields that hold structs are given, each
 * whose struct does not read as one value gets a row of its own before the struct's fields.
 */
export function fieldRows(fields: readonly ObjectField[]): FieldRow[];
export function fieldRows(fields: readonly ObjectField[], structs: Holders): ObjectFieldRow[];
export function fieldRows(fields: readonly ObjectField[], structs: Holders = new Map()): ObjectFieldRow[] {
    const rows: ObjectFieldRow[] = [];
    const listed = new Set<InlineStruct>();
    let at = 0;
    for (let field = fields[at]; field !== undefined; field = fields[at]) {
        const struct = structAt(fields, at, field.name);
        const known = struct === null ? undefined : structs.get(holderKey(field.declaringType, struct.name));
        for (const holder of holdersOf(field, structs)) {
            if (holder === known) {
                break;
            }

            if (!listed.has(holder)) {
                listed.add(holder);
                rows.push({ kind: 'struct', holder });
            }
        }

        rows.push(struct === null ? { kind: 'field', field } : { kind: 'known', struct, holder: known ?? null });
        at += struct === null ? 1 : struct.parts.length;
    }

    return rows;
}

/** The value a struct array element's fields make, when the element is a struct of a known layout; null otherwise. */
export function knownElement(fields: readonly ObjectField[]): KnownStruct | null {
    return known('', fields, 0, fields.length);
}

/** The known struct whose first field is fields[at], named name, trying the struct that holds it before the structs inside it. */
function structAt(fields: readonly ObjectField[], at: number, name: string): KnownStruct | null {
    for (let dot = name.indexOf('.'); dot >= 0; dot = name.indexOf('.', dot + 1)) {
        const prefix = name.slice(0, dot + 1);
        let end = at;
        while (fields[end]?.name.startsWith(prefix) === true) {
            end++;
        }

        const struct = known(prefix, fields, at, end);
        if (struct !== null) {
            return struct;
        }
    }

    return null;
}

function known(prefix: string, fields: readonly ObjectField[], start: number, end: number): KnownStruct | null {
    const parts = fields.slice(start, end);
    const name = prefix.endsWith('.') ? prefix.slice(0, -1) : prefix;
    return nullable(name, prefix, parts) ?? layout(name, prefix, parts);
}

function layout(name: string, prefix: string, parts: readonly ObjectField[]): KnownStruct | null {
    for (const candidate of LAYOUTS) {
        const matches =
            candidate.parts.length === parts.length &&
            candidate.parts.every(([part, types], i) => {
                const field = parts[i];
                return field?.kind === 'value' && field.value !== null && field.name === prefix + part && field.type !== null && types.includes(field.type);
            });
        if (!matches) {
            continue;
        }

        const values = parts.map((field) => BigInt(field.value ?? 0));
        const value = candidate.read((index) => values[index] ?? 0n);
        return value === null ? null : { name, type: candidate.type, value, offset: parts[0]?.offset ?? 0, parts };
    }

    return null;
}

/** Nullable<T>: hasValue, then value, a value field or a known struct. */
function nullable(name: string, prefix: string, parts: readonly ObjectField[]): KnownStruct | null {
    const [has, ...rest] = parts;
    if (has?.name !== `${prefix}hasValue` || has.type !== 'System.Boolean' || has.kind !== 'value' || rest.length === 0) {
        return null;
    }

    const [only] = rest;
    const inner =
        rest.length === 1 && only?.name === `${prefix}value` && only.kind === 'value' ? valueOf(only) : known(`${prefix}value.`, rest, 0, rest.length);
    if (inner === null || (has.value !== 'true' && has.value !== 'false')) {
        return null;
    }

    return {
        name,
        type: `System.Nullable<${inner.type}>`,
        value: has.value === 'true' ? inner.value : 'null',
        offset: has.offset,
        parts,
    };
}

function valueOf(field: ObjectField): KnownStruct | null {
    return field.type === null || field.value === null
        ? null
        : { name: field.name, type: field.type, value: field.enumMember ?? field.value, offset: field.offset, parts: [field] };
}

function unsigned32(value: bigint): bigint {
    return BigInt.asUintN(32, value);
}

/** A decimal as Decimal.ToString() writes it with the invariant culture: its scale's digits kept, 1.50 as 1.50. */
export function decimalText(flags: bigint, magnitude: bigint): string | null {
    const scale = Number((flags >> 16n) & 0xffn);
    // Bits 0-15 and 24-30 are zero in a valid decimal, and the scale is at most 28.
    if ((flags & 0x7f00ffffn) !== 0n || scale > 28 || magnitude >= 1n << 96n) {
        return null;
    }

    const digits = magnitude.toString().padStart(scale + 1, '0');
    const text = scale === 0 ? digits : `${digits.slice(0, -scale)}.${digits.slice(-scale)}`;
    return flags < 0n && magnitude !== 0n ? `-${text}` : text;
}

const TICKS_PER_SECOND = 10_000_000n;
const UNIX_EPOCH_TICKS = 621_355_968_000_000_000n;
/** DateTime.MaxValue.Ticks. */
const MAX_TICKS = 3_155_378_975_999_999_999n;
const TICKS_MASK = (1n << 62n) - 1n;

/** The date and time of a count of ticks: 2026-12-15 14:03:05.1234567. */
function clock(ticks: bigint): string | null {
    if (ticks < 0n || ticks > MAX_TICKS) {
        return null;
    }

    const fraction = ticks % TICKS_PER_SECOND;
    const iso = new Date(Number((ticks - fraction - UNIX_EPOCH_TICKS) / 10_000n)).toISOString();
    const digits = fraction === 0n ? '' : `.${fraction.toString().padStart(7, '0').replace(/0+$/, '')}`;
    return `${iso.slice(0, 10)} ${iso.slice(11, 19)}${digits}`;
}

/** A DateTime's ticks and kind, as the runtime keeps them in one 64-bit field. */
export function dateTimeText(data: bigint): string | null {
    const text = clock(data & TICKS_MASK);
    if (text === null) {
        return null;
    }

    switch (data >> 62n) {
        case 0n:
            return `${text}, no time zone`;
        case 1n:
            return `${text} UTC`;
        default:
            return `${text}, local time`;
    }
}

/** A DateTimeOffset keeps the time in UTC and the offset apart; it reads as the clock time at that offset. */
export function dateTimeOffsetText(data: bigint, minutes: number): string | null {
    if (!Number.isInteger(minutes) || Math.abs(minutes) > 14 * 60) {
        return null;
    }

    const text = clock((data & TICKS_MASK) + BigInt(minutes) * 60n * TICKS_PER_SECOND);
    const sign = minutes < 0 ? '-' : '+';
    const hours = Math.floor(Math.abs(minutes) / 60);
    return text === null ? null : `${text} ${sign}${pad(hours)}:${pad(Math.abs(minutes) % 60)}`;
}

/** A TimeSpan as TimeSpan.ToString() writes it: [-][d.]hh:mm:ss[.fffffff]. */
export function timeSpanText(ticks: bigint): string {
    const negative = ticks < 0n;
    const all = negative ? -ticks : ticks;
    const fraction = all % TICKS_PER_SECOND;
    const seconds = all / TICKS_PER_SECOND;
    const days = seconds / 86_400n;
    const time = `${pad(Number((seconds / 3600n) % 24n))}:${pad(Number((seconds / 60n) % 60n))}:${pad(Number(seconds % 60n))}`;
    return `${negative ? '-' : ''}${days === 0n ? '' : `${days.toString()}.`}${time}${fraction === 0n ? '' : `.${fraction.toString().padStart(7, '0')}`}`;
}

/** A Guid as Guid.ToString() writes it, from its fields _a, _b, _c and the bytes _d to _k. */
export function guidText(a: bigint, b: bigint, c: bigint, bytes: readonly bigint[]): string {
    const hex = (value: bigint, bits: number) =>
        BigInt.asUintN(bits, value)
            .toString(16)
            .padStart(bits / 4, '0');
    const tail = bytes.map((value) => hex(value, 8));
    return `${hex(a, 32)}-${hex(b, 16)}-${hex(c, 16)}-${tail.slice(0, 2).join('')}-${tail.slice(2).join('')}`;
}

function pad(value: number): string {
    return value.toString().padStart(2, '0');
}
