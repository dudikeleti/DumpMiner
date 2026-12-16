import type { ReproducedFrame, ReproduceReport } from '../host/protocol';
import { bytes, csharpNames, plural, type Names } from '../report/format';

const TIERS: Record<NonNullable<ReproducedFrame['tier']>, string> = {
    untiered: 'compiled once, without tiering',
    'min-opts': 'compiled without optimizations',
    optimized: 'optimized',
    'quick-jitted': 'tier 0, the quick first compilation',
    'quick-jitted-instrumented': 'tier 0, instrumented',
    tier1: 'tier 1, fully optimized',
    'tier1-instrumented': 'tier 1, instrumented',
    'tier1-osr': 'tier 1, replacing a long-running loop',
    'ready-to-run': 'precompiled (ReadyToRun)',
};

/** A tier of native code in words, such as "tier 0, the quick first compilation". */
export const tierName = (tier: NonNullable<ReproducedFrame['tier']>): string => TIERS[tier];

/** The code a frame ran, in words: its tier, and whether it was optimized, which decides whether its arguments are still there. */
export function tierWords(frame: ReproducedFrame): string {
    const tier = frame.tier === null ? 'Code of an unknown tier' : `Code ${TIERS[frame.tier]}`;
    return frame.optimized === null ? `${tier}.` : `${tier}, ${frame.optimized ? 'optimized' : 'not optimized'}.`;
}

/** Whether the exception came back, and from which frame; and whether a fixed build stopped it. */
export function verdictWords(report: ReproduceReport, names: Names = csharpNames): string {
    const exception = report.exception === null ? 'the dump’s exception' : names.type(report.exception.type);
    const again = report.frames.filter((f) => f.outcome === 'reproduced');
    const first = again.at(-1);
    const reproduced =
        first === undefined
            ? `No frame threw ${exception} again, so the rerun does not reproduce the failure.`
            : again.length === 1
              ? `Frame ${String(first.index)}, ${names.member(first.method.name)}, threw ${exception} again with the dump’s state: the failure reproduces outside the process.`
              : `${String(again.length)} frames threw ${exception} again with the dump’s state, the outermost frame ${String(first.index)}, ${names.member(first.method.name)}: the failure reproduces outside the process.`;
    const fixed = report.fixConfirmed === null ? '' : report.fixConfirmed ? ' The fixed build no longer throws it.' : ' The fixed build still throws it.';
    return `${reproduced}${fixed}`;
}

// Each kind of sandbox, in words; a new kind fails to compile until it is worded.
const SANDBOXES: Record<NonNullable<ReproduceReport['sandbox']['kind']>, string> = {
    'linux-namespaces': 'Linux namespaces, with no capabilities',
    'windows-app-container': 'a Windows app container, with no capabilities, in a job object',
};

/** What the sandbox kept the reruns from, or why there was none. */
export function sandboxWords(report: ReproduceReport): string {
    const { sandbox, runtimes } = report;
    const runtime = `The reruns ${sandbox.kind === null ? 'would run' : 'ran'} on .NET ${runtimes.rerun}${runtimes.dump === null ? '' : `; the process ran on .NET ${runtimes.dump}`}.`;
    if (sandbox.kind === null) {
        return runtime;
    }

    const can = (allowed: boolean, yes: string, no: string) => (allowed ? yes : no);
    return [
        `Sandbox: ${SANDBOXES[sandbox.kind]};`,
        `${can(sandbox.network, 'it could reach a network', 'no network')},`,
        `${can(sandbox.fileReads, 'it could read your files', 'no reading your files')},`,
        `${can(sandbox.fileWrites, 'it could write your files', 'writing only in an empty temporary folder, deleted after')},`,
        `${can(sandbox.otherProcesses, 'it could see other processes', 'no other processes')},`,
        `${can(sandbox.realClock, 'the real clock', 'the dump’s time')};`,
        `each rerun up to ${plural(sandbox.timeLimitSeconds, 'second')} and ${bytes(sandbox.heapLimitBytes)} of heap.`,
        runtime,
    ].join(' ');
}

/** Where the program's assemblies came from. */
export function programWords(report: ReproduceReport): string {
    if (report.program.length === 0) {
        return 'No assembly of the program was loaded.';
    }

    const from = (source: ReproduceReport['program'][number]) => (source.source === 'dump' ? 'the dump' : (source.path ?? `a ${source.source}`));
    return `The program’s assemblies, loaded from: ${report.program.map((p) => `${p.name} from ${from(p)}`).join('; ')}.`;
}
