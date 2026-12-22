import assert from 'node:assert/strict';
import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import test from 'node:test';
import { crc32File, PLAYER_RELEASE_ALGORITHM, signatureInput } from './release-publish.mjs';

const toolPath = path.resolve('Tools/NovaRelease/release-publish.mjs');

function cli(args) {
  return spawnSync(process.execPath, [toolPath, ...args], { encoding: 'utf8' });
}

function createFixture({ withContent = false } = {}) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'nova-release-publish-test-'));
  const playerRoot = path.join(root, 'player-output');
  fs.mkdirSync(playerRoot);
  const playerBytes = Buffer.from('nova player fixture', 'utf8');
  const playerFilePath = path.join(playerRoot, 'NovaGame.exe');
  fs.writeFileSync(playerFilePath, playerBytes);
  const manifestPath = path.join(root, 'NovaReleaseManifest.json');
  const manifest = {
    schemaVersion: 1,
    releaseId: 'release-test-01',
    appVersion: '1.0.0',
    contentVersion: 'content-test-01',
    platform: 'StandaloneWindows64',
    buildTarget: 'StandaloneWindows64',
    assetBundlesIncluded: withContent,
    playerFiles: [{
      name: 'NovaGame.exe',
      path: 'NovaGame.exe',
      size: playerBytes.length,
      sha256: crypto.createHash('sha256').update(playerBytes).digest('hex'),
      crc: 0,
    }],
  };
  let contentRoot;
  if (withContent) {
    contentRoot = path.join(root, 'content-output');
    fs.mkdirSync(contentRoot);
    const catalogBytes = Buffer.from('{"contentVersion":"content-test-01"}\n', 'utf8');
    const bundleBytes = Buffer.from('bundle fixture', 'utf8');
    fs.writeFileSync(path.join(contentRoot, 'AssetBundleCatalog.json'), catalogBytes);
    fs.writeFileSync(path.join(contentRoot, 'game.bundle'), bundleBytes);
    manifest.catalogPath = 'AssetBundleCatalog.json';
    manifest.catalogSize = catalogBytes.length;
    manifest.catalogSha256 = crypto.createHash('sha256').update(catalogBytes).digest('hex');
    manifest.bundles = [{ name: 'game.bundle', path: 'game.bundle', size: bundleBytes.length,
      sha256: crypto.createHash('sha256').update(bundleBytes).digest('hex'), crc: 0 }];
    manifest.hotUpdateAssemblies = [];
    manifest.aotMetadataAssemblies = [];
  }
  const manifestBytes = Buffer.from(`${JSON.stringify(manifest, null, 2)}\n`, 'utf8');
  fs.writeFileSync(manifestPath, manifestBytes);

  const { publicKey, privateKey } = crypto.generateKeyPairSync('rsa', {
    modulusLength: 2048,
    publicKeyEncoding: { type: 'spki', format: 'pem' },
    privateKeyEncoding: { type: 'pkcs8', format: 'pem' },
  });
  const keyDir = path.join(root, 'trusted-keys');
  fs.mkdirSync(keyDir);
  const publicKeyPath = path.join(keyDir, 'release-test.pem');
  fs.writeFileSync(publicKeyPath, publicKey);
  const trustedKeysPath = path.join(root, 'trusted-keys.json');
  fs.writeFileSync(trustedKeysPath, JSON.stringify({ schemaVersion: 1, keys: { 'test-key-01': 'trusted-keys/release-test.pem' } }));

  const inputPath = path.join(root, 'manifest.signing-input');
  const prepare = cli(['prepare-signature', '--manifest', manifestPath, '--key-id', 'test-key-01', '--output', inputPath]);
  assert.equal(prepare.status, 0, prepare.stderr);
  const exactInput = signatureInput(manifestBytes, 'test-key-01', PLAYER_RELEASE_ALGORITHM);
  assert.deepEqual(fs.readFileSync(inputPath), exactInput);
  const rawSignaturePath = path.join(root, 'manifest.sig');
  fs.writeFileSync(rawSignaturePath, crypto.sign('sha256', exactInput, {
    key: privateKey,
    padding: crypto.constants.RSA_PKCS1_PSS_PADDING,
    saltLength: 32,
  }));
  const signaturePath = path.join(root, 'NovaReleaseManifest.json.sig.json');
  const writeEnvelope = cli(['write-envelope', '--manifest', manifestPath, '--key-id', 'test-key-01',
    '--raw-signature', rawSignaturePath, '--output', signaturePath]);
  assert.equal(writeEnvelope.status, 0, writeEnvelope.stderr);
  return { root, manifestPath, signaturePath, trustedKeysPath, playerRoot, playerFilePath, contentRoot };
}

test('signature input preserves exact manifest bytes and binds algorithm and keyId', () => {
  const original = Buffer.from('{ "releaseId": "release-01" }\n', 'utf8');
  const input = signatureInput(original, 'key-a');
  const expectedPrefix = Buffer.from('NOVA-PLAYER-RELEASE\0v1\0RSA-PSS-SHA256\0key-a\0', 'utf8');
  assert.deepEqual(input, Buffer.concat([expectedPrefix, original]));
  assert.notDeepEqual(input, signatureInput(original, 'key-b'));
  assert.throws(() => signatureInput(original, 'key-a', 'RSA-PKCS1-SHA256'), /Unsupported signature algorithm/);
});

test('CRC32 matches the standard check value for 123456789', t => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'nova-release-crc-test-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  const input = path.join(root, 'crc-input');
  fs.writeFileSync(input, '123456789');
  assert.equal(crc32File(input), 0xcbf43926);
});

