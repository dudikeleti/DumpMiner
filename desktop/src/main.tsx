import '@fontsource/ibm-plex-sans/400.css';
import '@fontsource/ibm-plex-sans/600.css';
import '@fontsource/ibm-plex-mono/400.css';
import './styles.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './app/App';

const root = document.getElementById('root');
if (root === null) {
    throw new Error('The page has no #root element.');
}

createRoot(root).render(
    <StrictMode>
        <App />
    </StrictMode>,
);

// Probe only: a change to the desktop page alone.
