import { useSyncExternalStore } from 'react';
import { srgbBytes } from './color';

/** The themes, each set by a stylesheet in this folder on `<html data-theme>`; Folio is also the page's look without one. */
export const THEMES = ['folio', 'graphite', 'darkroom', 'petrol'] as const;
export type Theme = (typeof THEMES)[number];

/** The setting: a theme, or the system's light or dark, which Folio and Graphite follow. */
export type ThemeChoice = 'system' | Theme;
export const THEME_CHOICES: readonly ThemeChoice[] = ['system', ...THEMES];

/** Where the choice is kept. index.html and key.html read it too, before the first paint, and must agree with `themeFor`. */
export const THEME_KEY = 'dumpminer.theme';

const NAMES: Record<Theme, string> = { folio: 'Folio', graphite: 'Graphite', darkroom: 'Darkroom', petrol: 'Petrol' };
const SCHEMES: Record<Theme, 'light' | 'dark'> = { folio: 'light', graphite: 'dark', darkroom: 'dark', petrol: 'dark' };

const agent = globalThis.navigator.userAgent;
const SYSTEM = agent.includes('Windows') ? 'Windows' : agent.includes('Mac') ? 'macOS' : null;

/** A choice's name, as the settings and the palette list it. */
export const choiceName = (choice: ThemeChoice): string => (choice !== 'system' ? NAMES[choice] : SYSTEM === null ? 'Follow the system' : `Follow ${SYSTEM}`);

/** What following the system means. */
export const FOLLOW_DESCRIPTION = `Folio while ${SYSTEM ?? 'the system'} is light, Graphite while it is dark.`;

/** A stored value as a choice: anything else follows the system. */
export const parseThemeChoice = (value: string | null): ThemeChoice => THEMES.find((theme) => theme === value) ?? 'system';

/** The theme the page shows for a choice, while the system is dark or light. */
export const themeFor = (choice: ThemeChoice, systemDark: boolean): Theme => (choice !== 'system' ? choice : systemDark ? 'graphite' : 'folio');

/** What the shell gives each window, so that its title bar and what it shows before the page paints match the page. */
export interface WindowLook {
    /** The title bar's; null follows the system, as the page does then. */
    readonly theme: 'light' | 'dark' | null;
    /** The page's background, red, green and blue. */
    readonly background: readonly [number, number, number];
}

/**
 * The look for a choice and the background the page computed, which a theme's OKLCH computes to unchanged; null when the
 * background is not an opaque color.
 */
export function windowLook(choice: ThemeChoice, background: string): WindowLook | null {
    const rgb = /^rgba?\((\d+),\s*(\d+),\s*(\d+)(?:,\s*1)?\)$/.exec(background);
    const oklch = /^oklch\(([\d.]+)(%?) ([\d.]+) ([\d.]+)(?: \/ 1)?\)$/.exec(background);
    const bytes =
        rgb !== null
            ? ([Number(rgb[1]), Number(rgb[2]), Number(rgb[3])] as const)
            : oklch !== null
              ? srgbBytes([Number(oklch[1]) / (oklch[2] === '%' ? 100 : 1), Number(oklch[3]), Number(oklch[4])])
              : null;
    return bytes === null ? null : { theme: choice === 'system' ? null : SCHEMES[choice], background: bytes };
}

function stored(): ThemeChoice {
    // Storage can be missing or refuse access (tests, a locked-down web view): the page then follows the system.
    try {
        return parseThemeChoice(globalThis.localStorage.getItem(THEME_KEY));
    } catch {
        return 'system';
    }
}

let choice = stored();
const listeners = new Set<() => void>();
let show: () => void = () => undefined;

function changed(): void {
    show();
    for (const listener of listeners) {
        listener();
    }
}

/** Chooses the theme, for every window of the app and the next start. */
export function setThemeChoice(next: ThemeChoice): void {
    choice = next;
    try {
        globalThis.localStorage.setItem(THEME_KEY, next);
    } catch {
        // Kept for this window only.
    }

    changed();
}

const subscribe = (listener: () => void): (() => void) => {
    listeners.add(listener);
    return () => {
        listeners.delete(listener);
    };
};

/** The theme chosen. */
export const useThemeChoice = (): ThemeChoice =>
    useSyncExternalStore(
        subscribe,
        () => choice,
        () => choice,
    );

/**
 * Keeps `<html data-theme>` on the theme chosen, as the system turns light or dark and as another window of the app
 * changes the choice. `shell`, in the main window, gives the shell the look of every window.
 */
export function showTheme(shell?: (look: WindowLook) => void): void {
    const root = globalThis.document.documentElement;
    const system = globalThis.matchMedia('(prefers-color-scheme: dark)');
    show = () => {
        root.dataset.theme = themeFor(choice, system.matches);
        const look = shell === undefined ? null : windowLook(choice, globalThis.getComputedStyle(root).backgroundColor);
        if (look !== null) {
            shell?.(look);
        }
    };
    system.addEventListener('change', show);
    // Another window's change; null when all of storage was cleared.
    globalThis.addEventListener('storage', (event) => {
        if (event.key === THEME_KEY || event.key === null) {
            choice = stored();
            changed();
        }
    });
    show();
}
