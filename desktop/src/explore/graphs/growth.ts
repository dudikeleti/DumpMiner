/** The size of one small chart of growth, and the room around its plot for the letters of the dumps and its labels. */
export const CHART = { width: 280, height: 112, left: 10, right: 100, top: 18, bottom: 22 } as const;

export interface GrowthPoint {
    /** The dump's position in the comparison, from 0. */
    readonly dump: number;
    readonly x: number;
    readonly y: number;
    readonly value: number;
}

/** A value of a type or owner in each compared dump, drawn from zero to the largest value, the dumps evenly apart. */
export interface GrowthPlot {
    readonly points: readonly GrowthPoint[];
    /** Where each dump sits across, also those not compared. */
    readonly xs: readonly number[];
    /** The value the top of the plot stands for. */
    readonly top: number;
    /** The line through the points, broken where a dump was not compared. */
    readonly path: string;
    readonly baseline: number;
}

/**
 * Plots the values of one row of a diff: zero at the bottom, so that growth is never exaggerated by a cut axis, and at
 * the top the largest value of the row, or `scale`, the largest of all the charts drawn beside it, so that their heights compare.
 */
export function growthPlot(values: readonly (number | null)[], scale?: number): GrowthPlot {
    const { width, height, left, right, top: above, bottom } = CHART;
    const plotWidth = width - left - right;
    const plotHeight = height - above - bottom;
    const largest = Math.max(0, scale ?? 0, ...values.map((v) => v ?? 0));
    const top = largest > 0 ? largest : 1;
    const xs = values.map((_, i) => left + (values.length > 1 ? (i / (values.length - 1)) * plotWidth : plotWidth / 2));
    const points = values.flatMap((value, dump) =>
        value === null ? [] : [{ dump, x: xs[dump] ?? left, y: above + plotHeight - (value / top) * plotHeight, value }],
    );
    let path = '';
    let previous = -2;
    for (const point of points) {
        path += `${point.dump === previous + 1 ? 'L' : 'M'}${point.x.toFixed(1)},${point.y.toFixed(1)} `;
        previous = point.dump;
    }

    return { points, xs, top, path: path.trim(), baseline: above + plotHeight };
}
