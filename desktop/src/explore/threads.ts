import type { HeldLock, StackFrame, StackReport, ThreadDetails, ThreadGroup, ThreadReport, ThreadRole } from '../host/protocol';
import { csharpNames, isUserFrame, type Names } from '../report/format';

/**
 * The threads that wait for each other in a cycle, and the locks they wait for: each waits for a lock that the next one
 * holds, so none of them can go on. A thread waits for one lock at a time, so following who holds what a thread waits
 * for either ends or comes back to a thread it passed.
 */
export function lockCycles(locks: readonly HeldLock[]): { threads: ReadonlySet<number>; locks: ReadonlySet<string> } {
    const waitsFor = new Map<number, HeldLock>();
    for (const lock of locks) {
        for (const waiter of lock.waiters) {
            waitsFor.set(waiter.managedThreadId, lock);
        }
    }

    const threads = new Set<number>();
    const inCycle = new Set<string>();
    for (const start of waitsFor.keys()) {
        const path: number[] = [];
        let thread: number | undefined = start;
        while (thread !== undefined && !path.includes(thread)) {
            path.push(thread);
            thread = waitsFor.get(thread)?.owner?.managedThreadId;
        }

        if (thread !== undefined) {
            for (const member of path.slice(path.indexOf(thread))) {
                threads.add(member);
                const lock = waitsFor.get(member);
                if (lock !== undefined) {
                    inCycle.add(lock.lockObject.address);
                }
            }
        }
    }

    return { threads, locks: inCycle };
}

/**
 * Whether a group of threads matches what the user typed: one of its threads' ID or OS thread ID (`0x1e58`), text in a
 * thread's name or role, or text in its title or in a frame's method or module, ignoring case. Empty text matches every
 * group.
 */
export function groupMatches(group: ThreadGroup, text: string, details: ReadonlyMap<number, ThreadDetails> = new Map()): boolean {
    const wanted = text.trim().toLowerCase();
    if (wanted === '') {
        return true;
    }

    if (/^\d+$/.test(wanted) && group.threads.some((t) => String(t.managedThreadId) === wanted)) {
        return true;
    }

    if (/^0x[0-9a-f]+$/.test(wanted) && group.threads.some((t) => t.osThreadId === Number.parseInt(wanted, 16))) {
        return true;
    }

    const said = group.threads.flatMap((t) => {
        const row = details.get(t.managedThreadId);
        return row === undefined ? [] : [...(row.name === null ? [] : [row.name]), ...row.roles.flatMap((r) => roleWords(r) ?? [])];
    });
    return (
        said.some((words) => words.toLowerCase().includes(wanted)) ||
        group.title.toLowerCase().includes(wanted) ||
        group.frames.some((frame) => frame.name.toLowerCase().includes(wanted) || (frame.module?.toLowerCase().includes(wanted) ?? false))
    );
}

const ROLE_WORDS: Record<ThreadRole, string> = {
    main: 'main thread',
    finalizer: 'finalizer',
    gc: 'garbage collector',
    'thread-pool-worker': 'thread-pool worker',
    'thread-pool-io': 'thread-pool I/O',
    'thread-pool-gate': 'thread-pool gate',
    'thread-pool-wait': 'thread-pool wait',
    'thread-pool-io-poller': 'I/O poller',
    timer: 'timer thread',
    'socket-engine': 'socket engine',
};

/** What a thread is for, in a few words; null for a role of a newer engine, which the report says to treat as none. */
export const roleWords = (role: string): string | null => (Object.hasOwn(ROLE_WORDS, role) ? ROLE_WORDS[role as ThreadRole] : null);

/** Whether the runtime knows a thread that has not started: Start was not called, or the operating system had yet to run it. */
export const isUnstarted = (t: ThreadDetails): boolean => !t.isAlive && (t.stateFlags?.includes('unstarted') ?? false) && !t.stateFlags?.includes('dead');

/** The rows of the thread table for the threads that run, by managed ID: the rows the groups' threads have. */
export function runningThreads(report: ThreadReport): ReadonlyMap<number, ThreadDetails> {
    return new Map(report.threadList.flatMap((t) => (t.managedThreadId !== null && t.isAlive ? [[t.managedThreadId, t] as const] : [])));
}

/** What the threads of a group are, said once for the group: the roles and name all of them share, and each one's own besides. */
export interface GroupRoles {
    /** The roles every thread of the group has, in words. */
    readonly shared: readonly string[];
    /** The name every thread of the group has; null when they have different names or none. */
    readonly name: string | null;
    /** For each thread with more to say: its name when the group shares none, and the roles only it has. */
    readonly own: ReadonlyMap<number, readonly string[]>;
}

