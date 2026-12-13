import { describe, expect, it } from 'vitest';
import type { OwnerChange } from '../host/protocol';
import { ownerChains } from './owner-chains';

const owner = (signature: string, parent: string | null, bytesDelta: number, growing = true): OwnerChange =>
    ({ signature, parent, bytesDelta, growing, root: { kind: 'static-field', name: 'App.Feed' }, steps: [] }) as unknown as OwnerChange;

describe('owner chains', () => {
    it('start at each growing owner whose parent did not grow and end where the larger gain leads', () => {
        const owners = [
            owner('top', null, 30),
            owner('small', 'top', 5),
            owner('large', 'top', 20),
            owner('still', 'large', 9, false),
            owner('end', 'large', 8),
            owner('under-still', 'still', 7),
            owner('alone', null, 4),
        ];

        expect(ownerChains(owners).map(({ top, end }) => `${top.signature}>${end.signature}`)).toEqual(['top>end', 'under-still>under-still', 'alone>alone']);
    });

    it('leave out owners whose parents loop, which have no top', () => {
        expect(ownerChains([owner('x', 'y', 2), owner('y', 'x', 1), owner('a', null, 1)]).map(({ top }) => top.signature)).toEqual(['a']);
    });
});
