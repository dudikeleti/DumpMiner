import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it } from 'vitest';
import type { AnalysisReport, RuleCatalog } from '../host/protocol';
import golden from '../../../tests/golden/0.2/analysis-report.json';
import goldenCatalog from '../../../tests/golden/0.2/rule-catalog.json';
import { setExpert, setShowCheckIds } from '../app/expert';
import { EvidenceBody, type Evidence } from './Evidence';
import { Report } from './Report';

const report = golden as unknown as AnalysisReport;
const catalog = goldenCatalog as unknown as RuleCatalog;
const evidence = (id: string): Evidence => {
    const found = report.evidence[id];
    if (found === undefined) {
        throw new Error(`The golden report changed: it has no ${id}.`);
    }

    return found;
};

const body = (id: string): string => renderToStaticMarkup(<EvidenceBody evidence={evidence(id)} />);

describe('the expert view', () => {
    afterEach(() => {
        setExpert(false);
        setShowCheckIds(false);
    });

    it('is off at first: no rule IDs, addresses, OS thread IDs or SOS', () => {
        const markup = renderToStaticMarkup(<Report report={report} catalog={catalog} />) + ['E1', 'E2', 'E3', 'E6'].map(body).join('');
        expect(markup).not.toContain('confidence · ');
        expect(markup).not.toContain('0x7f5000');
        expect(markup).not.toContain('0x7f4000');
        expect(markup).not.toContain('OS 0x');
        expect(markup).not.toContain('The same in SOS');
    });

    it('adds addresses, OS thread IDs, signatures and the same view in SOS, but not the check IDs', () => {
        setExpert(true);
        expect(renderToStaticMarkup(<Report report={report} catalog={catalog} />)).not.toContain('confidence · ');
        expect(body('E6')).toContain('<code>pe 0x7f5000</code>');
        expect(body('E3')).toContain('<code>gcroot 0x7f4000</code>');
        expect(body('E3')).toContain('fedcba9876543210');
        expect(body('E2')).toContain('<code>syncblk</code>');
        expect(body('E1')).toContain('0x4d2');
        expect(body('E1')).toContain('0123456789abcdef');
        expect(body('E1')).toContain('<code>clrstack -all</code>');
        expect(body('E5')).toContain('<code>eeheap -gc</code>');
    });

    it('leaves the check IDs to their own setting, which shows them beside each check, with the expert view off too', () => {
        setShowCheckIds(true);
        const markup = renderToStaticMarkup(<Report report={report} catalog={catalog} />);
        expect(markup).toContain('high confidence · <span class="mono">DM9001</span>');
        expect(markup).toContain('<li>Rule DM9005<span class="mute mono"> DM9005</span></li>');
        expect(markup).toContain('<b>Rule DM9003</b><span class="small mute mono"> DM9003</span>');
        expect(markup).not.toContain('The same in SOS');
    });

    it('shows every frame, also those outside the program', () => {
        expect(body('E1')).toContain('<li class="fold small mute">2 frames outside your code</li>');
        setExpert(true);
        expect(body('E1')).not.toContain('class="fold');
        expect(body('E1')).toContain('Fold the frames outside your code');
    });
});
