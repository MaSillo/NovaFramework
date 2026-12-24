#!/usr/bin/env node
import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const PLAYER_RELEASE_ALGORITHM = 'RSA-PSS-SHA256';
const PLAYER_RELEASE_DOMAIN = 'NOVA-PLAYER-RELEASE\0v1\0';
const RELEASE_ENVELOPE_SCHEMA = 1;

function fail(message) {
  throw new Error(message);
}

function readJson(filePath, label) {
  try {
    return JSON.parse(fs.readFileSync(filePath, 'utf8'));
  } catch (error) {
    fail(`${label} could not be read as JSON: ${error.message}`);
  }
}

function sha256Bytes(bytes) {
  return crypto.createHash('sha256').update(bytes).digest('hex');
}

export function signatureInput(manifestBytes, keyId, algorithm = PLAYER_RELEASE_ALGORITHM) {
  if (!keyId || /[\0\r\n]/.test(keyId)) fail('keyId is empty or contains a control character.');
  if (algorithm !== PLAYER_RELEASE_ALGORITHM) fail(`Unsupported signature algorithm '${algorithm}'.`);
  const prefix = Buffer.from(`${PLAYER_RELEASE_DOMAIN}${algorithm}\0${keyId}\0`, 'utf8');
  return Buffer.concat([prefix, manifestBytes]);
}

function parseArgs(argv) {
  if (argv.length === 0 || argv.includes('--help') || argv.includes('-h')) return { command: 'help' };
  const command = argv[0];
  const values = new Map();
  for (let i = 1; i < argv.length; i++) {
    const token = argv[i];
    if (!token.startsWith('--')) fail(`Unexpected positional argument '${token}'.`);
    const name = token.slice(2);
    if (name === 'include') {
      const includes = values.get(name) ?? [];
      if (!argv[i + 1] || argv[i + 1].startsWith('--')) fail('--include requires a file or directory path.');
      includes.push(argv[++i]);
      values.set(name, includes);
      continue;
    }
    if (!argv[i + 1] || argv[i + 1].startsWith('--')) fail(`--${name} requires a value.`);
    if (values.has(name)) fail(`--${name} was supplied more than once.`);
    values.set(name, argv[++i]);
  }
  return { command, values };
}

function required(options, name) {
  const value = options.values.get(name);
  if (!value) fail(`Missing required option --${name}.`);
  return value;
}

function atomicWriteNew(filePath, bytes) {
  fs.mkdirSync(path.dirname(path.resolve(filePath)), { recursive: true });
  fs.writeFileSync(filePath, bytes, { flag: 'wx' });
}

function writeSignatureEnvelope(manifestPath, signaturePath, keyId, outputPath) {
  const manifestBytes = fs.readFileSync(manifestPath);
  const signature = fs.readFileSync(signaturePath);
  if (signature.length === 0) fail('Detached signature file is empty.');
  const envelope = {
    schemaVersion: RELEASE_ENVELOPE_SCHEMA,
    keyId,
    algorithm: PLAYER_RELEASE_ALGORITHM,
    manifestSha256: sha256Bytes(manifestBytes),
    signatureBase64: signature.toString('base64'),
  };
  atomicWriteNew(outputPath, Buffer.from(`${JSON.stringify(envelope, null, 2)}\n`, 'utf8'));
  return envelope;
}

function normalizeRelativeArtifactPath(value, label) {
  if (typeof value !== 'string' || value.length === 0) fail(`${label} has an empty path.`);
  if (value.includes('\\') || value.includes('\0') || value.startsWith('/') || /^[A-Za-z]:/.test(value))
    fail(`${label} path must be a normalized relative path using forward slashes.`);
  const segments = value.split('/');
  if (segments.some(segment => segment === '' || segment === '.' || segment === '..'))
    fail(`${label} path contains an unsafe segment.`);
  return segments.join('/');
}

function isWithin(root, candidate) {
  const relative = path.relative(root, candidate);
  return relative === '' || (!relative.startsWith(`..${path.sep}`) && relative !== '..' && !path.isAbsolute(relative));
}

