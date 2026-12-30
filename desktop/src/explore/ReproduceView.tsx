import { useEffect, useRef, useState } from 'react';
import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import { HostError } from '../host/client';
import type { ReproducedFrame, ReproduceReport } from '../host/protocol';
import { plural } from '../report/format';
import { MemberName, useNames } from '../report/names';
import { Incomplete } from './Answered';
import { ilLabel } from './il';
import { useExplorer, useKept } from './context';
import { ObjectLink, PlaceLink, TypeLink } from './links';
import { codePlace } from './places';
import { programWords, sandboxWords, tierWords, verdictWords } from './reproduce-words';

/** Where a rerun stands: not asked, running since a time, stopped, failed, or done with the host's report. */
type Rerun =
    | { readonly status: 'idle' }
    | { readonly status: 'running'; readonly since: number }
    | { readonly status: 'stopped' }
    | { readonly status: 'failed'; readonly message: string; readonly hint: string | null }
    | { readonly status: 'done'; readonly report: ReproduceReport };

/**
 * Runs a thread's frames of its exception again, in a sandbox, when the user asks: it runs the program's code, so it
 * never starts by itself. The report is kept with the dump's explorer until the dump closes.
 */
export function RunAgain({ thread }: { thread: number }) {
    const session = useExplorer()?.session ?? null;
    const [kept, keep] = useKept<ReproduceReport | null>(`reproduce:${String(thread)}`, null);
    const [rerun, setRerun] = useState<Rerun>(kept === null ? { status: 'idle' } : { status: 'done', report: kept });
    const stop = useRef<AbortController | null>(null);
    const [now, setNow] = useState(() => Date.now());
    const running = rerun.status === 'running';

    useEffect(() => {
        if (!running) {
            return;
        }

        const timer = setInterval(() => setNow(Date.now()), 1000);
        return () => clearInterval(timer);
    }, [running]);

    // Leaving the view stops a rerun that runs.
    useEffect(() => () => stop.current?.abort(), []);

    const start = () => {
        if (session === null) {
            return;
        }

        const controller = new AbortController();
        stop.current = controller;
        setNow(Date.now());
        setRerun({ status: 'running', since: Date.now() });
        session.reproduce(thread, controller.signal).then(
            (report) => {
                if (!controller.signal.aborted) {
                    keep(report);
                    setRerun({ status: 'done', report });
                }
            },
            (error: unknown) => {
                if (!controller.signal.aborted) {
                    setRerun({
                        status: 'failed',
                        message: error instanceof Error ? error.message : String(error),
                        hint: error instanceof HostError ? (error.detail?.hint ?? null) : null,
                    });
                }
            },
        );
    };

    return (
        <section className="rerun" aria-labelledby={`rerun-${String(thread)}`}>
            <h4 id={`rerun-${String(thread)}`}>Run again in a sandbox</h4>
            {rerun.status !== 'done' && (
                <p className="small">
                    DumpMiner can run this thread’s frames of your program again, each with the arguments the dump holds, to see whether one throws the same
                    exception outside the process. This runs your program’s code, in a sandbox that cannot reach the network or your files; where no sandbox can
                    be made, nothing runs and the result says why.
                </p>
            )}
            {rerun.status === 'running' ? (
                <div className="note-wait">
                    <p role="status">Running the frames again… {plural(Math.max(0, Math.floor((now - rerun.since) / 1000)), 'second')}</p>
                    <Button
                        className="react-aria-Button quiet"
                        onPress={() => {
                            stop.current?.abort();
                            setRerun({ status: 'stopped' });
                        }}
                    >
                        Stop
                    </Button>
                </div>
            ) : (
                <Button className="react-aria-Button" isDisabled={session === null} onPress={start}>
                    {rerun.status === 'done' ? 'Run again' : 'Run again in a sandbox'}
                </Button>
            )}
            {rerun.status === 'stopped' && <p className="small mute">Stopped. The rerun that was running was ended, and nothing was kept.</p>}
            {rerun.status === 'failed' && (
                <div className="banner error" role="alert">
                    <p>{rerun.message}</p>
                    {rerun.hint !== null && <p className="small">{rerun.hint}</p>}
                </div>
            )}
            {rerun.status === 'done' && <Reproduction report={rerun.report} />}
        </section>
    );
}

/** What running a thread's frames again showed: whether the exception came back, each frame's rerun, and the sandbox. */
export function Reproduction({ report }: { report: ReproduceReport }) {
    const { sandbox, exception, frames } = report;
    const notRun = sandbox.kind === null;
    const shared = sharedReason(frames);
    const names = useNames();
    return (
        <div className="reproduction">
            {notRun && sandbox.unavailable !== null ? (
                <p className="banner">
                    <b>No frame was run</b>: {sandbox.unavailable}
                </p>
            ) : report.reasonCode === 'no-exception' ? (
                <p className="banner">
                    <b>Nothing to run again</b>: no thread of this dump has a managed exception.
                </p>
            ) : (
                <>
                    <Incomplete status={report.status} reasonCode={report.reasonCode} />
                    {report.status !== 'failed' && <p>{verdictWords(report, names)}</p>}
                </>
            )}
            {exception !== null && (
                <p className="small">
                    The dump’s exception: <TypeLink type={exception.type} />
                    {exception.message !== null && <>, “{exception.message}”</>}.
                </p>
            )}
            {frames.length > 0 && (
                <>
                    <p className="small mute">{plural(frames.length, 'frame')} of your program, the innermost first:</p>
                    <ol className="plain frames-run">
                        {frames.map((frame) => (
                            <FrameItem key={frame.index} frame={frame} sharedReason={shared} />
                        ))}
                    </ol>
                    {shared !== null && <p className="small">Each frame: {shared}</p>}
                </>
            )}
            <p className="small">{sandboxWords(report)}</p>
            <p className="small mute">{programWords(report)}</p>
            {report.notes.length > 0 && (
                <ul className="small">
                    {report.notes.map((note) => (
                        <li key={note}>{note}</li>
                    ))}
                </ul>
            )}
        </div>
    );
}