export function groupRoles(threads: ThreadGroup['threads'], details: ReadonlyMap<number, ThreadDetails>): GroupRoles {
    const rows = threads.map((t) => details.get(t.managedThreadId));
    const words = (row: ThreadDetails | undefined): string[] => (row?.roles ?? []).flatMap((r) => roleWords(r) ?? []);
    const [first, ...rest] = rows;
    const shared = words(first).filter((w) => rest.every((row) => words(row).includes(w)));
    const names = new Set(rows.map((row) => row?.name ?? null));
    const name = names.size === 1 && threads.length > 1 ? (first?.name ?? null) : null;
    const own = new Map<number, string[]>();
    threads.forEach((t, i) => {
        const row = rows[i];
        const ownName = name === null ? (row?.name ?? null) : null;
        const said = [...(ownName === null ? [] : [`“${ownName}”`]), ...words(row).filter((w) => !shared.includes(w))];
        if (said.length > 0) {
            own.set(t.managedThreadId, said);
        }
    });
    return { shared, name, own };
}

/**
 * What a group's threads were doing, from the program's own code where the stack has some: "2 threads in
 * Ledger.Transfer, in a call to Monitor.Enter". The top of the stack comes with it when the headline does not name it,
 * since it is where a sleeping thread and one waiting for a lock both end up.
 */
export function groupHeadline(group: ThreadGroup, names: Names = csharpNames): { headline: string; top: string | null } {
    const [, threads, top] = /^(\d+ threads?|Thread \d+) in (.+)$/.exec(group.title) ?? [];
    if (threads !== undefined && top === 'no managed code') {
        return { headline: `${threads} with no .NET method on the stack: still .NET threads, the runtime's own or ones in native code`, top: null };
    }

    const user = group.frames.findIndex(isUserFrame);
    if (threads === undefined || top === undefined || user < 0) {
        return { headline: group.title, top: null };
    }

    const method = names.member(group.frames[user]?.name ?? '');
    const called = group.frames.slice(0, user).findLast((frame) => frame.kind === 'managed');
    return called === undefined
        ? { headline: `${threads} in ${method}`, top: null }
        : { headline: `${threads} in ${method}, in a call to ${names.member(called.name)}`, top };
}

/**
 * A method by its name and signature: in the expert view the whole signature, otherwise the name with the types of its
 * parameters without their namespaces, enough to tell overloads apart: `Shop.Ledger.Transfer(Account, Account)`.
 */
export function methodTitle(name: string, signature: string | null, expert: boolean): string {
    if (!signature?.startsWith(name)) {
        return name;
    }

    return expert ? signature : name + signature.slice(name.length).replace(/\b(?:[A-Za-z_]\w*\.)+(?=[A-Za-z_])/g, '');
}

const ROOTS_NOTES: Record<NonNullable<StackReport['rootsNote']>, string> = {
    'exception-dispatch':
        'The objects the frames keep alive are not read: this thread is throwing an exception on .NET 10 or earlier, and reading them there crashes the runtime’s reader, as it crashes SOS’s gcroot. .NET 11 reads them.',
    'no-thread-context':
        'This thread’s stack cannot be read: a stack is walked from the registers the dump saved for the thread, and the dump holds none for this one.',
    'stack-not-in-dump':
        'This thread’s stack cannot be read: the dump is damaged, and the memory of the stack is missing from it or reads as zeros, as in a file that was copied in part. The thread may run .NET code and hold objects all the same.',
    'no-frames':
        'The runtime’s stack walk finds no .NET frame on this thread: it runs no .NET code, or it stopped in native code that the walk cannot get past, as a thread that overflowed its stack can on Windows. For a stack overflow, the analysis reads the methods that recursed from return addresses on the stack instead.',
    'no-managed-code':
        'This thread runs no managed code, so the garbage collector finds no references on its stack. A word there that holds an object’s address is left from earlier work, and DumpMiner does not count it as a reference to the object.',
};

const FRAME_ROOTS_NOTES: Record<NonNullable<StackFrame['rootsNote']>, string> = {
    'stopped-outside-safe-point':
        'The objects listed for this frame may be wrong: the thread stopped in it where the runtime never stops a thread for a garbage collection, as in the method’s prolog or an epilog, or between the calls of code it stops only at calls. A reference held there only for some instructions, as in a register, can be missing, or listed after it is gone; and in the prolog or an epilog, where the frame is not yet or no longer set up, a slot listed can be part of the frame that called it.',
    'gc-information-missing':
        'The runtime reports nothing this frame holds, though it may hold objects: neither the dump nor the module’s file holds the GC information of its code, which the runtime reads to find them. A Windows heap dump holds little of it for code compiled while the process ran.',
};

/** Why the objects a frame lists may not be those it keeps alive; a note from a newer engine gets a plain sentence. */
export function frameRootsNoteWords(note: string): string {
    return Object.hasOwn(FRAME_ROOTS_NOTES, note)
        ? FRAME_ROOTS_NOTES[note as keyof typeof FRAME_ROOTS_NOTES]
        : 'The objects listed for this frame may not be those it keeps alive.';
}

/** Why the frames' roots, or the frames themselves, were not read; a note from a newer engine gets a plain sentence. */
export function rootsNoteWords(note: string): string {
    return Object.hasOwn(ROOTS_NOTES, note) ? ROOTS_NOTES[note as keyof typeof ROOTS_NOTES] : 'The objects the frames keep alive are not read.';
}
