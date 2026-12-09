// ESLint (CI: npx eslint@9.17.0 src/Jellyfin.Plugin.RecoPlus/Web/configPage tests/client): names in the settings page
// modules and the jsdom tests, each imported or declared name used, each used name defined (an import left over or
// missing breaks nothing at build time).
const browser = ['window', 'document', 'navigator', 'location', 'history', 'console', 'localStorage', 'sessionStorage', 'fetch',
    'setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'requestAnimationFrame', 'getComputedStyle', 'confirm',
    'Promise', 'Intl', 'Event', 'KeyboardEvent', 'URL', 'Blob', 'CSS', 'NodeFilter', 'MutationObserver', 'HTMLElement',
    'performance'];
const jellyfin = ['ApiClient', 'Dashboard'];
const node = ['process', 'console', 'URLSearchParams', 'setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Promise', 'URL', 'Intl'];
const rules = {
    'no-unused-vars': ['error', { vars: 'all', args: 'none', caughtErrors: 'none' }],
    'no-undef': 'error',
};

export default [{
    files: ['src/Jellyfin.Plugin.RecoPlus/Web/configPage/*.js'],
    languageOptions: {
        ecmaVersion: 2020,
        sourceType: 'module',
        globals: Object.fromEntries([...browser, ...jellyfin].map((g) => [g, 'readonly'])),
    },
    rules,
}, {
    files: ['tests/client/*.mjs'],
    languageOptions: { ecmaVersion: 2022, sourceType: 'module', globals: Object.fromEntries(node.map((g) => [g, 'readonly'])) },
    rules,
}];
