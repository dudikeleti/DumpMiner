import type { HeldLock, ThreadGroup } from '../host/protocol';
import { isUserFrame, shortName } from '../report/format';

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
 * Whether a group of threads matches what the user typed: one of its threads' ID, or text in its title or in a frame's
 * method or module, ignoring case. Empty text matches every group.
 */
export function groupMatches(group: ThreadGroup, text: string): boolean {
    const wanted = text.trim().toLowerCase();
    if (wanted === '') {
        return true;
    }

    if (/^\d+$/.test(wanted) && group.threads.some((t) => String(t.managedThreadId) === wanted)) {
        return true;
    }

    return (
        group.title.toLowerCase().includes(wanted) ||
        group.frames.some((frame) => frame.name.toLowerCase().includes(wanted) || (frame.module?.toLowerCase().includes(wanted) ?? false))
    );
}

/**
 * What a group's threads were doing, from the program's own code where the stack has some: "2 threads in
 * Ledger.Transfer, in a call to Monitor.Enter". The top of the stack comes with it when the headline does not name it,
 * since it is where a sleeping thread and one waiting for a lock both end up.
 */
export function groupHeadline(group: ThreadGroup): { headline: string; top: string | null } {
    const [, threads, top] = /^(\d+ threads?|Thread \d+) in (.+)$/.exec(group.title) ?? [];
    if (threads !== undefined && top === 'no managed code') {
        return { headline: `${threads} with no .NET method on the stack: still .NET threads, the runtime's own or ones in native code`, top: null };
    }

    const user = group.frames.findIndex(isUserFrame);
    if (threads === undefined || top === undefined || user < 0) {
        return { headline: group.title, top: null };
    }

    const method = shortName(group.frames[user]?.name ?? '');
    const called = group.frames.slice(0, user).findLast((frame) => frame.kind === 'managed');
    return called === undefined
        ? { headline: `${threads} in ${method}`, top: null }
        : { headline: `${threads} in ${method}, in a call to ${shortName(called.name)}`, top };
}