function FrameItem({ frame, sharedReason }: { frame: ReproducedFrame; sharedReason: string | null }) {
    const expert = useExpert();
    const { method } = frame;
    const args = frame.arguments;
    return (
        <li>
            <div>
                <b>Frame {frame.index}</b>{' '}
                {method.methodDesc !== null ? (
                    <PlaceLink to={codePlace(method.methodDesc)} mono>
                        <MemberName name={method.name} />
                    </PlaceLink>
                ) : (
                    <span className="mono">
                        <MemberName name={method.name} />
                    </span>
                )}
                {method.module !== null && <span className="small mute"> {method.module}</span>}
            </div>
            {/* Where the frame is in its IL and the tier of its code are for the expert: a missing argument's reason says when optimized code is why. */}
            {expert && (
                <div className="small">
                    {frame.ilOffset === null ? 'At an IL offset that is not known.' : `At ${ilLabel(frame.ilOffset)}.`} {tierWords(frame)}
                </div>
            )}
            <div className="small">
                {args === null ? (
                    'Its arguments were not read.'
                ) : args.length === 0 ? (
                    'It has no arguments.'
                ) : args.every((a) => a.available) ? (
                    <>
                        {args.length === 1 ? 'Its argument' : 'Its arguments'} {listed(args.map(argumentName))}: {args.length === 1 ? 'read' : 'all read'} from
                        the dump.
                    </>
                ) : (
                    <>
                        Arguments:{' '}
                        {args.map((argument, i) => (
                            <span key={`${String(i)}-${argument.name}`}>
                                {i > 0 && '; '}
                                <span className="mono">{argumentName(argument, i)}</span> <ArgumentWords argument={argument} />
                            </span>
                        ))}
                        .
                    </>
                )}
            </div>
            <div className="small">
                <b>{OUTCOMES[frame.outcome]}</b>
                {frame.tried !== null && frame.tried > 1 && <>, after {plural(frame.tried, 'choice')} of arguments</>}
                {frame.thrown !== null && frame.outcome !== 'reproduced' && (
                    <>
                        : <TypeLink type={frame.thrown.type} />
                        {frame.thrown.message !== null && <>, “{frame.thrown.message}”</>}
                    </>
                )}
                {frame.reason !== null && frame.reason !== sharedReason && frame.outcome !== 'returned' && <span className="mute"> {frame.reason}</span>}
            </div>
            {frame.fixed !== null && (
                <div className="small">
                    With the fixed build: {OUTCOMES[frame.fixed.outcome]}
                    {frame.fixed.reason !== null && frame.fixed.outcome !== 'returned' && <span className="mute"> {frame.fixed.reason}</span>}
                </div>
            )}
        </li>
    );
}

type Argument = NonNullable<ReproducedFrame['arguments']>[number];

const argumentName = (argument: Argument, i: number): string => (argument.name === '' ? `argument ${String(i)}` : argument.name);

const listed = (names: readonly string[]): string => (names.length === 1 ? names.join('') : `${names.slice(0, -1).join(', ')} and ${names.at(-1) ?? ''}`);

/** The reason every frame's rerun gives, when they all give the same one, said once rather than under each frame. */
export function sharedReason(frames: readonly ReproducedFrame[]): string | null {
    const reasons = new Set(frames.map((f) => f.reason));
    const [only] = reasons;
    return frames.length > 1 && reasons.size === 1 && only !== undefined ? only : null;
}

function ArgumentWords({ argument }: { argument: Argument }) {
    if (argument.available) {
        return <>read from the dump</>;
    }

    if (argument.guessed === null) {
        return <span className="mute">not read from the dump, and no object could stand for it</span>;
    }

    const of = argument.candidates !== null && argument.candidates > 1 ? ` of ${String(argument.candidates)} candidates` : '';
    return (
        <>
            not read from the dump, guessed as <ObjectLink address={argument.guessed} />
            {of}
        </>
    );
}

const OUTCOMES: Record<ReproducedFrame['outcome'], string> = {
    reproduced: 'Threw the dump’s exception again',
    'other-exception': 'Threw another exception',
    returned: 'Returned without throwing',
    'timed-out': 'Did not end within the time limit',
    'arguments-unavailable': 'Not run: its arguments could not be read',
    'not-on-stack': 'Not run: the frame is not on the thread’s stack any more',
    'setup-failed': 'Could not be set up',
    crashed: 'Crashed the rerun',
    'not-run': 'Not run',
};
