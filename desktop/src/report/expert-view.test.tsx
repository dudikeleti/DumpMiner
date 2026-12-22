import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it } from 'vitest';
import type { AnalysisReport, RuleCatalog } from '../host/protocol';
import golden from '../../../tests/golden/1.2/analysis-report.json';
import goldenCatalog from '../../../tests/golden/1.2/rule-catalog.json';
import { setExpert, setShowCheckIds } from '../app/expert';
import { EvidenceBody, staticRootSos, type Evidence } from './Evidence';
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

    it('adds addresses, OS thread IDs, signatures, the same view in SOS, check and finding IDs, and each finding as the report stores it', () => {
        setExpert(true);
        const markup = renderToStaticMarkup(<Report report={report} catalog={catalog} />);
        expect(markup).toContain('high confidence · <span class="mono">DM9001</span> · finding <span class="mono">F1</span>');
        expect(markup).toContain('<li>Rule DM9005<span class="mute mono"> DM9005</span></li>');
        // The JSON the command-line tool writes for the finding and its evidence, the same names and numbers.
        const stored = /<pre class="stored-json small"[^>]*>([^<]*)<\/pre>/.exec(markup)?.[1] ?? '';
        const parsed = JSON.parse(
            stored
                .replace(/&quot;/g, '"')
                .replace(/&#x27;/g, "'")
                .replace(/&lt;/g, '<')
                .replace(/&gt;/g, '>')
                .replace(/&amp;/g, '&'),
        ) as {
            finding: { id: string };
            evidence: Record<string, unknown>;
        };
        const first = report.findings.find((f) => f.id === parsed.finding.id);
        expect(parsed.finding).toEqual(first);
        const cited = (first?.evidenceIds ?? []).filter((id) => id in report.evidence);
        expect(cited.length).toBeGreaterThan(0);
        expect(Object.keys(parsed.evidence)).toEqual(cited);
        for (const id of cited) {
            expect(parsed.evidence[id]).toEqual(report.evidence[id]);
        }
        expect(body('E6')).toContain('<code>pe 0x7f5000</code>');
        expect(body('E3')).toContain('<code>gcroot 0x7f4000</code>');
        expect(body('E3')).not.toContain('thread-static');
        expect(body('E3')).toContain('fedcba9876543210');
        expect(body('E2')).toContain('<code>syncblk</code>');
        expect(body('E1')).toContain('0x4d2');
        expect(body('E1')).toContain('0123456789abcdef');
        expect(body('E1')).toContain('<code>clrstack -all</code>');
        expect(body('E5')).toContain('<code>eeheap -gc</code>');
    });

    it('says that gcroot finds no root for what a thread-static field keeps alive, and where SOS shows the field instead', () => {
        setExpert(true);
        const root = { kind: 'thread-static', name: 'Shop.Printing.Spooler.t_pages' } as const;
        const threadStatic = { ...evidence('E3'), root } as Evidence;
        const markup = renderToStaticMarkup(<EvidenceBody evidence={threadStatic} />);
        expect(markup).toContain('<code>gcroot 0x7f4000</code><code>name2ee *!Shop.Printing.Spooler</code>');
        expect(markup).toContain(
            'SOS&#x27;s gcroot does not follow thread-static fields, so it finds no root for this object, which Shop.Printing.Spooler.t_pages keeps alive. dumpclass with the method table that name2ee prints lists that field&#x27;s value on each thread.',
        );
        expect(staticRootSos({ kind: 'thread-static', name: 'Shop.Renderer<Shop.Rgba32>.t_palette' })?.commands).toEqual([]);
        expect(staticRootSos({ kind: 'stack', name: null })).toBeNull();
    });

    it('says that gcroot may name another static field for a static root, and where SOS shows the field instead', () => {
        setExpert(true);
        expect(body('E3')).toContain('<code>gcroot 0x7f4000</code><code>name2ee *!Shop.Cache</code>');
        expect(body('E3')).toContain(
            'SOS&#x27;s gcroot may print another static field&#x27;s name for this root, Shop.Cache.Items. dumpclass with the method table that name2ee prints shows that field&#x27;s value.',
        );
        expect(staticRootSos({ kind: 'static-field', name: 'Shop.Registry<Shop.Order>.All' })?.commands).toEqual([]);
    });

    it("says, under pe, that an exception's frame addresses are a byte before pe's", () => {
        setExpert(true);
        expect(body('E6')).toContain(
            '<code>pe 0x7f5000</code><p class="mute">Each frame&#x27;s address is a byte before the one the runtime recorded, which SOS&#x27;s pe prints, unless the runtime already moved it back',
        );
        const unthrown = {
            ...evidence('E6'),
            exception: { ...(evidence('E6') as Extract<Evidence, { kind: 'exception' }>).exception, frames: [], innerException: null },
        } as Evidence;
        expect(renderToStaticMarkup(<EvidenceBody evidence={unthrown} />)).not.toContain('a byte before');
    });

    it('shows the check IDs, with the expert view off, when their own setting is on', () => {
        setShowCheckIds(true);
        const markup = renderToStaticMarkup(<Report report={report} catalog={catalog} />);
        expect(markup).toContain('high confidence · <span class="mono">DM9001</span>');
        expect(markup).toContain('<li>Rule DM9005<span class="mute mono"> DM9005</span></li>');
        expect(markup).toContain('<b>Rule DM9003</b><span class="small mute mono"> DM9003</span>');
        expect(markup).not.toContain('The same in SOS');
        expect(markup).not.toContain('stored-json');
    });

    it('shows every frame, also those outside the program', () => {
        expect(body('E1')).toContain('<li class="fold small mute">2 frames outside your code</li>');
        setExpert(true);
        expect(body('E1')).not.toContain('class="fold');
        expect(body('E1')).toContain('Fold the frames outside your code');
    });
});