function resolveArtifactPath(rootPath, relativePath, label) {
  const root = fs.realpathSync(rootPath);
  const normalized = normalizeRelativeArtifactPath(relativePath, label);
  const candidate = path.resolve(root, ...normalized.split('/'));
  if (!isWithin(root, candidate)) fail(`${label} resolves outside its artifact root.`);
  if (!fs.existsSync(candidate)) fail(`${label} is missing: ${normalized}`);
  const actual = fs.realpathSync(candidate);
  if (!isWithin(root, actual)) fail(`${label} resolves through a link outside its artifact root.`);
  const stat = fs.statSync(actual);
  if (!stat.isFile()) fail(`${label} is not a regular file: ${normalized}`);
  return actual;
}

export function crc32File(filePath) {
  const table = crc32File.table ??= (() => {
    const result = new Uint32Array(256);
    for (let i = 0; i < 256; i++) {
      let value = i;
      for (let bit = 0; bit < 8; bit++) value = (value >>> 1) ^ ((value & 1) ? 0xedb88320 : 0);
      result[i] = value >>> 0;
    }
    return result;
  })();
  let crc = 0xffffffff;
  const buffer = Buffer.alloc(64 * 1024);
  const fd = fs.openSync(filePath, 'r');
  try {
    let read;
    while ((read = fs.readSync(fd, buffer, 0, buffer.length, null)) > 0)
      for (let i = 0; i < read; i++) crc = table[(crc ^ buffer[i]) & 0xff] ^ (crc >>> 8);
  } finally {
    fs.closeSync(fd);
  }
  return (crc ^ 0xffffffff) >>> 0;
}

function verifyArtifact(rootPath, artifact, label) {
  if (!artifact || typeof artifact !== 'object') fail(`${label} entry is missing.`);
  const filePath = resolveArtifactPath(rootPath, artifact.path, label);
  const stat = fs.statSync(filePath);
  if (!Number.isSafeInteger(artifact.size) || artifact.size <= 0 || stat.size !== artifact.size)
    fail(`${label} size mismatch for '${artifact.path}'.`);
  if (typeof artifact.sha256 !== 'string' || !/^[0-9a-f]{64}$/i.test(artifact.sha256))
    fail(`${label} has an invalid SHA-256 for '${artifact.path}'.`);
  const actualSha = sha256Bytes(fs.readFileSync(filePath));
  if (actualSha.toLowerCase() !== artifact.sha256.toLowerCase())
    fail(`${label} SHA-256 mismatch for '${artifact.path}'.`);
  if (artifact.crc !== undefined && artifact.crc !== 0) {
    if (!Number.isSafeInteger(artifact.crc) || artifact.crc < 0 || artifact.crc > 0xffffffff)
      fail(`${label} has an invalid CRC32 for '${artifact.path}'.`);
    if (crc32File(filePath) !== artifact.crc) fail(`${label} CRC32 mismatch for '${artifact.path}'.`);
  }
  return filePath;
}

function verifyArtifactArray(rootPath, artifacts, label) {
  if (!Array.isArray(artifacts)) fail(`${label} must be an array.`);
  const seen = new Set();
  for (const artifact of artifacts) {
    const normalized = normalizeRelativeArtifactPath(artifact?.path, label).toLowerCase();
    if (seen.has(normalized)) fail(`${label} contains a duplicate path '${artifact.path}'.`);
    seen.add(normalized);
    verifyArtifact(rootPath, artifact, label);
  }
}

