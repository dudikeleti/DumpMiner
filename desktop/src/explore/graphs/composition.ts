import type { MemoryReport } from '../../host/protocol';

/**
 * The parts of a process's memory in the order the bar draws them, each with its color slot: always this order, so
 * that a part keeps its place and color from one dump to the next, and neighbouring colors stay apart for color-blind
 * eyes. Native memory nothing else accounts for, where a native leak shows, is not the green that reads as fine.
 */
export const PARTS: readonly string[] = ['managed-heap', 'runtime', 'stacks', 'images', 'native-unclaimed', 'mapped-files'];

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
 * The blocks of the bar of a memory report: its measured parts in a fixed order, then the parts of a later schema
 * together, then the committed bytes no measured part covers, when the report knows how much the process committed.
 */
export function compositionBlocks(report: MemoryReport): { readonly blocks: readonly Block[]; readonly whole: number } {
    const measured = report.categories.filter((c) => c.bytes !== null && c.bytes > 0);
    const sum = measured.reduce((total, c) => total + (c.bytes ?? 0), 0);
    const whole = Math.max(report.totals.committedBytes ?? sum, sum);
    if (whole <= 0) {
        return { blocks: [], whole: 0 };
    }

    const block = (key: string, bytes: number, slot: number | null): Block => ({ key, bytes, share: bytes / whole, slot });
    const known = PARTS.flatMap((key, i) => measured.filter((c) => c.category === key).map((c) => block(key, c.bytes ?? 0, i + 1)));
    const other = measured.filter((c) => !PARTS.includes(c.category)).reduce((total, c) => total + (c.bytes ?? 0), 0);
    return {
        blocks: [...known, ...(other > 0 ? [block('other', other, null)] : []), ...(whole > sum ? [block('unmeasured', whole - sum, null)] : [])],
        whole,
    };
}
