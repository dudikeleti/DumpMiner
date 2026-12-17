import type { ReactNode } from 'react';
import { bytes, count } from '../../report/format';
import { useExpert } from '../../app/expert';
import { CHART, growthPlot } from './growth';
import { Segmented } from './ViewSwitch';
import './graphs.css';

export type Measure = 'bytes' | 'objects';

/** A row of a diff, a type or an owner, with its bytes and count in each compared dump. */
export interface GrowthRow {
    readonly bytes: readonly (number | null)[];
    readonly counts: readonly (number | null)[];
}

const letter = (index: number): string => String.fromCharCode(65 + index);

/** Which value the charts draw: the bytes or the number of objects, never both on one chart, since their scales differ. */
export function MeasureSwitch({ measure, onChange }: { measure: Measure; onChange: (measure: Measure) => void }) {
    return (
        <Segmented
            label="Draw"
            value={measure}
            options={[
                ['objects', 'Objects'],
                ['bytes', 'Bytes'],
            ]}
            onChange={onChange}
        />
    );
}

/**
 * One small chart per row over the dumps in the order compared, all from zero to the largest value of any of them, so that
 * a line's height compares across the charts; each says its value in every dump and the change in both measures.
 */
export function GrowthCharts<T extends GrowthRow>({
    label,
    rows,
    keyOf,
    measure,
    name: Name,
}: {
    label: string;
    rows: readonly T[];
    keyOf: (row: T) => string;
    measure: Measure;
    name: (props: { row: T }) => ReactNode;
}) {
    const valuesOf = (row: GrowthRow) => (measure === 'bytes' ? row.bytes : row.counts);
    const scale = Math.max(0, ...rows.flatMap((row) => valuesOf(row).map((v) => v ?? 0)));
    return (
        <ul className="plain growth-charts" aria-label={label}>
            {rows.map((row) => (
                <li key={keyOf(row)}>
                    <GrowthChart row={row} id={keyOf(row)} measure={measure} scale={scale} name={<Name row={row} />} />
                </li>
            ))}
        </ul>
    );
}

function GrowthChart({ row, id, measure, scale, name }: { row: GrowthRow; id: string; measure: Measure; scale: number; name: ReactNode }) {
    const [values, others] = measure === 'bytes' ? [row.bytes, row.counts] : [row.counts, row.bytes];
    const expert = useExpert();
    // Expert view gives exact bytes, as the tables beside the charts do; the plot's own axis labels stay short.
    const sayBytes = expert ? (value: number): string => `${count(value)} bytes` : bytes;
    const sayCount = (value: number): string => `${count(value)} ${value === 1 ? 'object' : 'objects'}`;
    const [say, sayOther] = measure === 'bytes' ? [sayBytes, sayCount] : [sayCount, sayBytes];
    const axis = measure === 'bytes' ? bytes : say;
    const shared = growthPlot(values, scale);
    const [first, last] = [shared.points.at(0), shared.points.at(-1)];
    const change = first === undefined || last === undefined || first === last ? null : last.value - first.value;
    // The other measure over the same dumps, so that a chart of bytes still says how many objects came, and the reverse.
    const [otherFirst, otherLast] = [others[first?.dump ?? -1], others[last?.dump ?? -1]];
    const otherChange = change === null || otherFirst == null || otherLast == null ? null : otherLast - otherFirst;
    const signedSay = (value: number, format: (abs: number) => string): string => `${value < 0 ? '−' : '+'}${format(Math.abs(value))}`;
    const said = values.map((value, i) => `${letter(i)} ${value === null ? 'not compared' : say(value)}`).join(', ');
    // Bytes carry their own unit each; a count says "objects" once.
    const shown =
        measure === 'bytes' && !expert
            ? values.map((value, i) => `${letter(i)} ${value === null ? 'not compared' : bytes(value)}`).join(' · ')
            : `${values.map((value, i) => `${letter(i)} ${value === null ? 'not compared' : count(value)}`).join(' · ')} ${measure === 'bytes' ? 'bytes' : 'objects'}`;
    // A line that rises a few pixels on the shared scale reads as flat, though the row grew: it is drawn to its own scale
    // instead, which its chart says in words and on the plot, so that its height is not compared with the others'.
    const own = change !== null && change > 0 && first !== undefined && last !== undefined && first.y - last.y < 6;
    const plot = own ? growthPlot(values) : shared;
    const end = plot.points.at(-1);
    return (
        <figure
            className={own ? 'growth-chart own-scale' : 'growth-chart'}
            data-row={id}
            data-values={values.map((v) => (v === null ? '' : String(v))).join(',')}
        >
            <figcaption>
                <div>{name}</div>
                <span className="numbers small">
                    <span className="values">{shown}</span>
                    {change !== null && (
                        <span className="change">
                            <b>{signedSay(change, say)}</b>
                            {otherChange !== null && otherChange !== 0 && `, ${signedSay(otherChange, sayOther)}`}
                        </span>
                    )}
                    {own && (
                        <span className="mute">
                            {/* The scale in the form the plot's own label gives it. */}
                            Drawn to its own scale, 0 to {axis(plot.top)}: on the scale the other charts share, its rise would look flat.
                            {measure === 'bytes' && " A type's bytes are its objects' own size: the arrays and strings they hold count under their own types."}
                        </span>
                    )}
                </span>
            </figcaption>
            <svg
                width={CHART.width}
                height={CHART.height}
                viewBox={`0 0 ${String(CHART.width)} ${String(CHART.height)}`}
                role="img"
                aria-label={own ? `${said}; drawn to its own scale` : said}
            >
                <line className="grid" x1={CHART.left} x2={CHART.width - CHART.right} y1={CHART.top} y2={CHART.top} />
                {/* The top of the plot needs its own label only when the last point, which is labelled, is not the largest,
                    or when the chart has a scale of its own. */}
                {own ? (
                    <text className="axis own" x={CHART.left} y={CHART.top - 5}>
                        {`own scale: ${axis(plot.top)} at the top`}
                    </text>
                ) : (
                    end?.value !== plot.top && (
                        <text className="axis" x={CHART.left} y={CHART.top - 5}>
                            {axis(plot.top)}
                        </text>
                    )
                )}
                <line className="baseline" x1={CHART.left} x2={CHART.width - CHART.right} y1={plot.baseline} y2={plot.baseline} />
                <path className="growth-line" d={plot.path} />
                {plot.points.map((point) => (
                    <circle key={point.dump} className="growth-dot" cx={point.x} cy={point.y} r={4}>
                        <title>{`${letter(point.dump)}: ${say(point.value)}`}</title>
                    </circle>
                ))}
                {plot.xs.map((x, i) => (
                    <text key={i} className="axis" x={x} y={CHART.height - 6} textAnchor="middle">
                        {letter(i)}
                        {values[i] === null ? ' –' : ''}
                    </text>
                ))}
                {end !== undefined && (
                    <text className="end" x={end.x + 8} y={end.y + 4}>
                        {axis(end.value)}
                    </text>
                )}
            </svg>
        </figure>
    );
}
