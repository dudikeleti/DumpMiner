// One request/response interface over each shell's native message channel, so app.js
// is the same in every shell: shellBridge.call(command, args) returns a promise.
'use strict';

window.shellBridge = (() => {
  // Shells with one string channel in each direction: requests carry an id that pairs each reply with its request.
  const channel = (name, send) => {
    const pending = new Map();
    let nextId = 1;
    return {
      name,
      receive: reply => {
        const request = pending.get(reply.id);
        if (!request) return;
        pending.delete(reply.id);
        if (reply.error) request.reject(new Error(reply.error));
        else request.resolve(reply.result);
      },
      call: (command, args = {}) => new Promise((resolve, reject) => {
        const id = nextId++;
        pending.set(id, { resolve, reject });
        send(JSON.stringify({ id, command, args }));
      }),
    };
  };

  if (window.__TAURI__?.core?.invoke) {
    return { name: 'tauri', call: (command, args = {}) => window.__TAURI__.core.invoke(command, args) };
  }

  if (typeof window.invokeCSharpAction === 'function') {
    // Avalonia's NativeWebView: the host answers by running window.__shellReceive(reply) in the page.
    const avalonia = channel('avalonia', text => window.invokeCSharpAction(text));
    window.__shellReceive = avalonia.receive;
    return avalonia;
  }

  if (typeof window.external?.sendMessage === 'function') {
    const photino = channel('photino', text => window.external.sendMessage(text));
    window.external.receiveMessage(text => photino.receive(JSON.parse(text)));
    return photino;
  }

  // A plain browser: answers from fixed data, so the page can be tested without a shell.
  return {
    name: 'browser',
    call: async (command, args = {}) => {
      switch (command) {
        case 'run_engine':
          return { exitCode: 0, durationMs: 0, stdout: JSON.stringify({ rules: [] }) };
        case 'payload':
          return 'x'.repeat(args.bytes);
        case 'rendered':
          return 0;
        default:
          return null;
      }
    },
  };
})();
