// Local-only JSON protocol fixture. Never supply real credentials.
import { createServer } from 'node:net';
import { pathToFileURL } from 'node:url';
import { TextDecoder } from 'node:util';

const header = 12;
const maxLength = 4 * 1024 * 1024;
const decoder = new TextDecoder('utf-8', { fatal: true });

function reply(id, seq, body) {
  const json = Buffer.from(JSON.stringify(body));
  const frame = Buffer.alloc(header + json.length);
  frame.writeInt32LE(frame.length);
  frame.writeUInt32LE(id, 4);
  frame.writeInt32LE(seq, 8);
  json.copy(frame, header);
  return frame;
}

// A TCP chunk may end anywhere and may contain many frames. Never allocate using
// an unchecked length or repeatedly concatenate the whole partial body.
function readFrames(socket, consume) {
  const prefix = Buffer.alloc(4);
  let frame, used = 0;
  socket.on('data', chunk => {
    for (let pos = 0; pos < chunk.length && !socket.destroyed;) {
      if (!frame) {
        const copied = chunk.copy(prefix, used, pos, pos + 4 - used);
        pos += copied;
        used += copied;
        if (used !== 4) return;
        const len = prefix.readInt32LE();
        if (len < header || len > maxLength) return socket.destroy();
        frame = Buffer.alloc(len);
      }
      const copied = chunk.copy(frame, used, pos, pos + frame.length - used);
      pos += copied;
      used += copied;
      if (used !== frame.length) return;
      let body;
      try { body = JSON.parse(decoder.decode(frame.subarray(header))); }
      catch { return socket.destroy(); }
      if (!body || typeof body !== 'object' || Array.isArray(body)) return socket.destroy();
      consume(frame.readUInt32LE(4), frame.readInt32LE(8), body);
      frame = undefined;
      used = 0;
    }
  });
}

export function createFixture({ now = Date.now } = {}) {
  const results = new Map();
  let revision = 0;
  return createServer(socket => {
    socket.on('error', () => socket.destroy());
    socket.setTimeout(90_000, () => socket.destroy());
    let expiresAt = 0;
    readFrames(socket, (id, seq, body) => {
      if (seq === 0) return; // One-way messages never create a response.
      const send = (code, fields = {}) => {
        if (!socket.write(reply(id + 1, seq, { code, ...fields }))) socket.pause();
      };
      if (![100, 110, 120, 200].includes(id)) {
        socket.write(reply(999, seq, { code: 'UNKNOWN_MESSAGE' }));
        return;
      }
      if (id === 100) {
        expiresAt = 0;
        if (body.client !== 'local') return send('BAD_CLIENT');
        expiresAt = now() + 60_000;
        return send('OK', { ttlSeconds: 60 });
      }
      if (now() >= expiresAt) return send('SESSION_EXPIRED');
      if (id === 110) {
        expiresAt = now() + 60_000;
        return send('OK', { ttlSeconds: 60 });
      }
      if (id === 120) return send('OK');
      const { key, value } = body;
      if (typeof key !== 'string' || !/^[a-zA-Z0-9_-]{1,64}$/.test(key) ||
          !Number.isInteger(value) || value < -2147483648 || value > 2147483647)
        return send('BAD_REQUEST');
      const existing = results.get(key);
      if (existing) return existing.value === value
        ? send('OK', existing)
        : send('KEY_CONFLICT');
      if (results.size >= 1024) return send('FIXTURE_FULL');
      const saved = { value, revision: ++revision };
      results.set(key, saved);
      // Reconnect, prepare and replay the same key to retrieve the saved result.
      if (body.dropOnce === true) return socket.destroy();
      send('OK', saved);
    });
    socket.on('drain', () => socket.resume());
  });
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const port = Number(process.argv[2] ?? 17777);
  if (!Number.isInteger(port) || port < 1 || port > 65535) throw new Error('Expected port 1..65535');
  createFixture().listen(port, '127.0.0.1', () => console.log('Nova JSON TCP fixture on 127.0.0.1:' + port));
}
