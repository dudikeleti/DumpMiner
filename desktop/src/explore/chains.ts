import type { RootPath } from '../host/protocol';
import { rootKind, shortName } from '../report/format';

/** The type of the object whose field references a step of a chain; null for the first step, and after steps left out. */
export const holderOf = (path: RootPath, i: number): string | null => (i === 0 || path.omittedAfter === i ? null : (path.steps[i - 1]?.type ?? null));

const DELEGATE = /^System\.(EventHandler|Action|Func|Delegate|MulticastDelegate)\b/;

/** What a step of a chain is, for the steps whose runtime type or field names say little to someone who did not write .NET itself. */
export function stepGloss(holder: string | null, step: Pick<RootPath['steps'][number], 'type' | 'field'>): string | null {
    if (step.type.endsWith('Delegate+Wrapper[]') || (holder !== null && DELEGATE.test(holder) && step.field === '_invocationList')) {
        return "the list of an event's subscribers, one entry for each +=";
    }

    return holder !== null && DELEGATE.test(holder) && step.field === '_target' ? 'the object whose method the event calls' : null;
}

const isInvocationList = (step: RootPath['steps'][number]): boolean => step.type.endsWith('Delegate+Wrapper[]') || step.field === '_invocationList';

/**
 * What a delegate on a chain is to the event it belongs to: the delegate the event calls, which lists every subscriber,
 * or one subscriber's own delegate in that list; `pressable` adds what pressing the first shows. Null for other steps,
 * and next to steps left out.
 */
export function delegateRole(path: RootPath, i: number, pressable = true): string | null {
    const step = path.steps[i];
    if (step === undefined || !DELEGATE.test(step.type)) {
        return null;
    }

    const next = path.omittedAfter === i + 1 ? undefined : path.steps[i + 1];
    if (next !== undefined && isInvocationList(next)) {
        return `the delegate the event calls, which calls each subscriber in turn${pressable ? '; press it for the methods it calls and the objects it calls them on' : ''}`;
    }

    const previous = path.omittedAfter === i ? undefined : path.steps[i - 1];
    return previous !== undefined && isInvocationList(previous) ? "one subscriber's own delegate, an entry of that list" : null;
}

/**
 * What each delegate drawn in a reference graph is to its event, by its box's key, read from the arrows around it: the
 * delegate that points to a list of subscribers is the event's, and a delegate that such a list points to is one
 * subscriber's. Two boxes of one delegate type then no longer read alike.
 */
export function delegateRoles(
    nodes: readonly ({ readonly kind: 'object'; readonly key: string; readonly type: string } | { readonly kind: string; readonly key: string })[],
    edges: readonly { readonly from: string; readonly to: string; readonly label: string | null }[],
): Map<string, string> {
    const types = new Map(nodes.flatMap((node) => ('type' in node ? [[node.key, node.type] as const] : [])));
    const delegate = (key: string) => DELEGATE.test(types.get(key) ?? '');
    const lists = new Set([
        ...nodes.flatMap((node) => ('type' in node && node.type.endsWith('Delegate+Wrapper[]') ? [node.key] : [])),
        ...edges.filter((edge) => edge.label === '._invocationList').map((edge) => edge.to),
    ]);
    const roles = new Map<string, string>();
    for (const { from, to } of edges) {
        if (lists.has(to) && delegate(from)) {
            roles.set(from, 'the event');
        }

        if (lists.has(from) && delegate(to)) {
            roles.set(to, 'one subscriber');
        }
    }

    return roles;
}

/** What the fields of .NET's own delegates that a reference graph labels arrows with hold, by label. */
export const RUNTIME_LABELS: Readonly<Record<string, string>> = {
    '._invocationList': "the list of an event's subscribers, one entry for each +=",
    '._helperObject': "the list of an event's subscribers, one entry for each +=",
    '._target': 'the object whose method the delegate calls',
};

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
