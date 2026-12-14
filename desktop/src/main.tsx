import '@fontsource/ibm-plex-sans/400.css';
import '@fontsource/ibm-plex-sans/600.css';
import '@fontsource/ibm-plex-mono/400.css';
import './styles.css';
import { invoke } from '@tauri-apps/api/core';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './app/App';
import { inTauri } from './host/tauri-transport';
import { showTheme } from './themes/theme';

// The shell gives every window the look; a title bar that keeps the system's is only a blemish.
showTheme(inTauri() ? (look) => void invoke('window_look', { look }).catch(() => undefined) : undefined);

const root = document.getElementById('root');
if (root === null) {
    throw new Error('The page has no #root element.');
}

createRoot(root).render(
    <StrictMode>
        <App />
    </StrictMode>,
);
