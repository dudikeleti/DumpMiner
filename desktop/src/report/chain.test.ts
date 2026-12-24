import { describe, expect, it } from 'vitest';
import type { AnalysisReport } from '../host/protocol';
import golden from '../../../tests/golden/1.3/analysis-report.json';
import { causalChain } from './chain';

type Link = AnalysisReport['links'][number];

const finding = (id: string, ...subjects: string[]) => ({ id, ruleId: `R${id}`, subjects: subjects.map((s) => ({ kind: 'thread', id: s })) });

const report = (findings: (ReturnType<typeof finding> & Record<string, unknown>)[], links: [string, string, Link['relation']][], lead?: string) =>
    ({
        findings,
        links: links.map(([from, to, relation]) => ({ from, to, relation })),
        verdict: { findingIds: lead === undefined ? [] : [lead] },
    }) as unknown as AnalysisReport;

const shape = (r: AnalysisReport) => {
    const { stations, rest } = causalChain(r);
    return { stations: stations.map((s) => [s.finding.id, s.via, s.twins.map((t) => t.id)]), rest: rest.map((f) => f.id) };
};

describe('causalChain', () => {
    it('reads the golden report from the contributing finding to the cause', () => {
        expect(shape(golden as unknown as AnalysisReport)).toEqual({
            stations: [
                ['F2', null, []],
                ['F1', 'contributes-to', []],
            ],
            rest: [],
        });
    });

    it('makes a finding a link leads to its own station, even about the same subjects', () => {
        // Sync over async on threads 1 and 2 causes thread pool starvation, reported about the same threads.
        const r = report([finding('F1', '1', '2'), finding('F2', '1', '2')], [['F1', 'F2', 'causes']], 'F1');
        expect(shape(r).stations).toEqual([
            ['F1', null, []],
            ['F2', 'causes', []],
        ]);
    });

    it('makes one station of two findings a finding leads to in the same way about the same subjects, led by the surer one', () => {
        // A fragmented heap contributes to an exception in flight and to the unhandled exception: one exception, two rules.
        const r = report(
            [
                { ...finding('F1', '5'), role: 'cause', confidence: 'medium', severity: 'high' },
                { ...finding('F2', '5'), role: 'cause', confidence: 'high', severity: 'high' },
                { ...finding('F3', '9'), role: 'cause', confidence: 'high', severity: 'high' },
            ],
            [
                ['F3', 'F1', 'contributes-to'],
                ['F3', 'F2', 'contributes-to'],
            ],
            'F2',
        );
        expect(shape(r)).toEqual({
            stations: [
                ['F3', null, []],
                ['F2', 'contributes-to', ['F1']],
            ],
            rest: [],
        });
    });

    it('joins an unlinked finding about the same subjects to the station', () => {
        const r = report([finding('F1', '1'), finding('F2', '1'), finding('F3', '9')], [], 'F1');
        expect(shape(r)).toEqual({ stations: [['F1', null, ['F2']]], rest: ['F3'] });
    });

    it('follows the links of a twin', () => {
        const r = report([finding('F1', '1'), finding('F2', '1'), finding('F3', '2')], [['F2', 'F3', 'causes']], 'F1');
        expect(shape(r).stations).toEqual([
            ['F1', null, ['F2']],
            ['F3', 'causes', []],
        ]);
    });

    it('stops at a finding it has already placed when the links go round', () => {
        const r = report(
            [finding('F1', '1'), finding('F2', '2'), finding('F3', '3')],
            [
                ['F1', 'F2', 'causes'],
                ['F2', 'F3', 'causes'],
                ['F3', 'F2', 'contributes-to'],
            ],
            'F1',
        );
        expect(shape(r).stations.map(([id]) => id)).toEqual(['F1', 'F2', 'F3']);
    });

    it('leaves findings without links outside the chain, except the lead', () => {
        const r = report([finding('F1', '1'), finding('F2', '2')], [], 'F2');
        expect(shape(r)).toEqual({ stations: [['F2', null, []]], rest: ['F1'] });
    });
});
