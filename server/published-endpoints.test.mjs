import assert from 'node:assert/strict';
import { mkdtempSync, mkdirSync, readFileSync, renameSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { captureDatabaseIdentity, selectPublishedEndpoints, writePublishedDevelopmentEndpoint } from './published-endpoints.mjs';

const oldEndpoint = 'http://[240e:460:8070:3f2f:7:c2a0:f3c:7051]:7080';
const currentEndpoint = 'http://[2409:8a38:80a0:c8a0:c3e:f34a:be59:4deb]:7080';
const thirdEndpoint = 'http://[2001:db8::3]:7080';
const identity = { dev: 1, ino: 2, birthtimeMs: 3.25 };

test('same database retains exact published endpoints across switches and is idempotent', () => {
  const first = selectPublishedEndpoints(undefined, identity, oldEndpoint);
  assert.deepEqual(first.resource, { businessEndpoint: oldEndpoint, trustedPreviousEndpoints: [] });
  const second = selectPublishedEndpoints(first.record, identity, currentEndpoint);
  assert.deepEqual(second.resource.trustedPreviousEndpoints, [oldEndpoint]);
  assert.deepEqual(selectPublishedEndpoints(second.record, identity, currentEndpoint), second);
  const third = selectPublishedEndpoints(second.record, identity, thirdEndpoint);
  assert.deepEqual(third.resource.trustedPreviousEndpoints, [oldEndpoint, currentEndpoint]);
  const back = selectPublishedEndpoints(third.record, identity, oldEndpoint);
  assert.deepEqual(back.resource.trustedPreviousEndpoints, [currentEndpoint, thirdEndpoint]);
  assert.equal(back.record.endpoints.length, 3);
  for (const endpoint of ['http://127.0.0.1:80', 'http://[2001:0db8:0000:0000:0000:0000:0000:0001]:80'])
    assert.equal(selectPublishedEndpoints(undefined, identity, endpoint).resource.businessEndpoint, endpoint);
});

test('different or unknown database/history cannot inherit aliases', () => {
  const previous = selectPublishedEndpoints(undefined, identity, oldEndpoint).record;
  for (const field of ['dev', 'ino', 'birthtimeMs']) {
    const changed = { ...identity, [field]: identity[field] + 1 };
    assert.deepEqual(selectPublishedEndpoints(previous, changed, currentEndpoint).resource.trustedPreviousEndpoints, []);
  }
  for (const invalid of [null, {}, { ...previous, schemaVersion: 2 }, { ...previous, databaseIdentity: {} },
    { ...previous, endpoints: [oldEndpoint, 'https://unrelated.example'] },
    { ...previous, endpoints: [oldEndpoint + '/'] }, { ...previous, endpoints: [oldEndpoint + '?secret=value'] }]) {
    assert.deepEqual(selectPublishedEndpoints(invalid, identity, currentEndpoint).resource.trustedPreviousEndpoints, []);
  }
  assert.throws(() => selectPublishedEndpoints(previous, { ...identity, ino: NaN }, currentEndpoint));
  for (const endpoint of ['http://example.com:7080', 'http://user:password@127.0.0.1:7080', 'http://127.0.0.1:7080/path'])
    assert.throws(() => selectPublishedEndpoints(previous, identity, endpoint));
});

test('filesystem publication trusts only DB stat identity and protected record, never Resources', () => {
  const root = mkdtempSync(join(tmpdir(), 'ball-published-endpoints-'));
  try {
    const data = join(root, 'data'), resource = join(root, 'Resources', 'DevelopmentServer.json');
    mkdirSync(join(data, 'business'), { recursive: true, mode: 0o700 });
    mkdirSync(join(root, 'Resources'));
    writeFileSync(resource, JSON.stringify({ businessEndpoint: oldEndpoint, trustedPreviousEndpoints: [thirdEndpoint] }));
    const first = writePublishedDevelopmentEndpoint(data, resource, currentEndpoint);
    assert.deepEqual(first.resource.trustedPreviousEndpoints, []);
    const history = join(data, 'published-endpoints.json');
    assert.deepEqual(JSON.parse(readFileSync(history, 'utf8')).databaseIdentity, captureDatabaseIdentity(join(data, 'business')));
    assert.equal(statSync(history).mode & 0o777, 0o600);
    assert.equal(statSync(resource).mode & 0o777, 0o600);
    writePublishedDevelopmentEndpoint(data, resource, thirdEndpoint);
    assert.deepEqual(JSON.parse(readFileSync(resource, 'utf8')).trustedPreviousEndpoints, [currentEndpoint]);
    writeFileSync(history, '{invalid json');
    writePublishedDevelopmentEndpoint(data, resource, oldEndpoint);
    assert.deepEqual(JSON.parse(readFileSync(resource, 'utf8')).trustedPreviousEndpoints, []);
    renameSync(join(data, 'business'), join(data, 'previous-business'));
    mkdirSync(join(data, 'business'));
    const replacement = captureDatabaseIdentity(join(data, 'business'));
    const prior = JSON.parse(readFileSync(history, 'utf8')).databaseIdentity;
    assert.notDeepEqual(replacement, prior, 'temporary DB replacement must have a different stat identity');
    writePublishedDevelopmentEndpoint(data, resource, currentEndpoint);
    assert.deepEqual(JSON.parse(readFileSync(resource, 'utf8')).trustedPreviousEndpoints, []);
  } finally { rmSync(root, { recursive: true, force: true }); }
});

test('missing database fails before changing Resources or history', () => {
  const root = mkdtempSync(join(tmpdir(), 'ball-published-endpoints-'));
  try {
    const resource = join(root, 'DevelopmentServer.json');
    writeFileSync(resource, 'unchanged');
    assert.throws(() => writePublishedDevelopmentEndpoint(join(root, 'missing'), resource, currentEndpoint));
    assert.equal(readFileSync(resource, 'utf8'), 'unchanged');
  } finally { rmSync(root, { recursive: true, force: true }); }
});

test('remote database cannot inherit local aliases even if the old directory remains', () => {
  const root = mkdtempSync(join(tmpdir(), 'ball-published-endpoints-'));
  try {
    const data = join(root, 'data'), resource = join(root, 'DevelopmentServer.json');
    mkdirSync(join(data, 'business'), { recursive: true });
    writePublishedDevelopmentEndpoint(data, resource, oldEndpoint);
    const remote = writePublishedDevelopmentEndpoint(data, resource, currentEndpoint, false);
    assert.deepEqual(remote.resource.trustedPreviousEndpoints, []);
    assert.equal(remote.record.databaseIdentity, null);
    const back = writePublishedDevelopmentEndpoint(data, resource, thirdEndpoint);
    assert.deepEqual(back.resource.trustedPreviousEndpoints, []);
  } finally { rmSync(root, { recursive: true, force: true }); }
});
