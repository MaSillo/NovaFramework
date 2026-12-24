// Build an isolated validation project. The private test key never leaves this process.
import { execFileSync } from 'node:child_process';
import { generateKeyPairSync, sign, constants } from 'node:crypto';
import { cpSync, existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import assert from 'node:assert/strict';

const root = fileURLToPath(new URL('../../', import.meta.url));
const [editor, destination] = process.argv.slice(2);
if (!editor || !destination) throw Error('Usage: node Tools/AndroidProbe/build.mjs UNITY_EXE NEW_DIRECTORY');
const target = resolve(destination);
assert(!target.toLowerCase().startsWith(resolve(root).toLowerCase() + (process.platform === 'win32' ? '\\' : '/')),
  'Keep the scratch project outside the source project');
assert(!existsSync(target), 'Choose a new destination so the test uses the current source files');
mkdirSync(target);
for (const name of ['Assets', 'ProjectSettings', 'Packages', 'ThirdParty', 'Tools'])
  cpSync(join(root, name), join(target, name), { recursive: true,
    filter: file => !/(^|[\\/])(StreamingAssets(\.meta)?|InitTestScene\d+\.unity(\.meta)?)$/.test(file) });
assert(!existsSync(join(target, 'Assets/NovaValidation')), 'Validation folder already exists');
for (const sub of ['Editor', 'Runtime'])
  cpSync(join(root, 'Tools/AndroidProbe', sub), join(target, 'Assets/NovaValidation', sub), { recursive: true });
const { privateKey, publicKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
writeFileSync(join(target, 'probe-modulus.txt'), Buffer.from(publicKey.export({ format: 'jwk' }).n, 'base64url').toString('base64'));
const output = join(target, 'Builds/AbProbe');
mkdirSync(output, { recursive: true });
execFileSync(editor, ['-batchmode', '-nographics', '-projectPath', target, '-buildTarget', 'Android',
  '-executeMethod', 'BuildNovaProbe.Build', '-quit', '-logFile', join(output, 'build.log')],
  { windowsHide: true, stdio: 'inherit' });

const folder = name => join(output, 'fixture', name);
const read = name => JSON.parse(readFileSync(join(folder(name), 'payload.json'), 'utf8'));
assert.notEqual(read('v1').bundles[0].sha256, read('v2').bundles[0].sha256);
for (const version of ['v1', 'v2', 'corrupt', 'failure', 'invalid']) {
  const dir = folder(version);
  mkdirSync(dir, { recursive: true });
  const m = read(version === 'v2' ? 'v2' : 'v1');
  m.version = version;
  if (version === 'corrupt') {
    const bytes = readFileSync(join(folder('v1'), 'probe.bundle'));
    bytes[bytes.length - 1] ^= 1;
    writeFileSync(join(dir, 'probe.bundle'), bytes);
  }
  if (version === 'failure') assert(!existsSync(join(dir, 'probe.bundle')));
  const payload = Buffer.from(JSON.stringify(m));
  const algorithm = 'RSA-PSS-SHA256';
  const header = Buffer.from('NOVA-BUNDLE-MANIFEST\0v1\0' + algorithm + '\0probe\0');
  const signature = sign('sha256', Buffer.concat([header, payload]), {
    key: privateKey, padding: constants.RSA_PKCS1_PSS_PADDING, saltLength: 32
  });
  if (version === 'invalid') signature[0] ^= 1;
  writeFileSync(join(dir, 'bundle-manifest.json'), JSON.stringify({
    envelopeVersion: 1, keyId: 'probe', algorithm, payloadBase64: payload.toString('base64'),
    signatureBase64: signature.toString('base64')
  }));
}
console.log('APK and fixtures built in ' + output);
