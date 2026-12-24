import { describe, expect, it } from 'vitest';
import type { HeldLock, ThreadGroup, ThreadReport } from '../host/protocol';
import golden from '../../../tests/golden/1.3/thread-report.json';
import { groupHeadline, groupMatches, groupRoles, lockCycles, methodTitle, roleWords, runningThreads } from './threads';

const thread = (id: number) => ({ managedThreadId: id, osThreadId: 1000 + id });

const lock = (address: string, owner: number | null, ...waiters: number[]): HeldLock => ({
    lockObject: { address, type: 'Shop.Account' },
    kind: 'sync-block',
    owner: owner === null ? null : thread(owner),
    waiters: waiters.map(thread),
    state: null,
});

describe('lockCycles', () => {
    it('finds two threads that each hold the lock the other waits for', () => {
        const cycle = lockCycles([lock('0xa', 5, 4), lock('0xb', 4, 5)]);
        expect([...cycle.threads].sort()).toEqual([4, 5]);
        expect([...cycle.locks].sort()).toEqual(['0xa', '0xb']);
    });

    it('finds a cycle of three threads, none of which waits for another directly', () => {
        const cycle = lockCycles([lock('0xa', 2, 1), lock('0xb', 3, 2), lock('0xc', 1, 3)]);
        expect([...cycle.threads].sort()).toEqual([1, 2, 3]);
    });

    it('leaves out the threads that wait for a cycle without being in it', () => {
        const cycle = lockCycles([lock('0xa', 5, 4, 7), lock('0xb', 4, 5), lock('0xc', 7, 8)]);
        expect([...cycle.threads].sort()).toEqual([4, 5]);
        expect([...cycle.locks].sort()).toEqual(['0xa', '0xb']);
    });

    it('finds none in a chain of waits that ends, or for a lock with no known owner', () => {
        expect(lockCycles([lock('0xa', 2, 1), lock('0xb', 3, 2), lock('0xc', null, 3)]).threads.size).toBe(0);
        expect(lockCycles([]).threads.size).toBe(0);
    });
});

describe('groupMatches', () => {
    const groups = golden.groups as unknown as ThreadGroup[];
    const [none, waiting] = groups;
    if (none === undefined || waiting === undefined) {
        throw new Error('The golden thread report changed: it has fewer than two groups.');
    }

    it('matches a thread ID exactly, not as part of another', () => {
        expect(groupMatches(waiting, '4')).toBe(true);
        expect(groupMatches(none, '4')).toBe(false);
    });

    it("matches a method or module in the stack, or the group's title, ignoring case", () => {
        expect(groupMatches(waiting, 'waitsubsystem')).toBe(true);
        expect(groupMatches(none, 'NO MANAGED')).toBe(true);
        expect(groupMatches(none, 'WaitSubsystem')).toBe(false);
    });

    it('matches every group when nothing was typed', () => {
        expect(groups.every((g) => groupMatches(g, '  '))).toBe(true);
    });
});

describe('groupHeadline', () => {
    const [native, locked, sleeping] = golden.groups as [ThreadGroup, ThreadGroup, ThreadGroup];

    it("names the program's own method and the call it waits in, with the top of the stack beside it", () => {
        expect(groupHeadline(locked)).toEqual({
            headline: '2 threads in Ledger.Transfer, in a call to Monitor.Enter',
            top: 'System.Threading.WaitSubsystem+ThreadWaitInfo.Wait',
        });
        expect(groupHeadline(sleeping).headline).toBe('Thread 1 in Program.Main, in a call to Thread.Sleep');
    });

    it("keeps the title of a stack with none of the program's own code", () => {
        expect(groupHeadline(native)).toEqual({
            headline: "2 threads with no .NET method on the stack: still .NET threads, the runtime's own or ones in native code",
            top: null,
        });
    });
});

describe('the roles and names of threads', () => {
    const report = golden as unknown as ThreadReport;
    const running = runningThreads(report);
    const [none, waiting, main] = report.groups;
    if (none === undefined || waiting === undefined || main === undefined) {
        throw new Error('The golden thread report changed: it has fewer than three groups.');
    }

    it('names each role in words, and leaves out a role of a newer engine', () => {
        expect(roleWords('thread-pool-gate')).toBe('thread-pool gate');
        expect(roleWords('finalizer')).toBe('finalizer');
        expect(roleWords('from-a-newer-engine')).toBeNull();
    });

    it('takes the running threads the runtime knows, not those that ended or that it has no record of', () => {
        expect([...running.keys()].sort()).toEqual([1, 2, 3, 4, 5]);
    });

    it('says a role or name once for a group whose threads all have it, and the rest for each thread', () => {
        expect(groupRoles(main.threads, running)).toEqual({ shared: ['main thread'], name: null, own: new Map() });
        expect(groupRoles(none.threads, running)).toEqual({ shared: [], name: null, own: new Map([[2, ['finalizer']]]) });
        expect(groupRoles(waiting.threads, running).own).toEqual(
            new Map([
                [4, ['“Transfer-1”']],
                [5, ['“Transfer-2”']],
            ]),
        );
        const workers = new Map([...running].map(([id, t]) => [id, { ...t, name: '.NET TP Worker', roles: ['thread-pool-worker' as const] }]));
        expect(groupRoles(waiting.threads, workers)).toEqual({ shared: ['thread-pool worker'], name: '.NET TP Worker', own: new Map() });
    });

    it('finds a group by a thread’s OS thread ID, name or role', () => {
        const os = waiting.threads[0]?.osThreadId ?? 0;
        expect(groupMatches(waiting, `0x${os.toString(16)}`, running)).toBe(true);
        expect(groupMatches(none, `0x${os.toString(16)}`, running)).toBe(false);
        expect(groupMatches(waiting, 'transfer-2', running)).toBe(true);
        expect(groupMatches(none, 'FINALIZER', running)).toBe(true);
        expect(groupMatches(none, 'finalizer')).toBe(false);
    });

    it('shortens the types of a method’s parameters, enough to tell overloads apart, unless the expert view wants all of it', () => {
        const signature = 'Shop.Ledger.Transfer(Shop.Account, System.Collections.Generic.List`1<System.String>, Boolean ByRef)';
        expect(methodTitle('Shop.Ledger.Transfer', signature, false)).toBe('Shop.Ledger.Transfer(Account, List`1<String>, Boolean ByRef)');
        expect(methodTitle('Shop.Ledger.Transfer', signature, true)).toBe(signature);
        expect(methodTitle('Shop.Ledger.Transfer', null, false)).toBe('Shop.Ledger.Transfer');
    });
});
