import '@fontsource/ibm-plex-sans/400.css';
import '@fontsource/ibm-plex-sans/600.css';
import '@fontsource/ibm-plex-mono/400.css';
import '../styles.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { showTheme } from '../themes/theme';
import { KeyWindow } from './KeyWindow';
import { tauriKeyShell } from './shell';

showTheme();

const root = document.getElementById('root');
if (root === null) {
    throw new Error('The page has no #root element.');
}

createRoot(root).render(
    <StrictMode>
        <KeyWindow shell={tauriKeyShell} />
    </StrictMode>,
);