function verifyManifestInventory(manifestPath, playerRootPath, contentRootPath) {
  const manifest = readJson(manifestPath, 'Player release manifest');
  if (manifest.schemaVersion !== 1) fail(`Unsupported Player release manifest schemaVersion '${manifest.schemaVersion}'.`);
  for (const field of ['releaseId', 'appVersion', 'contentVersion', 'platform', 'buildTarget'])
    if (typeof manifest[field] !== 'string' || manifest[field].trim().length === 0)
      fail(`Player release manifest field '${field}' is required.`);
  if (manifest.platform !== manifest.buildTarget) fail('Player release manifest platform and buildTarget do not match.');
  const playerRootIsFile = fs.statSync(playerRootPath).isFile();
  const playerInventoryRoot = playerRootIsFile ? path.dirname(playerRootPath) : playerRootPath;
  if (playerRootIsFile && manifest.playerFiles?.length !== 1)
    fail('A file Player root must have exactly one inventoried Player file.');
  if (playerRootIsFile && normalizeRelativeArtifactPath(manifest.playerFiles[0]?.path, 'playerFiles') !== path.basename(playerRootPath))
    fail('A file Player root must match the single inventoried Player file name.');
  verifyArtifactArray(playerInventoryRoot, manifest.playerFiles, 'playerFiles');
  if (manifest.playerFiles.length === 0) fail('Player release manifest does not inventory any Player files.');

  const hasContentArtifacts = manifest.assetBundlesIncluded === true;
  if (hasContentArtifacts && !contentRootPath)
    fail('This release includes AssetBundles. Supply --content-root to verify the Catalog and content files.');
  if (!hasContentArtifacts && (manifest.bundles?.length || manifest.hotUpdateAssemblies?.length || manifest.aotMetadataAssemblies?.length))
    fail('Release manifest has content artifacts while assetBundlesIncluded is false.');
  if (hasContentArtifacts) {
    if (!manifest.catalogPath || !Number.isSafeInteger(manifest.catalogSize) || manifest.catalogSize <= 0 ||
        !/^[0-9a-f]{64}$/i.test(manifest.catalogSha256 ?? '')) fail('Release manifest Catalog inventory is incomplete.');
    verifyArtifact(contentRootPath,
      { path: manifest.catalogPath, size: manifest.catalogSize, sha256: manifest.catalogSha256 }, 'catalog');
    verifyArtifactArray(contentRootPath, manifest.bundles, 'bundles');
    verifyArtifactArray(contentRootPath, manifest.hotUpdateAssemblies, 'hotUpdateAssemblies');
    verifyArtifactArray(contentRootPath, manifest.aotMetadataAssemblies, 'aotMetadataAssemblies');
  }
  return manifest;
}

function verifyDetachedSignature(manifestPath, signatureEnvelopePath, trustedKeysPath) {
  const manifestBytes = fs.readFileSync(manifestPath);
  const envelope = readJson(signatureEnvelopePath, 'Detached signature envelope');
  if (envelope.schemaVersion !== RELEASE_ENVELOPE_SCHEMA) fail(`Unsupported detached signature schemaVersion '${envelope.schemaVersion}'.`);
  if (envelope.algorithm !== PLAYER_RELEASE_ALGORITHM) fail(`Unsupported detached signature algorithm '${envelope.algorithm}'.`);
  if (typeof envelope.keyId !== 'string' || envelope.keyId.length === 0) fail('Detached signature keyId is missing.');
  if (envelope.manifestSha256 !== sha256Bytes(manifestBytes)) fail('Detached signature envelope refers to different manifest bytes.');
  if (typeof envelope.signatureBase64 !== 'string' || !/^(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$/.test(envelope.signatureBase64))
    fail('Detached signature is not valid Base64.');
  const signature = Buffer.from(envelope.signatureBase64, 'base64');
  if (signature.length === 0 || signature.toString('base64') !== envelope.signatureBase64)
    fail('Detached signature is empty or non-canonical Base64.');

  const trusted = readJson(trustedKeysPath, 'Trusted public-key map');
  if (trusted.schemaVersion !== 1 || !trusted.keys || typeof trusted.keys !== 'object')
    fail('Trusted public-key map must have schemaVersion 1 and a keys object.');
  const configuredKeyPath = trusted.keys[envelope.keyId];
  if (typeof configuredKeyPath !== 'string' || configuredKeyPath.length === 0)
    fail(`keyId '${envelope.keyId}' is not present in the trusted public-key map.`);
  const publicKeyPath = path.resolve(path.dirname(path.resolve(trustedKeysPath)), configuredKeyPath);
  const publicKey = crypto.createPublicKey(fs.readFileSync(publicKeyPath));
  if (publicKey.asymmetricKeyType !== 'rsa' || (publicKey.asymmetricKeyDetails?.modulusLength ?? 0) < 2048)
    fail(`Trusted release key '${envelope.keyId}' must be an RSA key of at least 2048 bits.`);
  const input = signatureInput(manifestBytes, envelope.keyId, envelope.algorithm);
  const valid = crypto.verify('sha256', input, {
    key: publicKey,
    padding: crypto.constants.RSA_PKCS1_PSS_PADDING,
    saltLength: 32,
  }, signature);
  if (!valid) fail('Detached RSA-PSS-SHA256 signature is invalid.');
  return { keyId: envelope.keyId, manifestSha256: sha256Bytes(manifestBytes) };
}

function validateSegment(value, label) {
  if (typeof value !== 'string' || !/^[A-Za-z0-9][A-Za-z0-9._+-]{0,127}$/.test(value) || value === '.' || value === '..')
    fail(`${label} is not safe as an archive directory name.`);
  return value;
}

function walkFiles(rootPath) {
  const result = [];
  function visit(directory, relative = '') {
    for (const entry of fs.readdirSync(directory, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name, 'en'))) {
      const filePath = path.join(directory, entry.name);
      const rel = relative ? `${relative}/${entry.name}` : entry.name;
      if (entry.isSymbolicLink()) fail(`Archive input contains a symbolic link: ${filePath}`);
      if (entry.isDirectory()) visit(filePath, rel);
      else if (entry.isFile()) result.push({ path: rel, size: fs.statSync(filePath).size, sha256: sha256Bytes(fs.readFileSync(filePath)) });
      else fail(`Archive input contains an unsupported file type: ${filePath}`);
    }
  }
  visit(rootPath);
  return result;
}

