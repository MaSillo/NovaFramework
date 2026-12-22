import { appendFileSync, createReadStream, statSync } from 'node:fs';
import { createServer } from 'node:http';
import path from 'node:path';

function readOption(name, fallback) {
  const index = process.argv.indexOf(name);
  return index >= 0 && process.argv[index + 1] ? process.argv[index + 1] : fallback;
}

const root = path.resolve(readOption('--root', '.'));
const host = readOption('--host', '127.0.0.1');
const port = Number(readOption('--port', '28765'));
const accessLogPath = readOption('--log', '');
if (!Number.isInteger(port) || port < 1 || port > 65535) {
  throw new Error(`Invalid HTTP fixture port: ${port}`);
}

const rootPrefix = root.endsWith(path.sep) ? root : `${root}${path.sep}`;
const server = createServer((request, response) => {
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

    const file = statSync(filePath);
    if (!file.isFile()) {
      status = 404;
      response.writeHead(status).end();
      return;
    }

    response.writeHead(status, {
      'Cache-Control': 'no-store',
      'Content-Length': file.size,
      'Content-Type': 'application/octet-stream',
    });
    if (request.method === 'HEAD') response.end();
    else createReadStream(filePath).pipe(response);
  } catch (error) {
    status = error?.code === 'ENOENT' ? 404 : 500;
    response.writeHead(status).end();
  } finally {
    const record = {
      at: new Date().toISOString(),
      method: request.method,
      path: request.url,
      status,
      file: filePath && path.relative(root, filePath),
    };
    const line = `${JSON.stringify(record)}\n`;
    if (accessLogPath) appendFileSync(path.resolve(accessLogPath), line, 'utf8');
    process.stdout.write(line);
  }
});

server.listen(port, host, () => {
  process.stdout.write(`${JSON.stringify({ event: 'listening', host, port, root })}\n`);
});

function stop() {
  server.close(() => process.exit(0));
}
process.on('SIGINT', stop);
process.on('SIGTERM', stop);
