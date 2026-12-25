// Testlauf des Panel-Skripts mit Stub-DOM und echten Live-Daten
const fs = require('fs');
const html = fs.readFileSync(process.argv[2], 'utf8');
const js = html.match(/<script>([\s\S]*)<\/script>/)[1]
  .replace(/poll\(\); setInterval\(poll, 1000\);/, '')
  .replace(/setInterval\(async \(\) => \{[\s\S]*?\}, 5000\);/, '');
function stub() {
  const fn = function () { return stub(); };
  const store = { textContent: '', style: {}, dataset: {}, classList: { toggle() {}, add() {}, remove() {}, contains() { return false; } } };
  return new Proxy(fn, {
    get(t, k) {
      if (k in store) return store[k];
      if (k === Symbol.toPrimitive) return () => 0;
      if (k === 'getAttribute') return () => '100';
      if (k === 'querySelectorAll') return () => [];
      return stub();
    },
    set(t, k, v) { store[k] = v; return true; }
  });
}
global.document = { getElementById: () => stub(), createElement: () => stub(), querySelectorAll: () => [stub(), stub()] };
global.location = { search: '', reload() {} };
global.performance = { now: () => Date.now() };
const data = JSON.parse(fs.readFileSync(process.argv[3], 'utf8'));
try {
  eval(js + '\nrender(data); render(data); console.log("render OK");');
} catch (e) { console.log('FEHLER:', e.message); console.log(e.stack.split('\n').slice(0, 4).join('\n')); }
process.exit(0);