function copyInput(sourcePath, destinationPath) {
  const stat = fs.lstatSync(sourcePath);
  if (stat.isSymbolicLink()) fail(`Archive input is a symbolic link: ${sourcePath}`);
  if (stat.isDirectory()) {
    fs.mkdirSync(destinationPath, { recursive: true });
    for (const entry of fs.readdirSync(sourcePath))
      copyInput(path.join(sourcePath, entry), path.join(destinationPath, entry));
  } else if (stat.isFile()) {
    fs.mkdirSync(path.dirname(destinationPath), { recursive: true });
    fs.copyFileSync(sourcePath, destinationPath, fs.constants.COPYFILE_EXCL);
  } else fail(`Unsupported archive input type: ${sourcePath}`);
}

function archiveRelease(options) {
  const manifestPath = path.resolve(required(options, 'manifest'));
  const signaturePath = path.resolve(required(options, 'signature'));
  const trustedKeysPath = path.resolve(required(options, 'trusted-keys'));
  const playerRootPath = path.resolve(required(options, 'player-root'));
  const contentRootValue = options.values.get('content-root');
  const contentRootPath = contentRootValue ? path.resolve(contentRootValue) : undefined;
  const archiveRoot = path.resolve(required(options, 'archive-root'));

  const manifest = verifyManifestInventory(manifestPath, playerRootPath, contentRootPath);
  const signature = verifyDetachedSignature(manifestPath, signaturePath, trustedKeysPath);
  const releaseId = validateSegment(manifest.releaseId, 'releaseId');
  const buildTarget = validateSegment(manifest.buildTarget, 'buildTarget');
  const contentVersion = validateSegment(manifest.contentVersion, 'contentVersion');
  const finalPath = path.resolve(archiveRoot, releaseId, buildTarget, contentVersion);

  const includePaths = options.values.get('include') ?? [];
  const sourcePaths = [manifestPath, signaturePath, playerRootPath, ...(contentRootPath ? [contentRootPath] : []), ...includePaths]
    .map(source => path.resolve(source));
  for (const source of sourcePaths) {
    if (!fs.existsSync(source)) fail(`Archive source does not exist: ${source}`);
    const existingSource = fs.existsSync(source) ? fs.realpathSync(source) : source;
    if (isWithin(existingSource, finalPath) || isWithin(finalPath, existingSource))
      fail(`Archive destination and source overlap: '${finalPath}' and '${source}'.`);
  }
  if (fs.existsSync(finalPath)) fail(`Release archive already exists and will not be overwritten: ${finalPath}`);

  fs.mkdirSync(path.dirname(finalPath), { recursive: true });
  const stagingPath = path.join(path.dirname(finalPath), `.staging-${process.pid}-${crypto.randomBytes(8).toString('hex')}`);
  fs.mkdirSync(stagingPath, { recursive: true });
  try {
    const playerIsDirectory = fs.statSync(playerRootPath).isDirectory();
    copyInput(playerRootPath, path.join(stagingPath, 'player', playerIsDirectory ? '' : path.basename(playerRootPath)));
    fs.mkdirSync(path.join(stagingPath, 'release-metadata'), { recursive: true });
    copyInput(manifestPath, path.join(stagingPath, 'release-metadata', path.basename(manifestPath)));
    copyInput(signaturePath, path.join(stagingPath, 'release-metadata', path.basename(signaturePath)));
    if (contentRootPath) copyInput(contentRootPath, path.join(stagingPath, 'content'));

    const includes = includePaths;
    if (includes.length > 0) {
      fs.mkdirSync(path.join(stagingPath, 'evidence'), { recursive: true });
      const seen = new Set();
      for (const input of includes) {
        const source = path.resolve(input);
        if (!fs.existsSync(source)) fail(`Evidence input does not exist: ${source}`);
        const name = path.basename(source);
        if (seen.has(name.toLowerCase())) fail(`Evidence inputs contain a duplicate name '${name}'.`);
        seen.add(name.toLowerCase());
        copyInput(source, path.join(stagingPath, 'evidence', name));
      }
    }

    const stagedManifestPath = path.join(stagingPath, 'release-metadata', path.basename(manifestPath));
    const stagedSignaturePath = path.join(stagingPath, 'release-metadata', path.basename(signaturePath));
    verifyManifestInventory(stagedManifestPath, path.join(stagingPath, 'player'),
      contentRootPath ? path.join(stagingPath, 'content') : undefined);
    verifyDetachedSignature(stagedManifestPath, stagedSignaturePath, trustedKeysPath);

    const files = walkFiles(stagingPath);
    const record = {
      schemaVersion: 1,
      releaseId: manifest.releaseId,
      buildTarget: manifest.buildTarget,
      contentVersion: manifest.contentVersion,
      manifestSha256: signature.manifestSha256,
      signatureKeyId: signature.keyId,
      manifestFile: path.basename(manifestPath),
      signatureFile: path.basename(signaturePath),
      createdAtUtc: new Date().toISOString(),
      files,
    };
    fs.writeFileSync(path.join(stagingPath, 'archive-record.json'), `${JSON.stringify(record, null, 2)}\n`, { flag: 'wx' });
    const lockPath = `${finalPath}.publish-lock`;
    let lockFd;
    try {
      lockFd = fs.openSync(lockPath, 'wx');
    } catch (error) {
      if (error.code === 'EEXIST') fail(`Release archive is already being published: ${finalPath}`);
      throw error;
    }
    try {
      if (fs.existsSync(finalPath)) fail(`Release archive appeared while staging and will not be overwritten: ${finalPath}`);
      fs.renameSync(stagingPath, finalPath);
    } finally {
      fs.closeSync(lockFd);
      fs.rmSync(lockPath, { force: true });
    }
    return { archivePath: finalPath, fileCount: files.length, manifestSha256: signature.manifestSha256, keyId: signature.keyId };
  } catch (error) {
    fs.rmSync(stagingPath, { recursive: true, force: true });
    throw error;
  }
}

