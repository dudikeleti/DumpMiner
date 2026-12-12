import type { MemoryCategory } from '../host/protocol';

// Every category of this schema version; one of a later version shows its code.
const CATEGORY: Readonly<Record<string, string>> = {
    'managed-heap': '.NET objects (the managed heap)',
    gen0: 'Generation 0',
    gen1: 'Generation 1',
    gen2: 'Generation 2',
    'large-object-heap': 'Large objects',
    'pinned-object-heap': 'Pinned objects',
    'frozen-objects': 'Frozen objects, such as string literals',
    'committed-unused': 'Committed for new objects',
    'free-regions': 'Free regions the GC keeps',
    bookkeeping: "The GC's own structures",
    handles: 'GC handles',
    runtime: 'The .NET runtime',
    'loader-heaps': 'Type and method data',
    code: 'JIT-compiled code',
    stubs: 'Stubs',
    'other-runtime-heaps': 'Other runtime heaps',
    stacks: 'Thread stacks',
    images: 'Loaded modules',
    'managed-images': '.NET assemblies',
    'native-images': 'Native modules',
    'mapped-files': 'Mapped files',
    'native-unclaimed': 'Native memory nothing else accounts for',
} satisfies Record<MemoryCategory['category'], string>;

export const categoryLabel = (category: string): string => CATEGORY[category] ?? category;
