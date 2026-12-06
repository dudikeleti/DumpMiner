// One request/response interface over each shell's native message channel, so app.js
// is the same in every shell: shellBridge.call(command, args) returns a promise.
'use strict';

window.shellBridge = (() => {
  if (window.__TAURI__?.core?.invoke) {
    return { name: 'tauri', call: (command, args = {}) => window.__TAURI__.core.invoke(command, args) };
  }

  if (typeof window.external?.sendMessage === 'function') {
    // Photino has one string channel in each direction; requests carry an id to pair replies.
    const pending = new Map();
    let nextId = 1;
    window.external.receiveMessage(text => {
      const reply = JSON.parse(text);
      const request = pending.get(reply.id);
      if (!request) return;
      pending.delete(reply.id);
      if (reply.error) request.reject(new Error(reply.error));
      else request.resolve(reply.result);
    });
    return {
      name: 'photino',
      call: (command, args = {}) => new Promise((resolve, reject) => {
        const id = nextId++;
        pending.set(id, { resolve, reject });
        window.external.sendMessage(JSON.stringify({ id, command, args }));
      }),
    };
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
