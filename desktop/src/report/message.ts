import type { Finding } from '../host/protocol';

export type MessageArgument = Finding['message']['arguments'][number];

/** A run of a finding's sentence: literal text, or an argument that may open its evidence. */
export type Segment = { readonly text: string; readonly argument?: undefined } | { readonly text: string; readonly argument: MessageArgument };

type Part = string | { readonly index: number };

/** Splits a template such as `{0} waits for {1}.` into literal text and argument places; `{{` and `}}` are braces. */
export function templateParts(template: string): Part[] {
    const parts: Part[] = [];
    for (const match of template.matchAll(/\{\{|\}\}|\{(\d+)\}|[^{}]+|[{}]/g)) {
        const [token, index] = match;
        if (index !== undefined) {
            parts.push({ index: Number(index) });
            continue;
        }

        const literal = token === '{{' ? '{' : token === '}}' ? '}' : token;
        const last = parts.at(-1);
        if (typeof last === 'string') {
            parts[parts.length - 1] = last + literal;
        } else {
            parts.push(literal);
        }
    }

    return parts;
}

const escapeRegExp = (text: string): string => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/** The sentence cut at its arguments by one template, or null when the sentence was not made from it. */
function matchTemplate(template: string, message: Finding['message']): Segment[] | null {
    const parts = templateParts(template);
    const pattern = new RegExp(`^${parts.map((part) => (typeof part === 'string' ? escapeRegExp(part) : '([\\s\\S]+?)')).join('')}$`);
    const match = pattern.exec(message.text);
    if (match === null) {
        return null;
    }

    const segments: Segment[] = [];
    let group = 1;
    for (const part of parts) {
        if (typeof part === 'string') {
            segments.push({ text: part });
            continue;
        }

        const text = match[group++] ?? '';
        const argument = message.arguments[part.index];
        if (argument?.text !== text) {
            return null;
        }

        segments.push({ text, argument });
    }

    return segments;
}

/**
 * A finding's sentence cut into literal text and its arguments, so that each argument can open the evidence it cites.
 * The finding's template places every argument exactly; should the text not match it, each argument's text is
 * searched for in order.
 */
export function messageSegments(finding: Finding): Segment[] {
    const { message } = finding;
    const exact = matchTemplate(message.template, message);
    if (exact !== null) {
        return exact;
    }

    const segments: Segment[] = [];
    let at = 0;
    for (const argument of message.arguments) {
        const found = argument.text === '' ? -1 : message.text.indexOf(argument.text, at);
        if (found < 0) {
            continue;
        }

        if (found > at) {
            segments.push({ text: message.text.slice(at, found) });
        }

        segments.push({ text: argument.text, argument });
        at = found + argument.text.length;
    }

    if (at < message.text.length) {
        segments.push({ text: message.text.slice(at) });
    }

    return segments;
}
