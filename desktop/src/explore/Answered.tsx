import { useEffect, useState, type ReactNode } from 'react';
import { Button } from 'react-aria-components';
import { useExplorer } from './context';
import { reasonAdvice, reasonText } from '../report/reasons';
import type { Answer, Query } from './explore-session';

/** After this long, a request that has not answered says why it can take a while. */
const SLOW_MS = 3000;

/** Failures that asking again cannot change: what was asked for is not in the dump, or not something to ask for. */
export const NOT_FOUND: ReadonlySet<string> = new Set(['unknown-object', 'unknown-method', 'unknown-type', 'unknown-thread', 'invalid-arguments']);

/**
 * An answer of the dump: what is being read while it runs, with a way to stop it; why it failed, with a way to ask
 * again; or the result.
 */
export function Answered<T>({
    answer,
    query,
    doing,
    hints = {},
    children,
}: {
    answer: Answer<T>;
    query: Query;
    /** What the request does, as a sentence without its full stop, such as "Reading every thread's stack". */
    doing: string;
    /** The page's own hint for a failure, by error code, where the engine's speaks of the command line and MCP. */
    hints?: Readonly<Record<string, string>>;
    children: (result: T) => ReactNode;
}) {
    const session = useExplorer()?.session ?? null;
    switch (answer.status) {
        case 'running':
            return (
                <div className="answer-wait">
                    <p className="status" role="status">
                        {doing}…
                    </p>
                    <Slow />
                    {session !== null && (
                        <Button className="react-aria-Button quiet" onPress={() => session.stop(query)}>
                            Stop
                        </Button>
                    )}
                </div>
            );
        case 'stopped':
            return (
                <div className="answer-wait">
                    <p className="status" role="status">
                        Stopped.
                    </p>
                    {session !== null && (
                        <Button className="react-aria-Button quiet" onPress={() => session.again(query)}>
                            Start again
                        </Button>
                    )}
                </div>
            );
        case 'failed':
            return (
                <div className="banner error" role="alert">
                    <p>{answer.message}</p>
                    {(hints[answer.code ?? ''] ?? answer.hint) !== null && <p className="small">{hints[answer.code ?? ''] ?? answer.hint}</p>}
                    {session !== null && !NOT_FOUND.has(answer.code ?? '') && (
                        <Button className="react-aria-Button quiet" onPress={() => session.again(query)}>
                            Try again
                        </Button>
                    )}
                </div>
            );
        case 'done':
            return children(answer.result);
    }
}

function Slow() {
    const [slow, setSlow] = useState(false);
    useEffect(() => {
        const timer = setTimeout(() => setSlow(true), SLOW_MS);
        return () => clearTimeout(timer);
    }, []);
    return slow ? (
        <p className="small mute">
            This can take a while on a large dump. The dump answers one request at a time, so this also waits for any request before it, such as the measuring
            of the Memory tab.
        </p>
    ) : null;
}

/** Why a report of the dump is partial or empty, with what the user can do about it; nothing for a complete one. */
export function Incomplete({ status, reasonCode }: { status: 'complete' | 'partial' | 'failed'; reasonCode: string | null }) {
    if (status === 'complete') {
        return null;
    }

    const code = reasonCode ?? status;
    const advice = reasonAdvice(code);
    return (
        <div className="banner">
            <p>
                <b>{status === 'failed' ? 'Not read' : 'Partly read'}</b>: {reasonText(code)}.
            </p>
            {advice !== null && <p className="small">{advice}</p>}
        </div>
    );
}
