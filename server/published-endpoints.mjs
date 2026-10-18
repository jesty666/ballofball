import { chmodSync, mkdirSync, readFileSync, renameSync, statSync, writeFileSync } from 'node:fs';
import { isIP } from 'node:net';
import { dirname, resolve } from 'node:path';

const identityKeys = ['birthtimeMs', 'dev', 'ino'];
const maxEndpoints = 256;

function validIdentity(value) {
  return value !== null && typeof value === 'object' && !Array.isArray(value) &&
    Object.keys(value).sort().join(',') === identityKeys.join(',') &&
    Number.isSafeInteger(value.dev) && value.dev >= 0 &&
    Number.isSafeInteger(value.ino) && value.ino > 0 &&
    Number.isFinite(value.birthtimeMs) && value.birthtimeMs > 0;
}

function validEndpoint(value) {
  if (typeof value !== 'string' || value.length > 256) return false;
  // Match the controller's exact spelling, including an explicit :80 or an
  // expanded IPv6 literal; URL.origin would normalize either and lose aliases.
  const match = /^http:\/\/(?:\[([0-9a-fA-F:.]+)\]|([0-9.]+)):([1-9][0-9]{0,4})$/.exec(value);
  return !!match && (match[1] ? isIP(match[1]) === 6 : isIP(match[2]) === 4) && Number(match[3]) <= 65535;
}

export function captureDatabaseIdentity(directory) {
  const info = statSync(directory);
  const identity = { dev: info.dev, ino: info.ino, birthtimeMs: info.birthtimeMs };
  if (!info.isDirectory() || !validIdentity(identity)) throw new Error('Cannot identify the local business database directory.');
  return identity;
}

// Only the controller's protected record can supply aliases. In particular,
// never promote a previous Resources URL or a user preference into this list.
export function selectPublishedEndpoints(previous, databaseIdentity, businessEndpoint) {
  if (!validIdentity(databaseIdentity) || !validEndpoint(businessEndpoint)) throw new Error('Invalid published endpoint identity.');
  const sameDatabase = previous?.schemaVersion === 1 && validIdentity(previous.databaseIdentity) &&
    identityKeys.every(key => previous.databaseIdentity[key] === databaseIdentity[key]);
  const validHistory = sameDatabase && Array.isArray(previous.endpoints) && previous.endpoints.length <= maxEndpoints &&
    previous.endpoints.every(validEndpoint);
  const endpoints = validHistory ? [...new Set(previous.endpoints)] : [];
  if (!endpoints.includes(businessEndpoint)) endpoints.push(businessEndpoint);
  // Bounded local metadata; retain the most recently published endpoints.
  if (endpoints.length > maxEndpoints) endpoints.splice(0, endpoints.length - maxEndpoints);
  return {
    record: { schemaVersion: 1, databaseIdentity: { ...databaseIdentity }, endpoints },
    resource: { businessEndpoint, trustedPreviousEndpoints: endpoints.filter(value => value !== businessEndpoint) },
  };
}

function atomicJson(path, value) {
  mkdirSync(dirname(path), { recursive: true });
  const temporary = `${path}.${process.pid}.tmp`;
  writeFileSync(temporary, `${JSON.stringify(value, null, 2)}\n`, { mode: 0o600 });
  chmodSync(temporary, 0o600);
  renameSync(temporary, path);
  chmodSync(path, 0o600);
}

export function writePublishedDevelopmentEndpoint(dataRoot, resourcePath, businessEndpoint, localDatabase = true) {
  if (!validEndpoint(businessEndpoint)) throw new Error('Invalid published endpoint.');
  const historyPath = resolve(dataRoot, 'published-endpoints.json');
  if (!localDatabase) {
    // DATABASE_URL is not identified by an old, possibly unused local directory.
    const next = { record: { schemaVersion: 1, databaseIdentity: null, endpoints: [] },
      resource: { businessEndpoint, trustedPreviousEndpoints: [] } };
    atomicJson(resourcePath, next.resource);
    atomicJson(historyPath, next.record);
    return next;
  }
  const databaseIdentity = captureDatabaseIdentity(resolve(dataRoot, 'business'));
  let previous;
  try { previous = JSON.parse(readFileSync(historyPath, 'utf8')); }
  catch (error) { if (error.code !== 'ENOENT' && !(error instanceof SyntaxError)) throw error; }
  const next = selectPublishedEndpoints(previous, databaseIdentity, businessEndpoint);
  // A crash between these two atomic renames can forget a newly published URL,
  // but cannot make an un-published or unrelated database URL trusted.
  atomicJson(resourcePath, next.resource);
  atomicJson(historyPath, next.record);
  return next;
}
