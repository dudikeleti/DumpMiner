import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';
import { hostRelay } from './dev/host-relay.ts';

// Tauri serves the built page from dist/; in development, it loads the dev server below.
export default defineConfig({
    plugins: [react(), hostRelay()],
    clearScreen: false,
    server: {
        port: 5173,
        strictPort: true,
        host: '127.0.0.1',
    },
    preview: {
        port: 4173,
        strictPort: true,
        host: '127.0.0.1',
    },
    build: {
        target: ['es2022', 'chrome120', 'safari16'],
        sourcemap: false,
        // The installers' third-party notices list what the page bundles (scripts/notices.mjs).
        license: { fileName: '.vite/licenses.json' },
        // The main window's page, and the key window's, which never shows anything from a dump (key.html).
        rolldownOptions: { input: { main: 'index.html', key: 'key.html' } },
    },
    test: {
        include: ['src/**/*.test.{ts,tsx}'],
        environment: 'node',
    },
});
