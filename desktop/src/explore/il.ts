// What the code views share, and the IL listing's blocks and stored structures, apart from how they are drawn.
import type { ExceptionClause, ILInstruction, MethodBodyHeader } from '../host/protocol';

/** How many instructions a listing shows before the user asks for the rest. */
export const SHOWN = 1000;

const SOURCE: Record<string, string> = {
    dump: "the dump's memory",
    'local-file': "the module's file on this machine, the same build",
    'symbol-cache': "the module's file in the symbol cache, the same build",
    'symbol-server': "the module's file from a symbol server, the same build",
};

/** Where code was read, in words. */
export const sourceOf = (source: string): string => SOURCE[source] ?? source;

/** An IL offset as IL assembly labels it: IL_00ff. */
export const ilLabel = (offset: number): string => `IL_${offset.toString(16).padStart(4, '0')}`;

/** A protected block, filter or handler of a method's IL, as IL assembly (ildasm) opens and closes it. */
export interface ILBlock {
    readonly kind: 'try' | 'filter' | 'handler';
    /** The offset of its first instruction. */
    readonly start: number;
    /** The offset just past its last instruction. */
    readonly end: number;
    /** The line that opens it, as `.try {` or `catch [System.Runtime]System.Exception {`. */
    readonly open: string;
    /** The line that closes it, as `}  // end .try`. */
    readonly close: string;
    /** The clauses it belongs to, by index: a protected block that several clauses share belongs to each. */
    readonly clauses: readonly number[];
}

/**
 * The blocks of a method's clauses by where they start, the outer first where two start at one offset; a protected
 * block that several clauses share, as one try with two catches, is listed once. As the engine's Markdown listing
 * draws them.
 */
export function ilBlocks(clauses: readonly ExceptionClause[]): ILBlock[] {
    const blocks: (ILBlock & { clauses: number[] })[] = [];
    clauses.forEach((clause, i) => {
        const tryEnd = clause.tryOffset + clause.tryLength;
        const shared = blocks.find((b) => b.kind === 'try' && b.start === clause.tryOffset && b.end === tryEnd);
        if (shared === undefined) {
            blocks.push({ kind: 'try', start: clause.tryOffset, end: tryEnd, open: '.try {', close: '}  // end .try', clauses: [i] });
        } else {
            shared.clauses.push(i);
        }

        if (clause.kind === 'filter' && clause.filterOffset !== null) {
            blocks.push({ kind: 'filter', start: clause.filterOffset, end: clause.handlerOffset, open: 'filter {', close: '}  // end filter', clauses: [i] });
        }

        const open =
            clause.kind === 'catch'
                ? `catch ${clause.catchType ?? ''} {`
                : clause.kind === 'finally'
                  ? 'finally {'
                  : clause.kind === 'fault'
                    ? 'fault {'
                    : '{  // handler';
        blocks.push({
            kind: 'handler',
            start: clause.handlerOffset,
            end: clause.handlerOffset + clause.handlerLength,
            open,
            close: '}  // end handler',
            clauses: [i],
        });
    });
    return blocks.sort((a, b) => a.start - b.start || b.end - b.start - (a.end - a.start));
}

/** A line of the IL listing: an instruction, or a line that opens or closes a block, at its depth of nesting. */
export type ILLine =
    | { readonly kind: 'instruction'; readonly instruction: ILInstruction; readonly depth: number }
    | { readonly kind: 'open' | 'close'; readonly block: ILBlock; readonly depth: number };

/**
 * The listing as IL assembly writes it: each block opened before its first instruction and closed after its last, the
 * lines inside one a level deeper. `shown` instructions are listed; blocks still open after the last of them close only
 * when it is the method's last.
 */
export function ilLines(instructions: readonly ILInstruction[], blocks: readonly ILBlock[], shown = instructions.length): ILLine[] {
    const lines: ILLine[] = [];
    const open: ILBlock[] = [];
    for (const instruction of instructions.slice(0, shown)) {
        for (let last = open.at(-1); last !== undefined && last.end <= instruction.offset; last = open.at(-1)) {
            open.pop();
            lines.push({ kind: 'close', block: last, depth: open.length });
        }

        for (const block of blocks.filter((b) => b.start === instruction.offset)) {
            lines.push({ kind: 'open', block, depth: open.length });
            open.push(block);
        }

        lines.push({ kind: 'instruction', instruction, depth: open.length });
    }

    if (shown >= instructions.length) {
        for (let last = open.pop(); last !== undefined; last = open.pop()) {
            lines.push({ kind: 'close', block: last, depth: open.length });
        }
    }

    return lines;
}

