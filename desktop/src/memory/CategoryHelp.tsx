import type { MemoryCategory } from '../host/protocol';
import { PlaceLink } from '../explore/links';
import { heapListPlace, threadsListPlace, type Place } from '../explore/places';
import { Sos } from '../report/Evidence';

/** What a category of the memory report counts, how DumpMiner measured it, and where SOS and the other views show it. */
interface Help {
    readonly what: string;
    readonly how: string;
    /** Commands of SOS that dotnet-dump runs and that show the same memory, or what it is made of. */
    readonly sos?: readonly string[];
    readonly sosNote?: string;
    /** What maddress, which runs in WinDbg and cdb only, names the memory, where it tells it apart. */
    readonly maddress?: string;
    readonly view?: { readonly to: Place; readonly words: string };
}

const OBJECTS =
    "From the GC's records of each segment or region: from where its first object starts to where its last one ends, with the free space between them.";
const OBJECT_SOS = ['eeheap -gc', 'gcheapstat'];
const SEGMENTS = { to: heapListPlace('segments'), words: "The heap's segments" };
const NATIVE_HEAPS = "From the runtime's own list of the memory it allocated for itself, read through its data access library: the heaps of";
const MODULES = { to: { tab: 'modules', module: null }, words: 'Modules, and below them the loader heaps' } as const satisfies Help['view'];
const LOADER_NOTE = 'eeheap -loader prints each heap as (reserved:committed) in hex, and its Size: the committed part, which this counts.';

