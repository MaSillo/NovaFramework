import assert from 'node:assert/strict';
import { once } from 'node:events';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { createFixtureServer } from '../Serve-NovaAbHttpFixture.mjs';

test('GET, HEAD, bounded and resumed ranges, missing files and invalid offsets', async t => {
  const root = mkdtempSync(join(tmpdir(), 'nova-http-'));
  const server = createFixtureServer(root);
  t.after(async () => {
    const closed = once(server, 'close');
    server.close();
    server.closeAllConnections();
    await closed;
    rmSync(root, { recursive: true, force: true });
  });
  writeFileSync(join(root, 'asset'), '0123456789');
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  const base = 'http://127.0.0.1:' + server.address().port;
  const get = range => fetch(base + '/asset', { headers: range ? { range } : {} });
  assert.equal(await (await get()).text(), '0123456789');
  assert.equal((await fetch(base + '/asset', { method: 'HEAD' })).headers.get('content-length'), '10');
  const partial = await get('bytes=0-2');
  assert.equal(partial.status, 206);
  assert.equal(partial.headers.get('content-range'), 'bytes 0-2/10');
  assert.equal(await partial.text() + await (await get('bytes=3-')).text(), '0123456789');
  assert.equal(await (await get('bytes=-2')).text(), '89');
  assert.equal((await get('bytes=10-')).status, 416);
  assert.equal((await fetch(base + '/missing')).status, 404);
});
