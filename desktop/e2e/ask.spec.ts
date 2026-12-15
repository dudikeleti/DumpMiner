import { createServer, type Server } from 'node:http';
import type { AddressInfo } from 'node:net';
import { dirname } from 'node:path';
import { expect, type Page } from '@playwright/test';
import { analyze, corpus, corpusDump, expectAccessible, expectHost, expectNoOverflow, test, WIDTHS } from './support';

interface ModelRequest {
    messages: { role: string; content: string }[];
    response_format?: { json_schema?: { name?: string } };
}

/**
 * An OpenAI-compatible model played by the test: it answers each request by what the request asks for, a step of the
 * investigation or its answer, and records what it got.
 */
async function startModel(answer: (kind: string, request: ModelRequest, index: number) => object) {
    const requests: ModelRequest[] = [];
    const hang = { on: false };
    const server: Server = createServer((request, response) => {
        if (request.method === 'GET' && request.url === '/v1/models') {
            response.writeHead(200, { 'content-type': 'application/json' });
            response.end(JSON.stringify({ object: 'list', data: [{ id: 'test-model', object: 'model', created: 1, owned_by: 'test' }] }));
            return;
        }

        let body = '';
        request.on('data', (chunk: Buffer) => (body += chunk.toString('utf8')));
        request.on('end', () => {
            const parsed = JSON.parse(body) as ModelRequest;
            requests.push(parsed);
            if (hang.on) {
                return;
            }

            const content = JSON.stringify(answer(parsed.response_format?.json_schema?.name ?? '', parsed, requests.length - 1));
            response.writeHead(200, { 'content-type': 'application/json' });
            response.end(
                JSON.stringify({
                    id: 'chatcmpl-1',
                    object: 'chat.completion',
                    created: 1,
                    model: 'test-model',
                    choices: [{ index: 0, message: { role: 'assistant', content }, finish_reason: 'stop' }],
                    usage: { prompt_tokens: 100, completion_tokens: 20, total_tokens: 120 },
                }),
            );
        });
    });
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    const url = `http://127.0.0.1:${String((server.address() as AddressInfo).port)}/v1`;
    return {
        url,
        requests,
        hang,
        close: () => {
            server.closeAllConnections();
            server.close();
        },
    };
}

const panel = (page: Page) => page.getByRole('complementary', { name: 'Ask AI' });

// Before each test, not once per file: a beforeAll hook would keep the file's tests in one shard when CI splits them.
test.beforeEach(expectHost);

