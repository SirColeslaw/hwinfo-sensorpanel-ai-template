// test.html -> index.next.html: Titel, .simtag-CSS, Simulationsblock, applySim-Aufruf, Reload-Pfad
const fs = require('fs');
const [src, dst] = process.argv.slice(2);
let s = fs.readFileSync(src, 'utf8');
const n = (re, rep, what) => { const c = (s.match(re) || []).length; if (c !== 1) throw new Error(what + ': ' + c + ' Treffer'); s = s.replace(re, rep); };
n(/<title>SensorPanel PC1 – Test<\/title>/, '<title>SensorPanel PC1</title>', 'Titel');
n(/^\.simtag\{[^\n]*\n/m, '', 'simtag-CSS');
n(/\/\/ Simulationsmodus \(nur Testseite\)[\s\S]*?\n(?=let busy = false;)/, '', 'Simulationsblock');
n(/render\(applySim\(await r\.json\(\)\)\)/, 'render(await r.json())', 'applySim-Aufruf');
n(/fetch\('\/test\.html'/, "fetch('/index.html'", 'Reload-Pfad');
if (/SIM|applySim|simtag/.test(s)) throw new Error('Simulationsreste gefunden');
fs.writeFileSync(dst, s);
console.log('OK ' + dst);
