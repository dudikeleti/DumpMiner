import { describe, expect, it } from 'vitest';
import { shellArgument } from './clipboard';

describe('shellArgument', () => {
    it('quotes a Windows path in double quotes, which cmd and PowerShell both read as one argument', () => {
        expect(shellArgument('C:\\dumps\\my app.dmp')).toBe('"C:\\dumps\\my app.dmp"');
        expect(shellArgument('C:\\dumps\\app.dmp')).toBe('"C:\\dumps\\app.dmp"');
        expect(shellArgument('\\\\server\\share\\app.dmp')).toBe('"\\\\server\\share\\app.dmp"');
    });

    it('leaves a plain path as it is, and quotes any other in single quotes, a quote in it closed and escaped', () => {
        expect(shellArgument('/dumps/shop.dmp')).toBe('/dumps/shop.dmp');
        expect(shellArgument('/dumps/my app.dmp')).toBe("'/dumps/my app.dmp'");
        expect(shellArgument("/dumps/it's $HOME.dmp")).toBe("'/dumps/it'\\''s $HOME.dmp'");
    });
});
