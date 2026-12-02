// Verify the fragment's own JavaScript without a browser. This does not test rendering.
import fs from 'node:fs';
import vm from 'node:vm';
import assert from 'node:assert/strict';

const html = fs.readFileSync(new URL('../settings-draft.html', import.meta.url), 'utf8');
const ids = [...html.matchAll(/id="([^"]+)"/g)].map(match => match[1]);
assert.equal(new Set(ids).size, ids.length);
const elements = Object.fromEntries(ids.map(id => [id, {
  dataset: {}, listeners: {}, addEventListener(eventName, callback) { this.listeners[eventName] = callback; }
}]));
for (const match of html.matchAll(/<input[^>]*id="([^"]+)"[^>]*>/g)) {
  const element = elements[match[1]], tag = match[0];
  element.type = tag.match(/type="([^"]+)"/)[1];
  element.value = tag.match(/value="([^"]+)"/)?.[1] ?? '';
  element.checked = /\schecked[\s>]/.test(tag);
}
elements['er-direction'].value = 'any';
elements['er-locale-ru'].textContent = html.match(/<script type="application\/json" id="er-locale-ru">([\s\S]*?)<\/script>/)[1];
const root = { querySelector(selector) {
  if (selector === '.er-flight') return {};
  assert.ok(elements[selector.slice(1)], selector);
  return elements[selector.slice(1)];
} };
let tweak, state;
const context = {
  document: { getElementById(id) { assert.equal(id, 'early-recovery-draft'); return root; } },
  window: { addEventListener() {} },
  Tweak: class {
    constructor(options) { tweak = options; }
    addToggle(value) { state = value; }
    addSlider(value) { state = value; }
    addSelect(value) { state = value; }
  }
};
context.globalThis = context;
vm.runInNewContext(html.match(/<script>([\s\S]*?)<\/script>/)[1], context);
const setControl = (id, value) => {
  if (elements[id].type === 'checkbox') elements[id].checked = value;
  else elements[id].value = value;
  elements[id].listeners.input();
};
const blocked = expected => assert.equal(elements['er-recover'].disabled, expected);
blocked(false);
assert.equal(elements['er-all-configurations'].checked, false);
state.ignoredConfigurationChanged = true; tweak.onChange(); blocked(false);
setControl('er-all-configurations', true); blocked(true);
setControl('er-all-configurations', false); blocked(false);
state.ignoredConfigurationChanged = false;
assert.equal(elements['er-altitude-row'].hidden, true);
setControl('er-count', '4'); blocked(true);
setControl('er-count', '3');
setControl('er-direction', 'descent'); blocked(true);
assert.equal(elements['er-altitude-row'].hidden, false);
state.flightPhase = 'descent'; state.altitude = 1001; tweak.onChange(); blocked(true);
state.altitude = 1000; tweak.onChange(); blocked(false);
state.altitude = 999; tweak.onChange(); blocked(false);
setControl('er-direction', 'ascent'); blocked(true);
assert.equal(elements['er-altitude-row'].hidden, true);
state.flightPhase = 'ascent'; state.altitude = 200000; tweak.onChange(); blocked(false);
state.criticalLost = true; tweak.onChange(); blocked(true);
setControl('er-critical', false); blocked(false);
state.configurationChanged = true; tweak.onChange(); blocked(true);
setControl('er-direction', 'descent');
setControl('er-critical', true);
setControl('er-count', '20');
state.landings = 0;
setControl('er-debug', true); blocked(false);
for (const id of ['er-count', 'er-all-configurations', 'er-direction', 'er-altitude', 'er-critical']) assert.equal(elements[id].disabled, true);
setControl('er-debug', false); blocked(true);
setControl('er-debug', true); setControl('er-enabled', false); blocked(true);
elements['er-save'].listeners.click();
assert.equal(elements['er-save-status'].textContent, JSON.parse(elements['er-locale-ru'].textContent).applied);
console.log('Mockup interactions passed: direction, descent altitude boundaries, critical parts, all-condition debug bypass, field availability. Rendering not tested.');