// Revalidate archived bytes, including the signed inventory. Never trust an
// unsigned archive-record.json as a list of files to distribute.
function readRelease(archive, trustedKeys) {
  const record = readJson(path.join(archive, 'archive-record.json'), 'Archive record');
  const metadata = path.join(archive, 'release-metadata');
  for (const field of ['manifestFile', 'signatureFile']) {
    const name = normalizeRelativeArtifactPath(record[field], field);
    if (name.includes('/')) fail('Expected a metadata file name.');
  }
  const manifestFile = resolveArtifactPath(metadata, record.manifestFile, 'manifestFile');
  const signatureFile = resolveArtifactPath(metadata, record.signatureFile, 'signatureFile');
  const signature = verifyDetachedSignature(manifestFile, signatureFile, trustedKeys);
  const m = verifyManifestInventory(manifestFile, path.join(archive, 'player'), path.join(archive, 'content'));
  if (record.schemaVersion !== 1 || record.signatureKeyId !== signature.keyId ||
      record.manifestSha256 !== signature.manifestSha256 ||
      ['releaseId', 'buildTarget', 'contentVersion'].some(k => record[k] !== m[k]))
    fail('Archive record disagrees with the signed release.');
  if (m.developmentBuild === true) fail('Cannot promote a development build.');
  const prefix = ['releaseId', 'buildTarget', 'contentVersion'].map(k => validateSegment(m[k], k)).join('/');
  const files = [];
  const publish = (dir, item) => {
    const name = dir + '/' + normalizeRelativeArtifactPath(item.path, 'release');
    files.push({ path: name, size: item.size, sha256: item.sha256 });
  };
  for (const entry of m.playerFiles) publish('player', entry);
  if (m.assetBundlesIncluded) {
    publish('content', { path: m.catalogPath, size: m.catalogSize, sha256: m.catalogSha256 });
    for (const entry of [...m.bundles, ...m.hotUpdateAssemblies, ...m.aotMetadataAssemblies]) publish('content', entry);
  }
  if (new Set(files.map(f => f.path.toLowerCase())).size !== files.length) fail('Duplicate release file path.');
  return { prefix, platform: m.platform, appVersion: m.appVersion, contentVersion: m.contentVersion,
    manifestSha256: signature.manifestSha256, keyId: signature.keyId, files };
}

