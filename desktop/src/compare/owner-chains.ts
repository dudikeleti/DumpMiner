import type { OwnerChange } from '../host/protocol';

/** A chain of owners that grew: its top, a growing owner whose parent did not grow, and its end, where the objects accumulate. */
export interface OwnerChain {
    readonly top: OwnerChange;
    readonly end: OwnerChange;
}

/**
 * The chains among the owners of a diff, in the order of their tops: from each top, the growing owner directly below that
 * gained the most bytes, down to one with no growing owner below it, as the verdict of the diff follows them.
 */
export function ownerChains(owners: readonly OwnerChange[]): OwnerChain[] {
    const growing = owners.filter((owner) => owner.growing);
    const signatures = new Set(growing.map((owner) => owner.signature));
    const below = new Map<string, OwnerChange[]>();
    for (const owner of growing) {
        if (owner.parent !== null) {
            below.set(owner.parent, [...(below.get(owner.parent) ?? []), owner]);
        }
    }

    // The growing owner directly below that gained the most; the first of equal gains, as the report sorts the shorter first.
    const largest = (owner: OwnerChange): OwnerChange | null =>
        (below.get(owner.signature) ?? []).reduce<OwnerChange | null>(
            (best, child) => (best === null || child.bytesDelta > best.bytesDelta ? child : best),
            null,
        );
    return growing
        .filter((owner) => owner.parent === null || !signatures.has(owner.parent))
        .map((top) => {
            let end = top;
            // Bounded, so that parents that loop end the walk.
            for (let next = largest(end), steps = 0; next !== null && steps < growing.length; next = largest(end), steps++) {
                end = next;
            }

            return { top, end };
        });
}
