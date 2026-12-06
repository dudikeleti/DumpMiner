// The measured page: reports its first paint, asks the shell to run the engine, renders the
// result, stays idle for a while, times two large shell-to-page transfers, then tells the shell it is done.
'use strict';

const $ = id => document.getElementById(id);
const nextPaint = () => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));

function addStep(name, value) {
  const row = document.createElement('tr');
  const label = document.createElement('td');
  const result = document.createElement('td');
  label.textContent = name;
  result.textContent = value;
  result.className = 'num';
  row.append(label, result);
  $('steps').append(row);
}

function summarize(engine) {
  try {
    const document = JSON.parse(engine.stdout);
    if (document.verdict) {
      return {
        headline: document.verdict.text,
        detail: `${document.findings.length} findings, ${document.rules.length} rules, status ${document.status}.`,
      };
    }
    if (Array.isArray(document.rules)) {
      return {
        headline: `The engine lists ${document.rules.length} rules.`,
        detail: 'No dump was given, so the shell ran "dumpminer rules --json".',
      };
    }
    if (document.error) {
      return { headline: document.error.message, detail: document.error.code };
    }
  } catch {
    // Not JSON: shown below as text.
  }
  return { headline: 'The engine returned no JSON.', detail: engine.stdout.slice(0, 200) };
}

async function main(bridge) {
  $('shell').textContent = bridge.name;
  $('ua').textContent = navigator.userAgent;
  await nextPaint();
  await bridge.call('ready', { userAgent: navigator.userAgent });

  const engine = await bridge.call('run_engine');
  const summary = summarize(engine);
  $('verdict').textContent = summary.headline;
  $('detail').textContent = summary.detail;
  addStep('Engine exit code', engine.exitCode);
  addStep('Engine run, ms', engine.durationMs.toFixed(0));
  addStep('Engine output, bytes', engine.stdout.length.toLocaleString('en-US'));
  await nextPaint();
  // The shell answers with how long to stay idle, so its idle memory can be sampled before the transfers.
  const settleMs = await bridge.call('rendered');
  await new Promise(resolve => setTimeout(resolve, settleMs ?? 0));

  for (const mebibytes of [1, 10]) {
    const bytes = mebibytes * 1024 * 1024;
    const start = performance.now();
    const data = await bridge.call('payload', { bytes });
    const elapsed = performance.now() - start;
    if (data.length !== bytes) throw new Error(`Expected ${bytes} characters, received ${data.length}.`);
    addStep(`${mebibytes} MiB from the shell, ms`, elapsed.toFixed(1));
    await bridge.call('mark', { name: `ipc${mebibytes}MiBMs`, value: elapsed });
  }

  await bridge.call('done');
}

main(window.shellBridge).catch(error => {
  const message = String(error?.message ?? error);
  $('verdict').textContent = `The spike failed: ${message}`;
  window.shellBridge.call('fail', { message });
});
