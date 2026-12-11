import { useState } from 'react';
import { Button } from 'react-aria-components';
import { checkForUpdate, installUpdate, type Progress, type Update } from '../host/updates';

type State =
    | { kind: 'idle' }
    | { kind: 'checking' }
    | { kind: 'latest' }
    | { kind: 'available'; update: Update }
    | { kind: 'installing'; update: Update; progress: Progress | null }
    | { kind: 'failed'; message: string };

const message = (error: unknown) => (error instanceof Error ? error.message : String(error));

/** Checks for a newer release when the person asks, and installs it when they agree. */
export function UpdateControl() {
    const [state, setState] = useState<State>({ kind: 'idle' });

    const check = () => {
        setState({ kind: 'checking' });
        checkForUpdate().then(
            (update) => setState(update === null ? { kind: 'latest' } : { kind: 'available', update }),
            (error: unknown) => setState({ kind: 'failed', message: `Could not check for updates: ${message(error)}` }),
        );
    };

    const install = (update: Update) => {
        setState({ kind: 'installing', update, progress: null });
        installUpdate((progress) => setState({ kind: 'installing', update, progress })).catch((error: unknown) =>
            setState({ kind: 'failed', message: `Could not install DumpMiner ${update.version}: ${message(error)}` }),
        );
    };

    return (
        <span className="update small">
            <span role="status">{describe(state)}</span>
            {state.kind === 'available' ? (
                <Button className="react-aria-Button header-button" onPress={() => install(state.update)}>
                    Install and restart
                </Button>
            ) : (
                state.kind !== 'installing' && (
                    <Button className="react-aria-Button header-button" isDisabled={state.kind === 'checking'} onPress={check}>
                        Check for updates
                    </Button>
                )
            )}
        </span>
    );
}

function describe(state: State): string {
    switch (state.kind) {
        case 'idle':
            return '';
        case 'checking':
            return 'Checking for updates…';
        case 'latest':
            return 'DumpMiner is up to date.';
        case 'available':
            return `DumpMiner ${state.update.version} is available.`;
        case 'installing': {
            const { progress } = state;
            const share = progress?.total ? ` ${Math.floor((Math.min(progress.received, progress.total) * 100) / progress.total)}%` : '';
            return `Installing DumpMiner ${state.update.version}…${share}`;
        }
        case 'failed':
            return state.message;
    }
}
