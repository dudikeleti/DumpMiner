/** A color in OKLCH: lightness from 0 to 1, chroma, and hue in degrees. */
export type Oklch = readonly [number, number, number];

/** Linear sRGB, each channel from 0 to 1 when the color is inside sRGB. */
function linear([l, c, h]: Oklch): [number, number, number] {
    const a = c * Math.cos((h * Math.PI) / 180);
    const b = c * Math.sin((h * Math.PI) / 180);
    const long = (l + 0.3963377774 * a + 0.2158037573 * b) ** 3;
    const medium = (l - 0.1055613458 * a - 0.0638541728 * b) ** 3;
    const short = (l - 0.0894841775 * a - 1.291485548 * b) ** 3;
    return [
        4.0767416621 * long - 3.3077115913 * medium + 0.2309699292 * short,
        -1.2684380046 * long + 2.6097574011 * medium - 0.3413193965 * short,
        -0.0041960863 * long - 0.7034186147 * medium + 1.707614701 * short,
    ];
}

const clamp = (value: number): number => Math.min(1, Math.max(0, value));

/** Whether sRGB holds the color, to the rounding of its channels. */
export const inSrgb = (color: Oklch): boolean => linear(color).every((channel) => channel > -1e-4 && channel < 1 + 1e-4);

/** The color's red, green and blue, from 0 to 255. */
export const srgbBytes = (color: Oklch): [number, number, number] => {
    const [r, g, b] = linear(color).map((channel) => {
        const v = clamp(channel);
        return Math.round(255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * v ** (1 / 2.4) - 0.055));
    });
    return [r ?? 0, g ?? 0, b ?? 0];
};

/** The color `color-mix(in oklab, one share%, other)` gives, with share from 0 to 1, back in OKLCH. */
export function mix(one: Oklch, other: Oklch, share: number): Oklch {
    const lab = ([l, c, h]: Oklch) => [l, c * Math.cos((h * Math.PI) / 180), c * Math.sin((h * Math.PI) / 180)] as const;
    const [[l1, a1, b1], [l2, a2, b2]] = [lab(one), lab(other)];
    const [l, a, b] = [l1 * share + l2 * (1 - share), a1 * share + a2 * (1 - share), b1 * share + b2 * (1 - share)];
    return [l, Math.hypot(a, b), ((Math.atan2(b, a) * 180) / Math.PI + 360) % 360];
}

/** How far apart two colors are: their distance in OKLab, in hundredths. */
export function distance(one: Oklch, other: Oklch): number {
    const lab = ([l, c, h]: Oklch) => [l, c * Math.cos((h * Math.PI) / 180), c * Math.sin((h * Math.PI) / 180)] as const;
    const [[l1, a1, b1], [l2, a2, b2]] = [lab(one), lab(other)];
    return 100 * Math.hypot(l1 - l2, a1 - a2, b1 - b2);
}

/** The color-vision deficiencies a chart must still be read with, as Machado, Oliveira and Fernandes (2009) simulate them at full severity, in linear sRGB. */
export const DEFICIENCIES = {
    protanopia: [
        [0.152286, 1.052583, -0.204868],
        [0.114503, 0.786281, 0.099216],
        [-0.003882, -0.048116, 1.051998],
    ],
    deuteranopia: [
        [0.367322, 0.860646, -0.227968],
        [0.280085, 0.672501, 0.047413],
        [-0.01182, 0.04294, 0.968881],
    ],
    tritanopia: [
        [1.255528, -0.076749, -0.178779],
        [-0.078411, 0.930809, 0.147602],
        [0.004733, 0.691367, 0.3039],
    ],
} as const;

/** The color as someone with the deficiency sees it, back in OKLCH. */
export function seenWith(color: Oklch, deficiency: keyof typeof DEFICIENCIES): Oklch {
    const rgb = linear(color).map(clamp);
    const [r = 0, g = 0, b = 0] = DEFICIENCIES[deficiency].map((row) => clamp(row[0] * (rgb[0] ?? 0) + row[1] * (rgb[1] ?? 0) + row[2] * (rgb[2] ?? 0)));
    const root = (value: number) => Math.cbrt(value);
    const long = root(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
    const medium = root(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
    const short = root(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
    const l = 0.2104542553 * long + 0.793617785 * medium - 0.0040720468 * short;
    const a = 1.9779984951 * long - 2.428592205 * medium + 0.4505937099 * short;
    const bb = 0.0259040371 * long + 0.7827717662 * medium - 0.808675766 * short;
    return [l, Math.hypot(a, bb), ((Math.atan2(bb, a) * 180) / Math.PI + 360) % 360];
}

/** The contrast ratio of two colors, as WCAG defines it. */
export function contrast(one: Oklch, other: Oklch): number {
    const luminance = (color: Oklch) => {
        const [r = 0, g = 0, b = 0] = linear(color).map(clamp);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    };
    const [x, y] = [luminance(one), luminance(other)];
    return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05);
}
