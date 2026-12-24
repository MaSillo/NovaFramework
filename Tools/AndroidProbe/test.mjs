import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdirSync, readFileSync, writeFileSync, appendFileSync } from 'node:fs';
import { join } from 'node:path';
import { once } from 'node:events';
import { setTimeout as delay } from 'node:timers/promises';
import { createFixtureServer } from '../Serve-NovaAbHttpFixture.mjs';

const [project, serial, out, adb = 'adb', aapt = 'aapt'] = process.argv.slice(2);
if (!out) throw Error('Usage: node Tools/AndroidProbe/test.mjs PROJECT SERIAL NEW_EVIDENCE_DIR [ADB AAPT]');
const build = join(project, 'Builds/AbProbe');
const fixture = join(build, 'fixture');
const apk = join(build, 'probe.apk');
const opts = { windowsHide: true, timeout: 90000, maxBuffer: 16 * 1024 * 1024 };
const pkg = 'com.nova.validation.abhttp';
const component = pkg + '/com.unity3d.player.UnityPlayerActivity';
const port = 'tcp:28765';
const raw = (...args) => execFileSync(adb, ['-s', serial, ...args], opts);
const device = (...args) => raw(...args).toString().trim();
const shell = (...args) => device('shell', ...args);
const digest = bytes => createHash('sha256').update(bytes).digest('hex');
const packages = () => shell('pm', 'list', 'packages', '-u', pkg).split(/\r?\n/);
const info = execFileSync(aapt, ['dump', 'badging', apk], opts).toString();
assert.equal(info.match(/^package: name='([^']+)'/m)?.[1], pkg, 'Expected a dedicated probe APK');
assert(!packages().includes('package:' + pkg), 'Refusing to replace an existing installation');
assert(!device('reverse', '--list').split(/\s+/).includes(port), 'Reverse port already in use');
mkdirSync(out);
const write = (file, bytes) => writeFileSync(join(out, file), bytes);
const requests = [];
const server = createFixtureServer(fixture, row => {
  requests.push([row.path, row.status, row.range || '']);
  appendFileSync(join(out, 'access.jsonl'), JSON.stringify(row) + '\n');
});
const result = {
  started: new Date().toISOString(), status: 'FAILED', serial, pkg, apkSha256: digest(readFileSync(apk)),
  model: shell('getprop', 'ro.product.model'), android: shell('getprop', 'ro.build.version.release'),
  phases: [], requests, cleanupErrors: []
};

function snapshot(version) {
  const root = '/sdcard/Android/data/' + pkg + '/files/AB/';
  const dir = root + version + '/';
  assert.equal(shell('cat', root + 'active-version.txt'), version);
  const catalog = raw('exec-out', 'cat', dir + 'AssetBundleCatalog.json');
  const bundle = raw('exec-out', 'cat', dir + 'probe.bundle');
  assert.equal(digest(bundle), digest(readFileSync(join(fixture, version, 'probe.bundle'))));
  assert.equal(JSON.parse(catalog.toString().replace(/^\uFEFF/, '')).contentVersion, version);
  return { version, catalog: digest(catalog), bundle: digest(bundle) };
}

async function launch(stage, version) {
  shell('am', 'force-stop', pkg);
  const start = shell('date', '+%s.%3N');
  assert.match(start, /^\d+\.\d{3}$/);
  shell('am', 'start', '-W', '-n', component);
  const deadline = Date.now() + 75000;
  const marker = 'NOVA_AB_HTTP_PLAYER|';
  while (Date.now() < deadline) {
    await delay(800);
    const log = device('logcat', '-v', 'threadtime', '-t', start, 'Unity:I', '*:S');
    write(stage + '.log', log + '\n');
    const line = log.split(/\r?\n/).find(x => x.includes(marker));
    assert(!log.includes('Inflate Error'), 'Unity failed to load the package');
    if (!line) continue;
    console.log(line);
    assert(line.includes(marker + stage + '|Android|active=' + version + '|'), 'Unexpected stage, see ' + out);
    if (stage === 'PASS') {
      assert.equal(log.match(/NOVA_PROBE_PIXEL/g)?.length, 2);
      assert(log.includes('NOVA_PROBE_FRAMES samples=60'));
      write('frame.png', raw('exec-out', 'screencap', '-p'));
      write('memory.txt', shell('dumpsys', 'meminfo', pkg));
    }
    const state = snapshot(version);
    if (result.phases.length >= 2) assert.deepEqual(state, result.phases[1].state);
    result.phases.push({ stage, marker: line.slice(line.indexOf(marker)), state });
    return;
  }
  throw Error('Timed out waiting for ' + stage + ', see ' + out);
}

let installed = false, mapped = false;
try {
  server.listen(28765, '127.0.0.1');
  await once(server, 'listening');
  device('reverse', '--no-rebind', port, port);
  mapped = true;
  assert.match(device('install', apk), /Success/);
  installed = true;
  await launch('PREPARED_V1', 'v1');
  await launch('PREPARED_V2', 'v2');
  await launch('PREPARED_FAILURE', 'v2');
  const manifest = v => ['/' + v + '/bundle-manifest.json', 200, ''];
  const bundle = (v, status = 206, range = 'bytes=0-') => ['/' + v + '/probe.bundle', status, range];
  assert.deepEqual(requests, [
    manifest('v1'), bundle('v1'), manifest('v2'), bundle('v2', 206, 'bytes=0-127'), bundle('v2', 206, 'bytes=128-'),
    manifest('invalid'), manifest('corrupt'), ...Array(3).fill(bundle('corrupt')),
    manifest('failure'), ...Array(3).fill(bundle('failure', 404))
  ]);
  device('reverse', '--remove', port);
  mapped = false;
  server.close();
  server.closeAllConnections();
  await launch('PASS', 'v2');
  result.status = 'PASS';
} catch (e) {
  result.error = e.message;
  throw e;
} finally {
  if (server.listening) server.close();
  if (mapped) {
    try { device('reverse', '--remove', port); } catch (e) { result.cleanupErrors.push(e.message); }
  }
  if (installed) {
    try { assert.match(device('uninstall', pkg), /Success/); } catch (e) { result.cleanupErrors.push(e.message); }
  }
  result.finished = new Date().toISOString();
  write('result.json', JSON.stringify(result, null, 2) + '\n');
  assert.deepEqual(result.cleanupErrors, []);
}
console.log('PASS Android resource update, restart, invalid signature, corruption, HTTP 404 and offline restore.');
