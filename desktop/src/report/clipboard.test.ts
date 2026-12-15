import { describe, expect, it } from 'vitest';
import { shellArgument } from './clipboard';

describe('shellArgument', () => {
    it('leaves a plain Windows path as it is, and quotes any other in double quotes, which cmd and PowerShell both read as one argument', () => {
        expect(shellArgument('C:\\dumps\\app.dmp')).toBe('C:\\dumps\\app.dmp');
        expect(shellArgument('D:\\a\\_temp\\corpus\\deadlock.net11.0\\dump.dmp')).toBe('D:\\a\\_temp\\corpus\\deadlock.net11.0\\dump.dmp');
        expect(shellArgument('\\\\server\\share\\app.dmp')).toBe('\\\\server\\share\\app.dmp');
        expect(shellArgument('C:\\dumps\\my app.dmp')).toBe('"C:\\dumps\\my app.dmp"');
        // Special to cmd (&, %) or to PowerShell (&, $, @, comma, parentheses, braces, semicolon, backtick).
        for (const path of ['C:\\R&D\\app.dmp', 'C:\\dumps\\%TEMP%.dmp', 'C:\\$dumps\\app.dmp', 'C:\\dumps\\a,b.dmp', 'C:\\dumps (old)\\app.dmp']) {
            expect(shellArgument(path), path).toBe(`"${path}"`);
        }
    });

    it('leaves a plain path as it is, and quotes any other in single quotes, a quote in it closed and escaped', () => {
        expect(shellArgument('/dumps/shop.dmp')).toBe('/dumps/shop.dmp');
        expect(shellArgument('/dumps/my app.dmp')).toBe("'/dumps/my app.dmp'");
        expect(shellArgument("/dumps/it's $HOME.dmp")).toBe("'/dumps/it'\\''s $HOME.dmp'");
    });
});