// Checked against SOS's eeheap -gc, eeheap -loader and gcheapstat on a Linux dump of .NET 11, where each size below is
// what they print, and against the source of maddress, which names memory by the runtime's kinds of heap.
const HELP: Readonly<Record<MemoryCategory['category'], Help>> = {
    'managed-heap': {
        what: 'The memory of the .NET garbage collector: its object heaps, what it committed for new objects, the regions it keeps free, its own structures and the handle table. Its parts add up to it.',
        how: "From the GC's records of its segments or regions, and the runtime's list of the memory it allocated for itself.",
        sos: ['eeheap -gc', 'gcheapstat'],
        sosNote:
            "eeheap -gc's GC Committed Heap Size is the object heaps with what the GC committed for new objects; the GC's own structures, the handle table and the free regions are not in it.",
        maddress: 'GCHeap, GCBookkeeping, HandleTable and GCHeapToBeFreed',
        view: { to: heapListPlace('types'), words: 'The objects on the heap, by type' },
    },
    gen0: {
        what: 'Objects of generation 0, the newest, and the free space between them.',
        how: OBJECTS,
        sos: OBJECT_SOS,
        sosNote: "eeheap -gc prints it as generation 0's allocated size; gcheapstat prints it, and its free space, by GC heap.",
        view: SEGMENTS,
    },
    gen1: {
        what: 'Objects of generation 1, which survived one collection, and the free space between them.',
        how: OBJECTS,
        sos: OBJECT_SOS,
        sosNote: "eeheap -gc prints it as generation 1's allocated size; gcheapstat prints it, and its free space, by GC heap.",
        view: SEGMENTS,
    },
    gen2: {
        what: 'Objects of generation 2, which survived two collections or more, and the free space between them.',
        how: OBJECTS,
        sos: OBJECT_SOS,
        sosNote: "eeheap -gc prints it as generation 2's allocated size; gcheapstat prints it, and its free space, by GC heap.",
        view: SEGMENTS,
    },
    'large-object-heap': {
        what: 'Objects of 85,000 bytes or more, which the GC keeps apart from the others, and the free space between them.',
        how: OBJECTS,
        sos: OBJECT_SOS,
        sosNote: "eeheap -gc prints it as the large object heap's allocated size; gcheapstat prints it, and its free space, as LOH.",
        view: SEGMENTS,
    },
    'pinned-object-heap': {
        what: 'Objects the program asked to allocate pinned, as GC.AllocateArray(length, pinned: true) does: the GC never moves them.',
        how: OBJECTS,
        sos: OBJECT_SOS,
        sosNote: "eeheap -gc prints it as the pinned object heap's allocated size; gcheapstat prints it, and its free space, as POH.",
        view: SEGMENTS,
    },
    'frozen-objects': {
        what: 'Objects the runtime allocated outside the GC heap and never frees, such as string literals.',
        how: OBJECTS,
        sos: ['eeheap -gc'],
        sosNote: "eeheap -gc prints it as the NonGC heap's allocated size.",
        view: SEGMENTS,
    },
    'committed-unused': {
        what: 'Memory the GC committed in its segments or regions past their last object, ready for new objects.',
        how: "Each segment's or region's committed memory, less the part its objects take.",
        sos: ['eeheap -gc'],
        sosNote: "eeheap -gc's committed size less its allocated size, added up over its rows.",
        view: SEGMENTS,
    },
    'free-regions': {
        what: 'Regions the GC keeps committed with no objects in them, to use again or to give back to the system.',
        how: `${NATIVE_HEAPS} the kinds it marks as free GC regions.`,
        maddress: 'GCHeapToBeFreed',
    },
    bookkeeping: {
        what: "The GC's own structures, such as the card table and the mark array.",
        how: `${NATIVE_HEAPS} the kind it marks as the GC's bookkeeping.`,
        maddress: 'GCBookkeeping',
    },
    handles: {
        what: 'The table that holds every GC handle: strong, weak, pinned and the rest.',
        how: `${NATIVE_HEAPS} the kind it marks as the handle table.`,
        sos: ['gchandles'],
        sosNote: 'gchandles lists the handles, not the memory that holds them.',
        maddress: 'HandleTable',
        view: { to: heapListPlace('handles'), words: 'GC handles' },
    },
    runtime: {
        what: 'Native memory the .NET runtime keeps for itself: what it knows of types and methods, the code the JIT compiled, and stubs. Its parts add up to it.',
        how: `${NATIVE_HEAPS} every kind but the GC's; where one heap's span holds others, only what they did not take.`,
        sos: ['eeheap -loader'],
        sosNote: `${LOADER_NOTE} eeheap without -loader adds the GC's committed size to it, as Total bytes consumed by CLR.`,
        view: MODULES,
    },
    'loader-heaps': {
        what: 'What the runtime knows of the types and methods it loaded, such as method tables and method descriptors.',
        how: `${NATIVE_HEAPS} the loader: its LowFrequencyHeap and HighFrequencyHeap.`,
        sos: ['eeheap -loader'],
        sosNote: `${LOADER_NOTE} This is its LowFrequencyHeap and HighFrequencyHeap lines.`,
        maddress: 'LowFrequencyHeap and HighFrequencyHeap',
        view: MODULES,
    },
    code: {
        what: 'Code the JIT compiled.',
        how: `${NATIVE_HEAPS} code: LoaderCodeHeap, and HostCodeHeap.`,
        sos: ['eeheap -loader'],
        sosNote: `${LOADER_NOTE} This is its lines under JIT Manager.`,
        maddress: 'LoaderCodeHeap and HostCodeHeap',
        view: MODULES,
    },
    stubs: {
        what: "Small pieces of code the runtime writes itself, such as the precodes at methods' entries and the stubs of interface calls.",
        how: `${NATIVE_HEAPS} stubs, such as FixupPrecodeHeap, NewStubPrecodeHeap, IndirectionCellHeap and StubHeap.`,
        sos: ['eeheap -loader'],
        sosNote: `${LOADER_NOTE} This is its lines of those names.`,
        maddress: 'by those names',
        view: MODULES,
    },
    'other-runtime-heaps': {
        what: 'Heaps of the runtime of a kind it does not name.',
        how: `${NATIVE_HEAPS} a kind it gives no name.`,
        sos: ['eeheap -loader'],
        sosNote: `${LOADER_NOTE} This is its Unknown lines.`,
        maddress: 'Unknown',
        view: MODULES,
    },
    stacks: {
        what: "The threads' stacks, of every thread of the process, native ones too. Count is the number of threads.",
        how: "For each thread, the memory its stack pointer is in: on Windows the committed part of its stack, elsewhere the stack's mapping, up to the thread's control block where the dump shows it.",
        sos: ['threads'],
        sosNote: "In dotnet-dump, threads lists the same threads, not their memory. WinDbg's !threads lists only the .NET threads; its ~ lists them all.",
        maddress: 'Stack',
        view: { to: threadsListPlace(null), words: 'Threads and their stacks' },
    },
    images: {
        what: 'Executable files mapped into the process: .NET assemblies and native modules. Count is the number of modules. Its parts add up to it.',
        how: "The memory the dump marks as mapped from an executable image or from a module's file.",
        sos: ['clrmodules', 'lm'],
        sosNote: 'clrmodules lists the assemblies and lm the modules; neither adds up their memory.',
        maddress: 'Image, and maddress -images adds it up by module',
        view: { to: { tab: 'modules', module: null }, words: 'Modules' },
    },
    'managed-images': {
        what: '.NET assemblies the runtime loaded.',
        how: "Images whose address or file is one of the runtime's modules.",
        sos: ['clrmodules'],
        maddress: 'Image',
        view: { to: { tab: 'modules', module: null }, words: 'Modules' },
    },
    'native-images': {
        what: "Native modules: the runtime, the operating system's libraries and native libraries.",
        how: "Images that are not one of the runtime's modules.",
        sos: ['lm'],
        maddress: 'Image',
        view: { to: { tab: 'modules', module: null }, words: 'Modules' },
    },
    'mapped-files': {
        what: 'Files and shared memory mapped into the process that are not executable images.',
        how: "The memory the dump marks as mapped from a file, once the GC's memory, the runtime's heaps, thread stacks and images took their parts.",
        maddress: 'FileMapping, or by its protection, such as MAPPED_READONLY',
    },
    'native-unclaimed': {
        what: "Committed memory that no other category accounts for: what native code allocated, with malloc, HeapAlloc, NativeMemory.Alloc or Marshal.AllocHGlobal, the runtime's own allocations from the C runtime, and on Linux the writable second view of the runtime's executable memory.",
        how: "What is left of the committed memory once the GC's memory, the runtime's heaps, thread stacks, images and mapped files took their parts. DumpMiner reads each of its pages: Written counts those that hold a byte other than 0, Missing those the dump lacks. Linux and macOS back a page with memory only once it is written, so there DM0200 counts only Written as native memory and leaves the rest out of the private memory too; Windows charges every committed page, so there DM0200 counts all of it.",
        maddress: 'Heap, or by its protection, such as PAGE_READWRITE',
    },
};

/** The explanation of a category in the expert view's table: what it counts, how, and where else to see it. */
export function CategoryHelp({ category }: { category: MemoryCategory['category'] }) {
    const help = HELP[category];
    return (
        <div className="category-help small">
            <p>{help.what}</p>
            <p className="mute">How: {help.how}</p>
            {help.sos !== undefined && <Sos commands={help.sos} {...(help.sosNote === undefined ? {} : { note: help.sosNote })} />}
            {help.maddress !== undefined && (
                <p className="mute">
                    In WinDbg or cdb, <span className="mono">maddress -summary</span> names it {help.maddress}
                    {help.sos === undefined && '; no command of dotnet-dump measures it'}.
                </p>
            )}
            {help.view !== undefined && (
                <p>
                    See <PlaceLink to={help.view.to}>{help.view.words}</PlaceLink>.
                </p>
            )}
        </div>
    );
}

/** Every category has an explanation; one of a later schema version has none. */
export const hasHelp = (category: string): category is MemoryCategory['category'] => Object.hasOwn(HELP, category);
