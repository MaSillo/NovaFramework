import test from 'node:test';
import assert from 'node:assert/strict';
import { connect } from 'node:net';
import { once } from 'node:events';
import { createFixture } from './server.mjs';

function request(id, seq, body = {}) {
  const data = Buffer.from(JSON.stringify(body));
  const head = Buffer.alloc(12);
  head.writeInt32LE(12 + data.length);
  head.writeUInt32LE(id, 4);
  head.writeInt32LE(seq, 8);
  return Buffer.concat([head, data]);
}

async function open(t) {
  let now = 0;
  const server = createFixture({ now: () => now });
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  t.after(() => server.close());
  async function client() {
    const socket = connect(server.address().port, '127.0.0.1');
    t.after(() => socket.destroy());
    socket.setTimeout(3000, () => socket.destroy(new Error('Test peer timed out')));
    await once(socket, 'connect');
    const data = socket[Symbol.asyncIterator]();
    let buf = Buffer.alloc(0);
    async function expect(id, seq, expected) {
      while (buf.length < 4 || buf.length < buf.readInt32LE()) {
        const next = await data.next();
        assert.ok(!next.done, 'fixture closed before replying');
        buf = Buffer.concat([buf, next.value]);
      }
      const n = buf.readInt32LE();
      assert.equal(buf.readUInt32LE(4), id);
      assert.equal(buf.readInt32LE(8), seq);
      assert.deepEqual(JSON.parse(buf.toString('utf8', 12, n)), expected);
      buf = buf.subarray(n);
    }
    async function login() {
      socket.write(request(100, 1, { client: 'local' }));
      await expect(101, 1, { code: 'OK', ttlSeconds: 60 });
    }
    return { socket, expect, login };
  }
  return { client, advance: ms => { now += ms; } };
}

test('split header and body, coalesced frames, one-way silence and signed seq', async t => {
  const { client } = await open(t);
  const { socket, expect } = await client();
  const frame = request(100, -2, { client: 'local' });
  socket.write(frame.subarray(0, 3));
  await new Promise(resolve => setImmediate(resolve));
  socket.write(frame.subarray(3, 14));
  await new Promise(resolve => setImmediate(resolve));
  socket.write(Buffer.concat([frame.subarray(14), request(120, 0), request(120, 7), request(0xffffffff, 8)]));
  await expect(101, -2, { code: 'OK', ttlSeconds: 60 });
  await expect(121, 7, { code: 'OK' });
  await expect(999, 8, { code: 'UNKNOWN_MESSAGE' });
});

test('prepare, heartbeat, renewal, expiration and reauthentication', async t => {
  const { client, advance } = await open(t);
  const { socket, login, expect } = await client();
  socket.write(request(100, 3, { client: 'wrong' }));
  await expect(101, 3, { code: 'BAD_CLIENT' });
  socket.write(request(120, 4));
  await expect(121, 4, { code: 'SESSION_EXPIRED' });
  await login();
  advance(50_000);
  socket.write(request(110, 5));
  await expect(111, 5, { code: 'OK', ttlSeconds: 60 });
  advance(50_000);
  socket.write(request(120, 6));
  await expect(121, 6, { code: 'OK' });
  advance(10_000);
  socket.write(request(110, 7));
  await expect(111, 7, { code: 'SESSION_EXPIRED' });
  await login();
});

test('lost response, prepare on reconnect, replay and conflict detection', async t => {
  const { client } = await open(t);
  const first = await client();
  await first.login();
  const lost = request(200, 2, { key: 'same-key', value: 42, dropOnce: true });
  const closed = once(first.socket, 'close');
  first.socket.write(lost);
  await closed;
  const { socket, expect, login } = await client();
  socket.write(lost);
  await expect(201, 2, { code: 'SESSION_EXPIRED' });
  await login();
  socket.write(lost);
  await expect(201, 2, { code: 'OK', value: 42, revision: 1 });
  socket.write(request(200, 3, { key: 'same-key', value: 42 }));
  await expect(201, 3, { code: 'OK', value: 42, revision: 1 });
  socket.write(request(200, 4, { key: 'same-key', value: 43 }));
  await expect(201, 4, { code: 'KEY_CONFLICT' });
  socket.write(request(200, 5, { key: 'next-key', value: 43 }));
  await expect(201, 5, { code: 'OK', value: 43, revision: 2 });
});

test('reject invalid lengths and non-JSON bodies, accept next connection', async t => {
  const { client } = await open(t);
  for (const bytes of [Buffer.from([11, 0, 0, 0]), Buffer.from([1, 0, 64, 0]), request(100, 1, [])]) {
    const { socket } = await client();
    const closed = once(socket, 'close');
    socket.write(bytes);
    await closed;
  }
  await (await client()).login();
});
