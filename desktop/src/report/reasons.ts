// Why a check could not decide, in plain words, and what the user can do about it.

interface Reason {
    readonly text: string;
    readonly advice: string | null;
}

const REASONS: Record<string, Reason> = {
    'heap-not-in-dump': {
        text: 'the dump does not hold the whole managed heap',
        advice: 'Take a full dump: dotnet-dump collect --type Full -p <pid>, procdump -ma <pid> on Windows, or createdump --full <pid> on Linux.',
    },
    'heap-contents-partial': {
        text: 'the dump lacks the contents of some objects',
        advice: 'macOS dumps leave these pages out; taking the dump again does not help.',
    },
    'cost-limit': { text: 'it costs more than the limit you set', advice: 'Run all checks.' },
    // Neutral on purpose: the usual cause is a missing DAC on this machine, not a damaged dump.
    'no-runtime': { text: 'DumpMiner could not read the .NET runtime in the dump', advice: null },
    'synchronization-context-not-found': { text: "the thread's synchronization context was not found", advice: null },
    'waiter-not-on-stack': { text: 'the stack does not show what the thread waits for yet', advice: 'A dump taken a moment later can decide.' },
    'unsupported-synchronization-context': { text: 'DumpMiner does not read this kind of synchronization context', advice: null },
    'search-limit': { text: 'what it must read is larger than DumpMiner reads', advice: null },
    'no-synchronization-context': { text: 'the thread has no synchronization context, so there is no queue to read', advice: null },
    'memory-map-not-in-dump': {
        text: "the dump does not describe the process's memory, only the parts it saved",
        advice: 'Take a full dump, which describes all of the memory.',
    },
    'memory-not-in-dump': { text: "the dump leaves out the process's private memory", advice: 'Take a dump that includes the heap.' },
    // The check never looked: its problem may be there, and no other dump of this runtime can decide.
    'runtime-not-supported': {
        text: 'it does not read the data of this kind of .NET runtime, such as .NET Framework',
        advice: 'Another dump of the same process cannot decide either.',
    },
    'engine-crashed': {
        text: 'the part of DumpMiner that reads the dump stopped working on it',
        advice: 'Analyse the dump again; if it stops again, the dump may be damaged.',
    },
    'time-limit': { text: 'the analysis ran out of time', advice: 'Analyse the dump again with more time.' },
    'resource-limit': {
        text: 'DumpMiner ran out of memory while it checked this',
        advice: 'This is a limit of the machine, not a bug: analyse the dump on a machine with more memory.',
    },
    'image-not-found': {
        text: "neither the dump nor this machine holds the module's file",
        advice: "Put the same build of the module's file where the dump says it was loaded from, or in the symbol cache, and open the dump again.",
    },
};

/** Why a check did not decide; a code this version does not know shows as itself. */
export const reasonText = (code: string): string => REASONS[code]?.text ?? code;

export const reasonAdvice = (code: string): string | null => REASONS[code]?.advice ?? null;
