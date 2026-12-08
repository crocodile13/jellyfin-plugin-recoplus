import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

// Outils communs des tests jsdom (client, page de configuration, page des utilisateurs) : un test, une attente, le bilan.
// TEST_ONLY=<expression régulière> ne lance que les tests dont le nom correspond (pour refaire vite un test précis).
const only = process.env.TEST_ONLY ? new RegExp(process.env.TEST_ONLY) : null;
let failures = 0;

// fichier du dépôt (chemin depuis sa racine), lu comme texte
export const ROOT = join(dirname(fileURLToPath(import.meta.url)), '../..');
export const repoText = (path) => readFileSync(join(ROOT, path), 'utf8');

export const wait = (ms) => new Promise((r) => setTimeout(r, ms));

// fenêtres jsdom ouvertes par le test en cours : fermées à sa fin (leurs minuteries s'arrêtent, la mémoire est rendue ;
// sans cela, une longue série finit par épuiser la mémoire de Node)
const opened = [];
export function track(w) { opened.push(w); return w; }

export async function test(name, fn) {
    if (only && !only.test(name)) { return; }
    try { await fn(); console.log('ok   ' + name); } catch (e) { failures++; console.log('ÉCHEC ' + name + '\n     ' + (e.stack || e)); }
    opened.splice(0).forEach((w) => { try { w.close(); } catch { /* déjà fermée */ } });
}

// bilan et code de sortie : 1 dès qu'un test a échoué
export function finish() {
    console.log(failures ? `\n${failures} test(s) en échec` : '\ntous les tests passent');
    process.exit(failures ? 1 : 0);
}
