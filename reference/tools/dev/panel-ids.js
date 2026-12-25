// Prüft: alle per $('id'), set('id'), budget('id'), width('id'), led('id'), chip('id') usw. genutzten IDs existieren im HTML?
const fs = require('fs');
const html = fs.readFileSync(process.argv[2], 'utf8');
const js = html.match(/<script>([\s\S]*)<\/script>/)[1];
const defined = new Set([...html.matchAll(/id="([^"]+)"/g)].map(m => m[1]));
const used = new Set();
for (const m of js.matchAll(/\b(?:\$|set|txt|width|budget|chip|led|setRotor|tweenEl\(\$)\(\s*'([A-Za-z0-9_]+)'/g)) used.add(m[1]);
for (const m of js.matchAll(/\['([A-Za-z0-9_]+)',\s*\d+\]/g)) used.add(m[1]);          // rotors
for (const m of js.matchAll(/\b(\w+): \{ w:/g)) used.add(m[1]);                         // TH-Schlüssel = IDs
for (const m of js.matchAll(/\b(n[A-Z]\w+): \[/g)) used.add(m[1]);                      // NODES
for (const b of ['ppt', 'tdc', 'edc']) { used.add(b + 'Bar'); }
const missing = [...used].filter(id => !defined.has(id));
console.log('verwendet:', used.size, '| fehlen im HTML:', missing.length ? missing.join(', ') : 'keine');
