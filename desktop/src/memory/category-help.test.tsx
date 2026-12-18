import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { MemoryReport } from '../host/protocol';
import goldenMemory from '../../../tests/golden/1.0/memory-report.json';
import { CategoryHelp, hasHelp } from './CategoryHelp';
import { textOf } from '../testing/text';

const categories = (goldenMemory as unknown as MemoryReport).categories.flatMap((c) => [c.category, ...c.children.map((child) => child.category)]);
const help = (category: Parameters<typeof CategoryHelp>[0]['category']) => textOf(renderToStaticMarkup(<CategoryHelp category={category} />));

describe('CategoryHelp', () => {
    it('explains every category of the report: what it counts and how DumpMiner measured it', () => {
        expect(categories.length).toBeGreaterThan(20);
        for (const category of categories) {
            expect(hasHelp(category), category).toBe(true);
            if (hasHelp(category)) {
                expect(help(category), category).toMatch(/^.+\.How: .+\./);
            }
        }

        expect(hasHelp('a-later-category')).toBe(false);
    });

    it('gives the SOS commands that print the same sizes, and says which part of their output', () => {
        // eeheap -gc prints each generation's allocated size and gcheapstat its free space, as DumpMiner counts them.
        expect(help('gen0')).toContain(
            "The same in SOS (dotnet-dump analyze, or WinDbg with !):eeheap -gcgcheapstateeheap -gc prints it as generation 0's allocated size; gcheapstat prints it, and its free space, by GC heap.",
        );
        expect(help('committed-unused')).toContain("eeheap -gc's committed size less its allocated size, added up over its rows.");
        expect(help('frozen-objects')).toContain("eeheap -gc prints it as the NonGC heap's allocated size.");
        expect(help('stubs')).toContain('In WinDbg or cdb, maddress -summary names it by those names.');
        expect(help('loader-heaps')).toContain(
            'eeheap -loader prints each heap as (reserved:committed) in hex, and its Size: the committed part, which this counts. This is its LowFrequencyHeap and HighFrequencyHeap lines.',
        );
        expect(help('runtime')).toContain("eeheap without -loader adds the GC's committed size to it, as Total bytes consumed by CLR.");
        expect(help('managed-heap')).toContain('In WinDbg or cdb, maddress -summary names it GCHeap, GCBookkeeping, HandleTable and GCHeapToBeFreed.');
    });

    it('says where only WinDbg tells the memory apart, and where the other views list what it holds', () => {
        expect(help('bookkeeping')).toContain('In WinDbg or cdb, maddress -summary names it GCBookkeeping; no command of dotnet-dump measures it.');
        expect(help('bookkeeping')).not.toContain('The same in SOS');
        expect(help('native-unclaimed')).toContain(
            'so there DM0200 counts all of it.In WinDbg or cdb, maddress -summary names it Heap, or by its protection, such as PAGE_READWRITE; no command of dotnet-dump measures it.',
        );
        // It comes last in the claim order, not last in the table, where it can be the first row.
        expect(help('native-unclaimed')).toContain('Committed memory that no other category accounts for');
        // The categories claim memory in this order, which is not the order of the legend: that one is by size.
        expect(help('native-unclaimed')).toContain("once the GC's memory, the runtime's heaps, thread stacks, images and mapped files took their parts");
        expect(help('mapped-files')).toContain("once the GC's memory, the runtime's heaps, thread stacks and images took their parts");
        expect(help('native-unclaimed')).not.toContain('above');
        // dotnet-dump's threads lists every OS thread; WinDbg's !threads only the .NET ones.
        expect(help('stacks')).toContain(
            "In dotnet-dump, threads lists the same threads, not their memory. WinDbg's !threads lists only the .NET threads; its ~ lists them all.In WinDbg or cdb, maddress -summary names it Stack.See Threads and their stacks.",
        );
        expect(help('handles')).toContain('See GC handles.');
        expect(help('mapped-files')).not.toContain('See ');
    });
});
