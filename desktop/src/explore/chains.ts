import type { RootPath } from '../host/protocol';
import { rootKind, shortName } from '../report/format';

/** The type of the object whose field references a step of a chain; null for the first step, and after steps left out. */
export const holderOf = (path: RootPath, i: number): string | null => (i === 0 || path.omittedAfter === i ? null : (path.steps[i - 1]?.type ?? null));

const DELEGATE = /^System\.(EventHandler|Action|Func|Delegate|MulticastDelegate)\b/;

/** What a step of a chain is, for the steps whose runtime type or field names say little to someone who did not write .NET itself. */
export function stepGloss(holder: string | null, step: RootPath['steps'][number]): string | null {
    if (step.type.endsWith('Delegate+Wrapper[]') || (holder !== null && DELEGATE.test(holder) && step.field === '_invocationList')) {
        return "the list of an event's subscribers, one entry for each +=";
    }

    return holder !== null && DELEGATE.test(holder) && step.field === '_target' ? 'the object whose method the event calls' : null;
}

/** The cuts that would remove a chain's references: its root, when it has a name a cut can take, and each field on it. */
export function chainCuts(path: RootPath): { cut: string; words: string }[] {
    const cuts: { cut: string; words: string }[] = [];
    const { root, steps } = path;
    if ((root.kind === 'static-field' || root.kind === 'thread-static' || root.kind === 'handle') && root.name !== '') {
        cuts.push({ cut: `root:${root.name}`, words: `the ${rootKind(root.kind)} ${root.name} let go` });
    }

    steps.forEach((step, i) => {
        const holder = holderOf(path, i);
        if (holder !== null && step.field !== null && !step.field.startsWith('[')) {
            const field = `${holder}.${step.field}`;
            if (!cuts.some((c) => c.cut === `field:${field}`)) {
                const gloss = stepGloss(holder, step);
                cuts.push({ cut: `field:${field}`, words: `every ${shortName(holder)} let go of its ${step.field}${gloss === null ? '' : `, ${gloss}`}` });
            }
        }
    });
    return cuts;
}