test('valid detached signature verifies and creates a create-only archive', t => {
  const fixture = createFixture();
  t.after(() => fs.rmSync(fixture.root, { recursive: true, force: true }));
  const archiveRoot = path.join(fixture.root, 'archive');
  const args = ['verify-archive', '--manifest', fixture.manifestPath, '--signature', fixture.signaturePath,
    '--trusted-keys', fixture.trustedKeysPath, '--player-root', fixture.playerRoot, '--archive-root', archiveRoot];

  const result = cli(args);
  assert.equal(result.status, 0, result.stderr);
  const archivePath = path.join(archiveRoot, 'release-test-01', 'StandaloneWindows64', 'content-test-01');
  assert.equal(fs.readFileSync(path.join(archivePath, 'player', 'NovaGame.exe'), 'utf8'), 'nova player fixture');
  assert.equal(fs.existsSync(path.join(archivePath, 'release-metadata', path.basename(fixture.signaturePath))), true);
  assert.equal(JSON.parse(fs.readFileSync(path.join(archivePath, 'archive-record.json'), 'utf8')).signatureKeyId, 'test-key-01');

  const duplicate = cli(args);
  assert.notEqual(duplicate.status, 0);
  assert.match(duplicate.stderr, /already exists/);
});

test('single-file Player root archives only the inventoried file', t => {
  const fixture = createFixture();
  t.after(() => fs.rmSync(fixture.root, { recursive: true, force: true }));
  const archiveRoot = path.join(fixture.root, 'single-file-archive');
  const result = cli(['verify-archive', '--manifest', fixture.manifestPath, '--signature', fixture.signaturePath,
    '--trusted-keys', fixture.trustedKeysPath, '--player-root', fixture.playerFilePath, '--archive-root', archiveRoot]);
  assert.equal(result.status, 0, result.stderr);
  const archivePath = path.join(archiveRoot, 'release-test-01', 'StandaloneWindows64', 'content-test-01');
  assert.equal(fs.readFileSync(path.join(archivePath, 'player', 'NovaGame.exe'), 'utf8'), 'nova player fixture');
  assert.equal(fs.existsSync(path.join(archivePath, 'player', 'unlisted-file.txt')), false);
});

test('AssetBundle content inventory is checked and copied into the archive', t => {
  const fixture = createFixture({ withContent: true });
  t.after(() => fs.rmSync(fixture.root, { recursive: true, force: true }));
  const archiveRoot = path.join(fixture.root, 'archive');
  const result = cli(['verify-archive', '--manifest', fixture.manifestPath, '--signature', fixture.signaturePath,
    '--trusted-keys', fixture.trustedKeysPath, '--player-root', fixture.playerRoot,
    '--content-root', fixture.contentRoot, '--archive-root', archiveRoot]);
  assert.equal(result.status, 0, result.stderr);
  const archivePath = path.join(archiveRoot, 'release-test-01', 'StandaloneWindows64', 'content-test-01');
  assert.equal(fs.readFileSync(path.join(archivePath, 'content', 'game.bundle'), 'utf8'), 'bundle fixture');
});

test('tampered manifest is rejected and leaves no release archive', t => {
  const fixture = createFixture();
  t.after(() => fs.rmSync(fixture.root, { recursive: true, force: true }));
  fs.appendFileSync(fixture.manifestPath, ' ');
  const archiveRoot = path.join(fixture.root, 'archive');
  const result = cli(['verify-archive', '--manifest', fixture.manifestPath, '--signature', fixture.signaturePath,
    '--trusted-keys', fixture.trustedKeysPath, '--player-root', fixture.playerRoot, '--archive-root', archiveRoot]);
  assert.notEqual(result.status, 0);
  assert.match(result.stderr, /different manifest bytes/);
  assert.equal(fs.existsSync(path.join(archiveRoot, 'release-test-01')), false);
});

test('invalid signature is rejected cryptographically and leaves no release archive', t => {
  const fixture = createFixture();
  t.after(() => fs.rmSync(fixture.root, { recursive: true, force: true }));
  const envelope = JSON.parse(fs.readFileSync(fixture.signaturePath, 'utf8'));
  const signature = Buffer.from(envelope.signatureBase64, 'base64');
  signature[signature.length - 1] ^= 0x01;
  envelope.signatureBase64 = signature.toString('base64');
  fs.writeFileSync(fixture.signaturePath, `${JSON.stringify(envelope)}\n`);

  const archiveRoot = path.join(fixture.root, 'archive');
  const result = cli(['verify-archive', '--manifest', fixture.manifestPath, '--signature', fixture.signaturePath,
    '--trusted-keys', fixture.trustedKeysPath, '--player-root', fixture.playerRoot, '--archive-root', archiveRoot]);
  assert.notEqual(result.status, 0);
  assert.match(result.stderr, /signature is invalid/);
  assert.equal(fs.existsSync(path.join(archiveRoot, 'release-test-01')), false);
});

test('unsafe Player artifact paths are rejected before archive creation', t => {
  const fixture = createFixture();
  t.after(() => fs.rmSync(fixture.root, { recursive: true, force: true }));
  const manifest = JSON.parse(fs.readFileSync(fixture.manifestPath, 'utf8'));
  manifest.playerFiles[0].path = '../NovaGame.exe';
  fs.writeFileSync(fixture.manifestPath, `${JSON.stringify(manifest)}\n`);
  const archiveRoot = path.join(fixture.root, 'archive');
  const result = cli(['verify-archive', '--manifest', fixture.manifestPath, '--signature', fixture.signaturePath,
    '--trusted-keys', fixture.trustedKeysPath, '--player-root', fixture.playerRoot, '--archive-root', archiveRoot]);
  assert.notEqual(result.status, 0);
  assert.match(result.stderr, /unsafe segment/);
  assert.equal(fs.existsSync(path.join(archiveRoot, 'release-test-01')), false);
});
