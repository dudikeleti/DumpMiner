import type { HeldLock, ThreadGroup } from '../host/protocol';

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
