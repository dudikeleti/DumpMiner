import type { MemoryReport } from '../../host/protocol';

/**
 * The parts of a process's memory, each with its color slot in this order: a part keeps its color from one dump to the
 * next, and every two colors stay apart for color-blind eyes. Native memory nothing else accounts for, where a native
 * leak shows, is not the green that reads as fine.
 */
export const PARTS: readonly string[] = ['managed-heap', 'runtime', 'stacks', 'images', 'native-unclaimed', 'mapped-files'];

/** A part's color slot, 1 to 6, or null for a part of a later schema, which takes the gray of what is not a part. */
export const slotOf = (category: string): number | null => (PARTS.includes(category) ? PARTS.indexOf(category) + 1 : null);

/** Largest first, as the list under the bar lists the parts; parts of the same size in the order of their slots. */
export const bySize = <T extends { readonly category: string; readonly bytes: number | null }>(parts: readonly T[]): T[] =>
    [...parts].sort((a, b) => (b.bytes ?? 0) - (a.bytes ?? 0) || (slotOf(a.category) ?? 99) - (slotOf(b.category) ?? 99));

export interface Block {
    /** A category of the report; 'other' for categories of a later schema, 'unmeasured' for what no measured part covers. */
    readonly key: string;
    readonly bytes: number;
    /** Its share of the whole, from 0 to 1. */
    readonly share: number;
    /** Its color, 1 to 6 in the order of PARTS; null for the gray of the two blocks that are not a part. */
    readonly slot: number | null;
}

/**
 * The blocks of the bar of a memory report: its measured parts largest first, in the order the list under the bar lists
 * them, then the parts of a later schema together, then the committed bytes no measured part covers, when the report
 * knows how much the process committed.
 */
export function compositionBlocks(report: MemoryReport): { readonly blocks: readonly Block[]; readonly whole: number } {
    const measured = report.categories.filter((c) => c.bytes !== null && c.bytes > 0);
    const sum = measured.reduce((total, c) => total + (c.bytes ?? 0), 0);
    const whole = Math.max(report.totals.committedBytes ?? sum, sum);
    if (whole <= 0) {
        return { blocks: [], whole: 0 };
    }

    const block = (key: string, bytes: number, slot: number | null): Block => ({ key, bytes, share: bytes / whole, slot });
    const known = bySize(measured.filter((c) => PARTS.includes(c.category))).map((c) => block(c.category, c.bytes ?? 0, slotOf(c.category)));
    const other = measured.filter((c) => !PARTS.includes(c.category)).reduce((total, c) => total + (c.bytes ?? 0), 0);
    return {
        blocks: [...known, ...(other > 0 ? [block('other', other, null)] : []), ...(whole > sum ? [block('unmeasured', whole - sum, null)] : [])],
        whole,
    };
}