test.describe('Ask AI', () => {
    test.skip(!corpus, 'Set DUMPMINER_CORPUS to a generated corpus to run these tests.');

    test('deadlock.net11.0: the model reads the dump with the tools, its answer links what it names, and a follow-up asks about the view on screen', async ({
        page,
    }) => {
        // The model reads finding F1 once, then answers; it names both threads of the deadlock and one the results do not hold.
        let steps = 0;
        const model = await startModel((kind) => {
            if (kind === 'dumpminer_investigation_step') {
                steps++;
                return steps === 1
                    ? { hypotheses: [], next: { tool: 'get_finding', arguments: { findingId: 'F1', maxFrames: null }, reason: 'To read the locks behind F1.' } }
                    : { hypotheses: [], next: null };
            }

            return {
                answer: { text: 'Thread 4 and thread 5 wait for each other, so neither can go on.', citations: ['O1', 'O2'], cannotTell: false },
                statements: [
                    { kind: 'suggestion', text: 'Take the locks in one order everywhere.', citations: ['O2'] },
                    { kind: 'fact', text: 'Thread 999 holds a third lock.', citations: ['O2'] },
                ],
                nextCapture: [],
                // The second names a thread no result shows, so DumpMiner drops it.
                nextQuestions: [
                    { question: 'Which lock does thread 4 wait for?', about: { kind: 'thread', value: '4' } },
                    { question: 'What does thread 999 hold?', about: null },
                ],
            };
        });
        try {
            await page.addInitScript((url) => {
                localStorage.setItem('dumpminer.ai', JSON.stringify({ on: true, place: 'local', model: 'test-model', endpoint: url }));
            }, model.url);
            const dump = corpusDump('deadlock.net11.0');
            await analyze(page, dump);

            await page.getByRole('button', { name: 'Ask AI' }).click();
            const ask = panel(page);
            await expect(ask.getByRole('heading', { name: 'Ask AI' })).toBeFocused();
            await expect(ask).toContainText('Your next question is about the whole dump.');
            await expect(ask).toContainText(`Asks test-model, on the server at ${model.url}. Nothing leaves this machine.`);
            await expectAccessible(page);
            for (const width of WIDTHS) {
                await page.setViewportSize({ width, height: 900 });
                await expectNoOverflow(page, `Ask AI open at ${String(width)} px`);
            }
            await page.setViewportSize({ width: 1280, height: 900 });

            await ask.getByRole('button', { name: 'What is wrong with this process?' }).click();
            const first = ask.getByRole('article', { name: '“What is wrong with this process?”' });
            await expect(first.getByRole('region', { name: 'Answer' })).toContainText('Thread 4 and thread 5 wait for each other, so neither can go on.');
            // A model on this machine reads everything the tools show; the first request holds the question and the analysis.
            expect(model.requests[0]?.messages.map((m) => m.content).join('\n')).toContain('What is wrong with this process?');
            expect(model.requests).toHaveLength(3);
            // DumpMiner's opening calls, then the one the model chose.
            await first.getByRole('button', { name: /^What the model read: \d+ results$/ }).click();
            await expect(first.getByRole('list', { name: 'What the model read' })).toContainText('Read the analysis');
            await expect(first.getByRole('list', { name: 'What the model read' })).toContainText('Read finding F1');
            await expect(first.getByRole('list', { name: 'What the model read' })).toContainText('To read the locks behind F1.');
            await expect(first).toContainText('Take the locks in one order everywhere.');
            await first.getByRole('button', { name: '1 statement rejected by the evidence check' }).click();
            await expect(first).toContainText('Thread 999 holds a third lock.');
            await expect(first).toContainText('Rejected:');
            await expectAccessible(page);

            await first.getByRole('button', { name: 'What was sent' }).click();
            const sent = page.getByRole('dialog', { name: 'What was sent' });
            await expect(sent).toContainText('3 requests to test-model');
            await expect(sent).not.toContainText(dirname(dump));
            expect(await sent.locator('pre.sent').count()).toBeGreaterThan(2);
            await page.keyboard.press('Escape');
            await expect(sent).toBeHidden();

            // What the answer names goes to its view; the panel stays, and asks about what is on screen.
            await expect(first.getByRole('link', { name: '4', exact: true })).toBeVisible();
            await first.getByRole('link', { name: '5', exact: true }).click();
            await expect(page.getByRole('tab', { selected: true })).toHaveText('Threads');
            await expect(ask.getByRole('radio', { name: 'thread 5' })).toBeChecked();
            await expect(ask).toContainText('Follows the conversation above: the model remembers it.');
            await expect(ask.getByRole('button', { name: 'What is this thread doing?' })).toBeVisible();

            steps = 1;
            await ask.getByLabel('Or your own question').fill('Is this thread waiting, and for what?');
            await page.keyboard.press('Enter');
            const second = ask.getByRole('article', { name: '“Is this thread waiting, and for what?”' });
            await expect(second.getByRole('region', { name: 'Answer' })).toBeVisible();
            await expect(second).toContainText('About thread 5');
            // The follow-up's statements cite results of the first question by what they read.
            await expect(second).toContainText('rests on O1, read the analysis');
            // The follow-up goes after everything the conversation sent, with the thread it is about.
            const followUp = model.requests[3]?.messages.map((m) => m.content) ?? [];
            expect(followUp.slice(0, model.requests[2]?.messages.length)).toEqual(model.requests[2]?.messages.map((m) => m.content));
            expect(followUp.join('\n')).toContain('Is this thread waiting, and for what?');
            await expect(first).toBeVisible();

            // The latest answer leads on: a place it names becomes what the next question is about.
            await expect(first.getByRole('region', { name: 'Keep investigating' })).toHaveCount(0);
            await second.getByRole('region', { name: 'Keep investigating' }).getByRole('button', { name: 'thread 4', exact: true }).click();
            await expect(ask.getByRole('radio', { name: 'thread 4, from the answer' })).toBeChecked();
            await expect(ask.getByLabel('Or your own question')).toBeFocused();
            await expect(ask.getByRole('button', { name: 'What is this thread doing?' })).toBeVisible();

            // Why a statement holds: a follow-up that quotes it, after everything the conversation sent.
            await second.getByRole('button', { name: 'Why? Take the locks in one order everywhere.' }).click();
            const why = ask.getByRole('article', { name: /^“Why do you say “Take the locks in one order everywhere\.”\?/ });
            await expect(why.getByRole('region', { name: 'Answer' })).toBeVisible();
            const asked = model.requests.at(-1)?.messages.map((m) => m.content) ?? [];
            expect(asked.join('\n')).toContain('Why do you say “Take the locks in one order everywhere.”? Show which results support it');
            expect(asked.slice(0, model.requests[3]?.messages.length)).toEqual(model.requests[3]?.messages.map((m) => m.content));
            await expect(second.getByRole('button', { name: /^Why\?/ })).toHaveCount(0);
            await expect(why.getByRole('button', { name: /^Why\?/ })).toHaveCount(2);
            await expectAccessible(page);

            // A question the model suggests asking next is asked at once, about the place it names.
            const suggested = why.getByRole('region', { name: 'Keep investigating' });
            await expect(suggested).toContainText('Which lock does thread 4 wait for? About thread 4.');
            await expect(suggested).not.toContainText('thread 999');
            await suggested.getByRole('button', { name: 'Which lock does thread 4 wait for?' }).click();
            const next = ask.getByRole('article', { name: '“Which lock does thread 4 wait for?”' });
            await expect(next.getByRole('region', { name: 'Answer' })).toBeVisible();
            await expect(next).toContainText('About thread 4');
            const nextAsked = model.requests.at(-1)?.messages.map((m) => m.content) ?? [];
            expect(nextAsked.join('\n')).toContain('Which lock does thread 4 wait for?');
            expect(nextAsked.slice(0, asked.length)).toEqual(asked);

            // Waiting for a slow model can be stopped; the next question starts a new conversation.
            model.hang.on = true;
            await ask.getByRole('button', { name: 'Is this thread part of the problem?' }).click();
            const third = ask.getByRole('article', { name: '“Is this thread part of the problem?”' });
            await expect(third.getByRole('status')).toContainText('Waiting for');
            await expect(ask.getByRole('button', { name: 'Ask', exact: true })).toBeDisabled();
            await third.getByRole('button', { name: 'Stop' }).click();
            await expect(third).toContainText('Stopped.');
            await expect(ask).toContainText('Starts a new conversation, because the last question was not answered.');
            await expectAccessible(page);

            await ask.getByRole('button', { name: 'Close' }).click();
            await expect(ask).toBeHidden();
            await expect(page.getByRole('button', { name: 'Ask AI' })).toBeFocused();
        } finally {
            model.close();
        }
    });

    test('deadlock.net11.0: before a first question goes to OpenAI, the preview says what leaves this machine and sends nothing', async ({ page }) => {
        await page.addInitScript(() => {
            localStorage.setItem('dumpminer.ai', JSON.stringify({ on: true, place: 'openai', model: 'gpt-test', endpoint: '' }));
        });
        const dump = corpusDump('deadlock.net11.0');
        await analyze(page, dump);
        await page.keyboard.press('Control+k');
        await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill('4');
        await page.getByRole('menuitem', { name: 'Thread 4' }).first().click();
        await expect(page.getByRole('tab', { selected: true })).toHaveText('Threads');

        await page.getByRole('button', { name: 'Ask AI' }).click();
        const ask = panel(page);
        await expect(ask.getByRole('radio', { name: 'thread 4' })).toBeChecked();
        await expect(ask).toContainText('Asks gpt-test, at api.openai.com, a service on the internet. You see exactly what is sent before anything is.');
        await ask.getByRole('button', { name: 'What is this thread doing?' }).click();

        const preview = page.getByRole('dialog', { name: 'Before anything is sent' });
        await expect(preview).toContainText('“What is this thread doing?” about thread 4.');
        await expect(preview).toContainText('To gpt-test, api.openai.com, a service on the internet.');
        await expect(preview).toContainText('The text below leaves this machine.');
        await expect(preview.getByRole('button', { name: 'Send' })).toBeEnabled();
        await expect(preview.locator('pre.sent').last()).toContainText('What is this thread doing?');
        await expect(preview).not.toContainText(dirname(dump));
        await expect(preview).toContainText(
            'characters in the first request to gpt-test, api.openai.com, a service on the internet. This text leaves this machine.',
        );
        await expect(preview).toContainText('Text of strings and contents of arrays: withheld.');
        await preview.getByText('Also send the text of strings and the contents of arrays').click();
        await expect(preview).toContainText('Text of strings and contents of arrays: sent.');
        await expectAccessible(page);

        await preview.getByRole('button', { name: 'Cancel' }).click();
        await expect(preview).toBeHidden();
        await expect(ask.getByRole('article')).toHaveCount(0);
    });
});
