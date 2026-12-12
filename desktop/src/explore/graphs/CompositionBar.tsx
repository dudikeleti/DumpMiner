import type { MemoryReport } from '../../host/protocol';
import { categoryLabel } from '../../memory/categories';
import { bytes, share } from '../../report/format';
import { compositionBlocks } from './composition';
import './graphs.css';

const NAME: Readonly<Record<string, string>> = { other: 'Parts this version does not know', unmeasured: 'Not measured' };
const nameOf = (key: string): string => NAME[key] ?? categoryLabel(key);

/** The process's memory as one bar split into its parts, each as wide as its share, with its share printed where it fits. */
export function CompositionBar({ report }: { report: MemoryReport }) {
    const { blocks, whole } = compositionBlocks(report);
    if (blocks.length === 0) {
        return null;
    }

    const said = blocks.map((b) => `${nameOf(b.key)}, ${bytes(b.bytes)} (${share(b.bytes, whole)})`).join('; ');
    return (
        <figure className="composition" data-graph="composition">
            <div className="segments" role="img" aria-label={`The parts of the memory: ${said}.`}>
                {blocks.map((block) => (
                    <span
                        key={block.key}
                        className={`segment ${block.slot === null ? `part-${block.key}` : `slot-${String(block.slot)}`}`}
                        data-category={block.key}
                        data-bytes={block.bytes}
                        title={`${nameOf(block.key)}: ${bytes(block.bytes)} (${share(block.bytes, whole)})`}
                        style={{ flexGrow: block.share }}
                    >
                        <span className="segment-share">{share(block.bytes, whole)}</span>
                    </span>
                ))}
            </div>
            <ul className="plain keys" aria-hidden="true">
                {blocks.map((block) => (
                    <li key={block.key}>
                        <span className={`swatch ${block.slot === null ? `part-${block.key}` : `slot-${String(block.slot)}`}`} />
                        {nameOf(block.key)}
                    </li>
                ))}
            </ul>
        </figure>
    );
}
