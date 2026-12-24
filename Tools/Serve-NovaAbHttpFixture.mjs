import { appendFileSync, createReadStream, realpathSync, statSync } from 'node:fs';
import { createServer } from 'node:http';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

function readOption(name, fallback) {
  const index = process.argv.indexOf(name);
  return index >= 0 && process.argv[index + 1] ? process.argv[index + 1] : fallback;
}

function singleRange(header, size) {
  const match = /^bytes=(\d*)-(\d*)$/i.exec(header);
  if (!match || (!match[1] && !match[2]) || !size) return null;
  const start = match[1] ? Number(match[1]) : Math.max(0, size - Number(match[2]));
  const end = match[1] && match[2] ? Math.min(size - 1, Number(match[2])) : size - 1;
  return start <= end ? { start, end } : null;
}

export function createFixtureServer(directory, onRequest) {
  const root = realpathSync(directory);
  const rootPrefix = root.endsWith(path.sep) ? root : `${root}${path.sep}`;
  return createServer((request, response) => {
    let status = 200;
    let filePath;
    try {
      if (request.method !== 'GET' && request.method !== 'HEAD') {
        status = 405;
        response.writeHead(status, { Allow: 'GET, HEAD' }).end();
        return;
      }

      const url = new URL(request.url ?? '/', 'http://127.0.0.1');
      const relativePath = decodeURIComponent(url.pathname).replace(/^\/+/, '');
      filePath = path.resolve(root, relativePath);
      if (filePath !== root && !filePath.startsWith(rootPrefix)) {
        status = 403;
        response.writeHead(status).end();
        return;
      }

      if (!realpathSync(filePath).startsWith(rootPrefix)) {
        status = 403;
        response.writeHead(status).end();
        return;
      }
      const file = statSync(filePath);
      if (!file.isFile()) {
        status = 404;
        response.writeHead(status).end();
        return;
      }

      const range = request.method === 'GET' && request.headers.range;
      const part = range && singleRange(range, file.size);
      if (range && !part) {
        status = 416;
        response.writeHead(status, { 'Content-Range': `bytes */${file.size}` }).end();
        return;
      }
      if (part) {
        status = 206;
        response.setHeader('Content-Range', `bytes ${part.start}-${part.end}/${file.size}`);
      }
      response.writeHead(status, {
        'Accept-Ranges': 'bytes',
        'Cache-Control': 'no-store',
        'Content-Length': part ? part.end - part.start + 1 : file.size,
        'Content-Type': 'application/octet-stream',
      });
      if (request.method === 'HEAD') response.end();
      else createReadStream(filePath, part || undefined).on('error', () => response.destroy()).pipe(response);
    } catch (error) {
      status = error?.code === 'ENOENT' ? 404 : 500;
      response.writeHead(status).end();
    } finally {
      const record = {
        at: new Date().toISOString(),
        method: request.method,
        path: request.url,
        range: request.headers.range,
        status,
        file: filePath && path.relative(root, filePath),
      };
      onRequest?.(record);
    }
  });
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const root = path.resolve(readOption('--root', '.'));
  const host = readOption('--host', '127.0.0.1');
  const port = Number(readOption('--port', '28765'));
  const accessLogPath = readOption('--log', '');
  if (!Number.isInteger(port) || port < 1 || port > 65535)
    throw new Error(`Invalid HTTP fixture port: ${port}`);
  const server = createFixtureServer(root, record => {
    const line = `${JSON.stringify(record)}\n`;
    if (accessLogPath) appendFileSync(path.resolve(accessLogPath), line, 'utf8');
    process.stdout.write(line);
  });

  server.listen(port, host, () => {
    process.stdout.write(`${JSON.stringify({ event: 'listening', host, port, root })}\n`);
  });

  function stop() {
    server.close(() => process.exit(0));
  }
  process.on('SIGINT', stop);
  process.on('SIGTERM', stop);
}
