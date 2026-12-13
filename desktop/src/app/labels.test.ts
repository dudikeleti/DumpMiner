import { describe, expect, it } from 'vitest';
import type { Finding, Verdict } from '../host/protocol';
import { checkLabel, verdictStatus } from './labels';

const verdict = (kind: Verdict['kind'], findingIds: string[] = []): Verdict => ({ kind, text: '', findingIds });
const finding = (confidence: Finding['confidence']): Finding => ({ confidence }) as Finding;
const lead = (role: Finding['role']): Finding[] => [{ id: 'F1', role, confidence: 'medium' } as Finding];

describe('Labels', () => {
    it('says which kind of inconclusive verdict the status line reports', () => {
        expect(verdictStatus(verdict('diagnosed', ['F1']), lead('cause'))).toBe('Diagnosed');
        expect(verdictStatus(verdict('inconclusive', ['F1']), lead('cause'))).toBe('Likely cause found, not proven');
        expect(verdictStatus(verdict('inconclusive', ['F1']), lead('symptom'))).toBe('Best lead found, not proven');
        expect(verdictStatus(verdict('inconclusive', ['F1']), [])).toBe('Best lead found, not proven');
        expect(verdictStatus(verdict('inconclusive'), [])).toBe('No known problem found, but some checks could not decide');
        expect(verdictStatus(verdict('no-findings'), [])).toBe('No known problem found');
    });

    it('says that a check found only what it is not sure of is not proven', () => {
        expect(checkLabel('found', [finding('high')])).toBe('Found');
        expect(checkLabel('found', [finding('medium'), finding('low')])).toBe('Found, not proven');
        expect(checkLabel('found', [finding('medium'), finding('high')])).toBe('Found');
        expect(checkLabel('ruled-out', [])).toBe('Ruled out');
    });
});
