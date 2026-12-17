// RELAY_ONLY=1 forces every packet through the relay (proves the relay carries calls).
// Two real browsers (Chromium, with its built-in fake camera and microphone) call each other through the running API:
//   node video_call_check.mjs '<json from video_call_prep.py>' [page address] [folder for screenshots]
// Checks: both connect and see each other, data flows, one leaving is noticed, coming back reconnects, sound-only works.
import { createRequire } from 'node:module';
const require = createRequire(process.env.PLAYWRIGHT_FROM ?? import.meta.url);
const { chromium } = require('playwright');

const setup = JSON.parse(process.argv[2]);
const site = process.argv[3] ?? 'http://localhost:8087';
const shots = process.argv[4];
let failed = 0;
const step = (name, ok, detail = '') => { console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  ' + detail : ''}`); if (!ok) failed++; };

const browser = await chromium.launch({ args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream', '--autoplay-policy=no-user-gesture-required'] });
const open = async (token, peer) => {
  const context = await browser.newContext({ viewport: { width: 390, height: 844 }, permissions: ['camera', 'microphone'] });
  const page = await context.newPage();
  await page.goto(`${site}/?token=${token}&consult=${setup.consult}&peer=${encodeURIComponent(peer)}${process.env.RELAY_ONLY ? '&relay=only' : ''}`);
  return page;
};
const state = async (page) => {
  const [, phase, quality, ...rest] = (await page.title()).split('|');
  return { phase, quality, ...Object.fromEntries(rest.map((p) => p.split('='))) };
};
const until = async (page, test, secs = 40) => {
  for (let i = 0; i < secs * 2; i++) {
    const s = await state(page);
    if (test(s)) return s;
    await page.waitForTimeout(500);
  }
  return state(page);
};

const patient = await open(setup.patient, 'Dr Dev One');
let s = await until(patient, (x) => x.phase === 'waiting');
step('the patient is in the call first and waits', s.phase === 'waiting', JSON.stringify(s));

let doctor = await open(setup.doctor, 'Amina Bello');
s = await until(doctor, (x) => x.phase === 'live' && x.remoteVideo === 'true');
step('the doctor joins and the call is live, with the patient’s picture', s.phase === 'live' && s.remoteVideo === 'true', JSON.stringify(s));
s = await until(patient, (x) => x.phase === 'live' && x.remoteVideo === 'true');
step('the patient is live too, with the doctor’s picture', s.phase === 'live' && s.remoteVideo === 'true', JSON.stringify(s));

const before = Number((await until(patient, (x) => Number(x.bytes) > 0, 15)).bytes);
await patient.waitForTimeout(6000);
s = await state(patient);
step('sound and picture are flowing (data used grows)', Number(s.bytes) > before && before > 0, `${before} → ${s.bytes} bytes in 6 s`);
const kbps = (Number(s.bytes) - before) * 8 / 6 / 1000;
step('within the data cap for both directions', kbps < 2 * (500 + 40) * 1.25, `${Math.round(kbps)} kbps both ways`);
if (shots) { await patient.screenshot({ path: `${shots}/call-patient.png` }); await doctor.screenshot({ path: `${shots}/call-doctor.png` }); }

// Measured picture actually arriving at the patient.
const frames = await patient.evaluate(async () => {
  const v = [...document.querySelectorAll('video')].find((x) => x.srcObject && !x.muted) ?? document.querySelectorAll('video')[1];
  return v ? { w: v.videoWidth, h: v.videoHeight, n: document.querySelectorAll('video').length } : null;
});
step('the patient’s screen is showing the doctor’s video', !!frames && frames.w > 0, JSON.stringify(frames));

// Data choice: the doctor switches to sound only (tap "Data", then "Sound only").
await doctor.mouse.click(254, 780);
await doctor.waitForTimeout(800);
if (shots) await doctor.screenshot({ path: `${shots}/call-data-choices.png` });
await doctor.mouse.click(195, 770);
s = await until(doctor, (x) => x.mode === 'audioOnly', 10);
step('the doctor chooses sound only', s.mode === 'audioOnly' && s.kbps === '0', JSON.stringify(s));
s = await until(patient, (x) => x.remoteVideo === 'false', 10);
step('the patient’s screen knows the doctor now sends sound only; the call stays live', s.remoteVideo === 'false' && s.phase === 'live', JSON.stringify(s));
if (shots) await patient.screenshot({ path: `${shots}/call-sound-only.png` });
const b1 = Number((await state(doctor)).bytes);
await doctor.waitForTimeout(6000);
const b2 = Number((await state(doctor)).bytes);
step('sound only uses far less data', (b2 - b1) * 8 / 6 / 1000 < 2 * 500 * 0.75, `${Math.round((b2 - b1) * 8 / 6 / 1000)} kbps both ways with one picture off`);

// The doctor's browser disappears without saying goodbye.
await doctor.context().close();
s = await until(patient, (x) => x.phase === 'waiting' && x.left === 'true', 45);
step('the doctor’s app vanishing is noticed: the patient is told they left', s.phase === 'waiting' && s.left === 'true', JSON.stringify(s));

doctor = await open(setup.doctor, 'Amina Bello');
s = await until(patient, (x) => x.phase === 'live' && x.remoteVideo === 'true');
step('the doctor comes back and the call is live again without the patient doing anything', s.phase === 'live' && s.remoteVideo === 'true', JSON.stringify(s));

await browser.close();
console.log(failed ? `\n${failed} step(s) failed` : '\nAll steps passed');
process.exit(failed ? 1 : 0);