function planRollout(options) {
  const keys = required(options, 'trusted-keys');
  const channel = validateSegment(required(options, 'channel'), 'channel');
  const share = required(options, 'percent');
  if (!/^\d{1,3}$/.test(share)) fail('Expected an integer percent.');
  const percent = Number(share);
  if (!Number.isInteger(percent) || percent < 0 || percent > 100) fail('Expected percent from 0 to 100.');
  const candidate = readRelease(required(options, 'candidate'), keys);
  const previous = options.values.has('previous') ? readRelease(required(options, 'previous'), keys) : null;
  if (!previous && percent !== 100) fail('A previous release is required for staged rollout or rollback.');
  if (previous && (candidate.platform !== previous.platform || candidate.appVersion !== previous.appVersion))
    fail('Rollout requires the same platform and app version.');
  if (previous && candidate.contentVersion === previous.contentVersion)
    fail('Publish changed content under a different content version.');
  return { schemaVersion: 1, channel, candidatePercent: percent, previousPercent: 100 - percent,
    candidate, previous };
}

function printHelp() {
  process.stdout.write('  plan-rollout --candidate <archive> [--previous <archive>] --trusted-keys <json> --channel <id> --percent <0..100> --output <new file>\n');
  process.stdout.write(`Nova release publishing helper\n\nCommands\n  prepare-signature --manifest <path> --key-id <id> --output <path>\n  write-envelope --manifest <path> --key-id <id> --raw-signature <path> --output <path>\n  verify-archive --manifest <path> --signature <path> --trusted-keys <json> --player-root <path> --archive-root <path> [--content-root <path>] [--include <path> ...]\n\nThe signing input is the exact manifest bytes prefixed with NOVA-PLAYER-RELEASE\0v1\0, algorithm, and keyId. The private key is never accepted by this tool.\n`);
}

export function run(argv) {
  const options = parseArgs(argv);
  if (options.command === 'help') return printHelp();
  if (options.command === 'plan-rollout') {
    const plan = planRollout(options);
    atomicWriteNew(required(options, 'output'), JSON.stringify(plan, null, 2) + '\n');
    return;
  }
  if (options.command === 'prepare-signature') {
    const manifestBytes = fs.readFileSync(required(options, 'manifest'));
    const input = signatureInput(manifestBytes, required(options, 'key-id'));
    const output = required(options, 'output');
    atomicWriteNew(output, input);
    process.stdout.write(`${JSON.stringify({ output: path.resolve(output), signingInputSha256: sha256Bytes(input), manifestSha256: sha256Bytes(manifestBytes) })}\n`);
    return;
  }
  if (options.command === 'write-envelope') {
    const result = writeSignatureEnvelope(required(options, 'manifest'), required(options, 'raw-signature'),
      required(options, 'key-id'), required(options, 'output'));
    process.stdout.write(`${JSON.stringify({ output: path.resolve(required(options, 'output')), keyId: result.keyId, manifestSha256: result.manifestSha256 })}\n`);
    return;
  }
  if (options.command === 'verify-archive') {
    process.stdout.write(`${JSON.stringify(archiveRelease(options), null, 2)}\n`);
    return;
  }
  fail(`Unknown command '${options.command}'.`);
}

const invokedPath = process.argv[1] ? path.resolve(process.argv[1]) : '';
if (invokedPath === fileURLToPath(import.meta.url)) {
  try {
    run(process.argv.slice(2));
  } catch (error) {
    process.stderr.write(`[nova-release] ${error.message}\n`);
    process.exitCode = 1;
  }
}
