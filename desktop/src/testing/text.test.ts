import { describe, expect, it } from 'vitest';
import { textOf, wordsOf } from './text';

describe('textOf', () => {
    it('reads the text between the tags, attributes and all, as one string', () => {
        expect(textOf('<p class="a" title="x &gt; y">Thread <b>4</b> waits</p>')).toBe('Thread 4 waits');
    });

    it('decodes each character reference once, so text the program wrote as markup stays text', () => {
        expect(textOf('<td>&lt;img src=x onerror=alert(1)&gt;</td>')).toBe('<img src=x onerror=alert(1)>');
        expect(textOf('&amp;lt; &quot;a&quot; &#x27;b&#x27; &#39;c&#39; &#x1F600;')).toBe("&lt; \"a\" 'b' 'c' 😀");
    });
});

describe('wordsOf', () => {
    it('keeps the text of adjacent cells apart, with white space as one space', () => {
        expect(wordsOf('<tr><td>Owner</td><td>4</td></tr>\n<tr><td>Count</td><td>1</td></tr>')).toBe(' Owner 4 Count 1 ');
    });

    it('reads a break point inside a word as no space', () => {
        expect(wordsOf('<td>System.<wbr/>Threading</td>')).toBe(' System.Threading ');
    });
});
