import css from '@eslint/css';
import js from '@eslint/js';
import reactHooks from 'eslint-plugin-react-hooks';
import globals from 'globals';
import tseslint from 'typescript-eslint';

const COLOR_FUNCTIONS = 'rgba?|hsla?|hwb|lab|lch|oklab|oklch|color|color-mix|light-dark';

/** Only a theme names a color (src/themes/): everywhere else a rule reads a token, so that a theme can change every color. */
const colorOutsideTheme = {
    meta: {
        type: 'problem',
        docs: { description: 'Disallow a color written outside a theme.' },
        messages: { color: '`{{color}}` names a color, which only a theme does: give every theme in src/themes/ a token for it, and use the token here.' },
    },
    create(context) {
        const { sourceCode } = context;
        const report = (node) => context.report({ node, messageId: 'color', data: { color: sourceCode.getText(node) } });
        const named = (word) => sourceCode.lexer.matchType('named-color', word).matched !== null;
        return {
            Hash: report,
            Function(node) {
                if (new RegExp(`^(?:${COLOR_FUNCTIONS})$`, 'i').test(node.name)) {
                    report(node);
                }
            },
            'Declaration Identifier'(node) {
                if (named(node)) {
                    report(node);
                }
            },
            // The value of a custom property is not parsed: it is read as text.
            'Declaration > Raw'(node) {
                const text = node.value;
                if (
                    /#[0-9a-f]{3,8}(?![\w-])/i.test(text) ||
                    new RegExp(`(?<![\\w-])(?:${COLOR_FUNCTIONS})\\(`, 'i').test(text) ||
                    (text.match(/(?<![\w-])[a-z]+(?![\w-])/gi) ?? []).some(named)
                ) {
                    report(node);
                }
            },
        };
    },
};

export default tseslint.config(
    { ignores: ['dist', 'src/generated', 'src-tauri', 'test-results', 'playwright-report'] },
    {
        files: ['**/*.{ts,tsx}'],
        extends: [js.configs.recommended, ...tseslint.configs.strictTypeChecked, ...tseslint.configs.stylisticTypeChecked],
        languageOptions: {
            globals: { ...globals.browser, ...globals.node },
            parserOptions: { projectService: true, tsconfigRootDir: import.meta.dirname },
        },
        plugins: { 'react-hooks': reactHooks },
        rules: {
            ...reactHooks.configs.recommended.rules,
            '@typescript-eslint/restrict-template-expressions': ['error', { allowNumber: true }],
            '@typescript-eslint/no-confusing-void-expression': ['error', { ignoreArrowShorthand: true }],
            // The page shows text written by the dumped program: it goes into the page only as text, which React escapes.
            'no-restricted-syntax': [
                'error',
                { selector: "JSXAttribute[name.name='dangerouslySetInnerHTML']", message: 'Text from a dump must not become markup.' },
                {
                    selector: 'MemberExpression[property.name=/^(innerHTML|outerHTML|insertAdjacentHTML)$/]',
                    message: 'Text from a dump must not become markup.',
                },
                {
                    selector: "MemberExpression[object.name='document'][property.name=/^(write|writeln)$/]",
                    message: 'Text from a dump must not become markup.',
                },
                { selector: "CallExpression[callee.name='eval'], NewExpression[callee.name='Function']", message: 'The page runs no code made from text.' },
                {
                    selector:
                        'Literal[value=/^\\s*(?:#(?:[0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})|(?:rgba?|hsla?|hwb|lab|lch|oklab|oklch|color|color-mix|light-dark)\\(.*)$/]',
                    message: 'Only a theme names a color: use a token from src/themes/.',
                },
            ],
        },
    },
    {
        files: ['**/*.js', '**/*.mjs'],
        extends: [js.configs.recommended],
        languageOptions: { globals: globals.node },
    },
    {
        files: ['**/*.css'],
        language: 'css/css',
        plugins: { css, dumpminer: { rules: { 'color-outside-theme': colorOutsideTheme } } },
    },
    {
        files: ['**/*.css'],
        ignores: ['src/themes/**'],
        rules: { 'dumpminer/color-outside-theme': 'error' },
    },
);