/** Whether an IL offset is in one of a clause's blocks: its protected block, its filter or its handler. */
export function inClause(clause: ExceptionClause, offset: number): boolean {
    const within = (start: number, length: number) => offset >= start && offset < start + length;
    return (
        within(clause.tryOffset, clause.tryLength) ||
        within(clause.handlerOffset, clause.handlerLength) ||
        (clause.filterOffset !== null && within(clause.filterOffset, clause.handlerOffset - clause.filterOffset))
    );
}

/** A field of a structure as the module stores it: its name, its width in bytes and its value. */
export interface StoredField {
    readonly name: string;
    readonly size: number;
    readonly value: number;
}

const bytesOf = (hex: string): number[] => Array.from({ length: hex.length / 2 }, (_, i) => parseInt(hex.slice(i * 2, i * 2 + 2), 16));

/** Reads fields of the given widths, little-endian, one after another. */
function fields(hex: string, layout: readonly (readonly [string, number])[]): StoredField[] {
    const bytes = bytesOf(hex);
    let at = 0;
    return layout.map(([name, size]) => {
        const value = bytes.slice(at, at + size).reduceRight((sum, byte) => sum * 256 + byte, 0);
        at += size;
        return { name, size, value };
    });
}

/**
 * A method body header's fields as ECMA-335 II.25.4 names them, read from its bytes: a tiny header packs the format in
 * its two low bits and the code size in the other six; a fat one has its flags in the low 12 bits of its first two bytes
 * and its size, in 4-byte units, in the high 4, then MaxStack, CodeSize and LocalVarSigTok.
 */
export function headerFields(header: MethodBodyHeader): StoredField[] {
    const [first = 0] = bytesOf(header.bytes);
    if (header.format === 'tiny') {
        return [
            { name: 'Flags', size: 0, value: first & 0x3 },
            { name: 'CodeSize', size: 0, value: first >> 2 },
        ];
    }

    const [flagsAndSize, maxStack, codeSize, localVarSigTok] = fields(header.bytes, [
        ['Flags', 2],
        ['MaxStack', 2],
        ['CodeSize', 4],
        ['LocalVarSigTok', 4],
    ]);
    const word = flagsAndSize?.value ?? 0;
    return [
        { name: 'Flags', size: 2, value: word & 0xfff },
        { name: 'Size', size: 2, value: word >> 12 },
        ...[maxStack, codeSize, localVarSigTok].filter((f) => f !== undefined),
    ];
}

/** What a fat header's flags say, as CorILMethod names them. */
export function headerFlags(flags: number): string[] {
    return [
        ...((flags & 0x3) === 0x3 ? ['FatFormat (0x3)'] : (flags & 0x3) === 0x2 ? ['TinyFormat (0x2)'] : []),
        ...(flags & 0x8 ? ['MoreSects (0x8)'] : []),
        ...(flags & 0x10 ? ['InitLocals (0x10)'] : []),
    ];
}

/** An exception clause's fields as the method body stores them, small (12 bytes) or fat (24). */
export function clauseFields(clause: ExceptionClause): StoredField[] {
    const [flags, length, offset] = clause.fat ? [4, 4, 4] : [2, 1, 2];
    return fields(clause.bytes, [
        ['Flags', flags],
        ['TryOffset', offset],
        ['TryLength', length],
        ['HandlerOffset', offset],
        ['HandlerLength', length],
        [clause.kind === 'filter' ? 'FilterOffset' : 'ClassToken', 4],
    ]);
}

/** A stored value in hexadecimal, as wide as its field: 0x0016 for two bytes. */
export const storedHex = (field: StoredField): string => `0x${field.value.toString(16).padStart(field.size * 2, '0')}`;
