// Why a check could not decide, in plain words, and what the user can do about it.

/** The commands that take a full dump, which the one instruction names. */
export const FULL_DUMP_COMMAND = 'dotnet-dump collect --type Full -p <pid>';
export const WINDOWS_FULL_DUMP_COMMAND = 'procdump -ma <pid>';

/**
 * How to take a dump that holds the whole heap: the one instruction DumpMiner gives, word for word the one the
 * command-line tool and the reports give (HeapState.FullDumpInstruction in DumpMiner.Core).
 */
export const FULL_DUMP = `Take a full dump: ${FULL_DUMP_COMMAND}, or on Windows ${WINDOWS_FULL_DUMP_COMMAND} or Task Manager's Create dump file.`;

interface Reason {
    readonly text: string;
    readonly advice: string | null;
}

const REASONS: Record<string, Reason> = {
    'heap-not-in-dump': { text: 'the dump does not hold the whole managed heap', advice: FULL_DUMP },
    'heap-contents-partial': {
        text: 'the dump lacks the contents of some objects',
        advice: 'macOS dumps leave these pages out; taking the dump again does not help.',
    },
    'dump-damaged': {
        text: 'part of the dump is damaged',
        advice: 'Copy the dump file again from where it was written, and open the copy.',
    },
    'cost-limit': { text: 'it costs more than the limit you set', advice: 'Run all checks.' },
    // Neutral on purpose: the usual cause is a missing DAC on this machine, not a damaged dump.
    'no-runtime': { text: 'DumpMiner could not read the .NET runtime in the dump', advice: null },
    'synchronization-context-not-found': { text: "the thread's synchronization context was not found", advice: null },
    'waiter-not-on-stack': { text: 'the stack does not show what the thread waits for yet', advice: 'A dump taken a moment later can decide.' },
    'unsupported-synchronization-context': { text: 'DumpMiner does not read this kind of synchronization context', advice: null },
    'search-limit': { text: 'what it must read is larger than DumpMiner reads', advice: null },
    'no-synchronization-context': { text: 'the thread has no synchronization context, so there is no queue to read', advice: null },
    'memory-map-not-in-dump': { text: "the dump does not describe the process's memory, only the parts it saved", advice: FULL_DUMP },
    'memory-not-in-dump': { text: "the dump leaves out the process's private memory", advice: FULL_DUMP },
    'runtime-not-supported': {
        text: 'it does not read the data of this kind of .NET runtime, such as .NET Framework',
        advice: 'Another dump of the same process cannot decide either.',
    },
    'platform-not-supported': {
        text: 'it needs what DumpMiner reads in x64 dumps of Windows and Linux only',
        advice: 'Another dump of the same process cannot decide either.',
    },
    // What helps is under the verdict: analysing again with a longer time limit, or without the check that stopped it.
    'engine-crashed': { text: 'the part of DumpMiner that reads the dump stopped working on it', advice: null },
    'time-limit': { text: 'the analysis ran out of time', advice: null },
    'resource-limit': {
        text: 'DumpMiner ran out of memory while it checked this',
        advice: 'This is a limit of the machine, not a bug: analyse the dump on a machine with more memory.',
    },
    'image-not-found': {
        text: "neither the dump nor this machine holds the module's file",
        advice: "Put the same build of the module's file where the dump says it was loaded from, or in the symbol cache, and open the dump again.",
    },
};

/** What an object that no root reaches is, where the dump lost a part of the heap or of the roots. */
export const NOT_KNOWN_LIVE = 'No root reaches it in what is left of the dump. What kept it alive can be in the lost part.';

/** Why a check did not decide; a code this version does not know shows as itself. */
export const reasonText = (code: string): string => REASONS[code]?.text ?? code;

export const reasonAdvice = (code: string): string | null => REASONS[code]?.advice ?? null;

/** Reasons whose advice the verdict of a report gives already, so that the report says it once. */
export const VERDICT_ADVISES: ReadonlySet<string> = new Set([
    'heap-not-in-dump',
    'memory-map-not-in-dump',
    'memory-not-in-dump',
    'time-limit',
    'engine-crashed',
    'resource-limit',
]);
