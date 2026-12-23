// Run only against the synthetic report written by VerifyScanComparison.ps1.
// The 2D renderer and the event handlers execute with a small in-memory canvas.
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const filename = process.argv[2] || path.join(process.env.EASYBIM_TEST_ARTIFACTS || '.', 'scan-demo.html');
const html = fs.readFileSync(filename, 'utf8');
assert.match(html, /模拟点云/);
assert.doesNotMatch(html, /<(?:script|link)[^>]+(?:src|href)=|https?:\/\//i);
const body = html.match(/<script>([\s\S]*?)<\/script>/)[1];
const controls = {};
const frames = [];
const events = {};
for (const item of html.matchAll(/<[^>]*\bid="([^"]+)"[^>]*>/g)) {
    controls[item[1]] = { checked: /\bchecked\b/.test(item[0]), style: {}, lastChild: {}, textContent: '' };
}
const points = [], lines = [];
const canvas = controls.scene;
const ctx = {
    clearRect() { points.length = lines.length = 0; },
    fillRect(x, y, w, h) { points.push([x + w/2, y + h/2, this.fillStyle]); },
    moveTo(x,y) { lines.push([x,y]); }, lineTo(x,y) { lines.push([x,y]); },
    closePath() {}, beginPath() {}, stroke() {}
};
Object.assign(canvas, { clientWidth: 800, clientHeight: 540,
    getContext(name) { return name === '2d' ? ctx : null; },
    addEventListener(name,fn) { events[name] = fn; }, setPointerCapture() {}
});
const browser = {
    window: {devicePixelRatio: 1, addEventListener(name,fn) {events[name]=fn;}},
    document: {getElementById(id) { assert(controls[id],id);return controls[id]; }},
    requestAnimationFrame(fn) { frames.push(fn);return 1; },
    atob(s) {return Buffer.from(s,'base64').toString('latin1');}
};
const context = vm.createContext(browser);
new vm.Script(body, {filename: 'scan-demo.html'}).runInContext(context,{timeout:5000});
function flush() {
    assert.equal(frames.length,1);
    frames.shift()();
    for (const pt of points.concat(lines)) assert(Number.isFinite(pt[0]) && Number.isFinite(pt[1]));
}
function number(id) { return Number(controls[id].textContent.replaceAll(',','')); }
flush();
assert.match(controls.help.textContent,/兼容视图/);
assert.equal(controls.faceLabel.style.display, 'none');
assert(number('count') > 3000);
assert.equal(points.length, number('count'));
assert(lines.length>0);
assert(number('min')>=0 && number('min')<=number('avg') && number('avg')<number('max'));
assert(new Set(points.map(p=>p[2])).size>40);
const original = points[0], avg = number('avg');
assert(points.every(([x,y])=>x>=0 && x<=800 && y>=0 && y<=540));
console.log('PASS scan report, mesh and ' + points.length + ' synthetic samples in the fallback renderer');
controls.front.onclick();flush();
const front=points[0];
controls.top.onclick();flush();
assert.notDeepEqual(front,points[0]);
controls.iso.onclick();flush();
assert.deepEqual(original,points[0]);
canvas.onpointerdown({pointerId:3,button:2,clientX:1,clientY:2});
canvas.onpointermove({pointerId:3,clientX:21,clientY:12});
canvas.onpointerup();flush();
assert(Math.abs(points[0][0]-original[0]-20)<1e-5 && Math.abs(points[0][1]-original[1]-10)<1e-5);
const last=points[0];
events.wheel({deltaY:-1,offsetX:last[0],offsetY:last[1],preventDefault(){}});
flush();
assert(Math.abs(last[0]-points[0][0])<1e-5 && Math.abs(last[1]-points[0][1])<1e-5);
canvas.onkeydown({key:'ArrowRight',preventDefault(){}});flush();
assert.notDeepEqual(last,points[0]);
// Fit restores the frame while preserving viewing direction.
controls.fit.onclick();flush();
const fitted=points[0];
assert.notDeepEqual(fitted,original);
assert(points.every(([x,y])=>x>=0 && x<=800 && y>=0 && y<=540));
events.wheel({deltaY:1,offsetX:400,offsetY:270,preventDefault(){}});flush();
controls.fit.onclick();flush();
assert.deepEqual(fitted,points[0]);
controls.iso.onclick();flush();
assert.deepEqual(original,points[0]);
console.log('PASS preset views, pan, cursor-centred zoom, keyboard rotation and fit');
controls.model.checked=false;controls.model.onchange();flush();
assert.equal(lines.length,0);
controls.points.checked=false;controls.points.onchange();flush();
assert.equal(points.length,0);
controls.model.checked=controls.points.checked=true;
controls.points.onchange(); controls.model.onchange();flush();
assert.equal(points.length,number('count'));
assert(lines.length>0);
controls.threshold.valueAsNumber=1000;
controls.threshold.onchange({target:controls.threshold});flush();
assert.match(controls.over.textContent,/^0 点/);
controls.threshold.valueAsNumber=NaN;
controls.threshold.onchange({target:controls.threshold});
assert.equal(controls.threshold.value,1000);
controls.range.oninput({target:{valueAsNumber:10}});flush();
assert(!controls.over.textContent.startsWith('0 点'));
assert.equal(number('avg'),avg);
browser.window.devicePixelRatio=3;events.resize();flush();
assert.equal(canvas.width,1600);
assert.equal(canvas.height,1080);
console.log('PASS visibility, colour range, invalid threshold, invariant statistics and HiDPI resize');
