/**
 * Puts text on the clipboard. The asynchronous clipboard needs a secure context and the user's gesture, which a
 * press gives; where the web view lacks it or refuses, a selected text area is copied the older way. False when
 * neither worked, so the page can say so instead of claiming a copy.
 */
export async function copyText(text: string): Promise<boolean> {
    try {
        // Typed as always there, though a web view outside a secure context has none.
        if (typeof navigator !== 'undefined' && (navigator.clipboard as Clipboard | undefined) !== undefined) {
            await navigator.clipboard.writeText(text);
            return true;
        }
    } catch {
        // Refused: try the older way.
    }

    if (typeof document === 'undefined') {
        return false;
    }

    const area = document.createElement('textarea');
    area.value = text;
    area.setAttribute('readonly', '');
    area.style.position = 'fixed';
    area.style.opacity = '0';
    document.body.append(area);
    const focused = document.activeElement;
    area.select();
    try {
        // eslint-disable-next-line @typescript-eslint/no-deprecated -- the one way left in a web view without the asynchronous clipboard
        return document.execCommand('copy');
    } catch {
        return false;
    } finally {
        area.remove();
        if (focused instanceof HTMLElement) {
            focused.focus();
        }
    }
}

/**
 * A path as one argument of a shell command: in double quotes for a Windows path, which cannot hold one and which
 * both cmd and PowerShell read that way, and in single quotes elsewhere, where nothing inside them is special.
 */
export function shellArgument(path: string): string {
    const windows = /^[A-Za-z]:[\\/]/.test(path) || path.startsWith('\\\\');
    if (windows) {
        return `"${path}"`;
    }

    return /^[\w@%+=:,./-]+$/.test(path) ? path : `'${path.replaceAll("'", `'\\''`)}'`;
}
