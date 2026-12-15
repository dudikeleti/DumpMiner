import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { Breakable, breakPoints } from './Breakable';

describe('breakPoints', () => {
    it('breaks a .NET name after each dot, the plus of a nested type and the comma of type arguments', () => {
        expect(breakPoints('System.Collections.Generic.Dictionary<System.Int64,Shop.Entry>+Entry[]')).toEqual([
            'System.',
            'Collections.',
            'Generic.',
            'Dictionary<System.',
            'Int64,',
            'Shop.',
            'Entry>+',
            'Entry[]',
        ]);
    });

    it('breaks an IL operand after its assembly, its dots, the "::" before the member and the parenthesis of the signature', () => {
        expect(breakPoints('void [System.Threading]System.Threading.Monitor::Enter(object, bool&)')).toEqual([
            'void [System.',
            'Threading]',
            'System.',
            'Threading.',
            'Monitor::',
            'Enter(',
            'object, bool&)',
        ]);
        expect(breakPoints('instance void Barrier::SignalAndWait()')).toEqual(['instance void Barrier::', 'SignalAndWait()']);
    });

    it('breaks a path after each separator, and a sentence nowhere a space does not already', () => {
        expect(breakPoints('C:\\Program Files\\dotnet\\System.Runtime.dll')).toEqual(['C:\\', 'Program Files\\', 'dotnet\\', 'System.', 'Runtime.', 'dll']);
        expect(breakPoints('/usr/share/dotnet/')).toEqual(['/', 'usr/', 'share/', 'dotnet/']);
        expect(breakPoints('The module references it. Read here.')).toEqual(['The module references it. Read here.']);
        expect(breakPoints('Close')).toEqual(['Close']);
    });
});

describe('Breakable', () => {
    it('marks each break point and keeps whole a word the browser would break at its hyphen', () => {
        expect(renderToStaticMarkup(<Breakable text="lea rdi,[rbp-0x28]" />)).toBe('lea rdi,<wbr/><span class="nowrap">[rbp-0x28]</span>');
        expect(renderToStaticMarkup(<Breakable text="mov rax, qword ptr [rbp-0x38]" />)).toBe('mov rax, qword ptr <span class="nowrap">[rbp-0x38]</span>');
        expect(renderToStaticMarkup(<Breakable text="System.String" />)).toBe('System.<wbr/>String');
    });
});
