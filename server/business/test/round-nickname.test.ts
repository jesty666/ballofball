import test from 'node:test';
import assert from 'node:assert/strict';
import { persistedRoundNickname, roundNickname, ROUND_NICKNAME_LIMIT } from '../src/round-nickname.js';

test('new round names allow fourteen Chinese or ASCII characters and reject longer explicit input', () => {
  assert.equal(ROUND_NICKNAME_LIMIT, 14);
  for (const name of ['甲'.repeat(14), 'abcdefghijklmn']) assert.equal(roundNickname(` ${name} `, '默认'), name);
  for (const value of ['甲'.repeat(15), 'abcdefghijklmno', '', '  ', 'x\ny', null, 12])
    assert.throws(() => roundNickname(value, '默认'), /invalid_round_nickname/);
});

test('old account defaults are bounded without breaking a surrogate pair or mutating the account', () => {
  const account = { nickname: '甲'.repeat(13) + '😀后续名称' };
  assert.equal(roundNickname(undefined, account.nickname), '甲'.repeat(13));
  assert.equal(account.nickname, '甲'.repeat(13) + '😀后续名称');
  assert.equal(roundNickname(undefined, '甲'.repeat(24)), '甲'.repeat(14));
});

test('persisted pre-limit room and queue labels retain their original identities', () => {
  const old = '旧'.repeat(24);
  assert.equal(persistedRoundNickname(old, '默认'), old);
  assert.equal(persistedRoundNickname(undefined, old), old);
  assert.throws(() => persistedRoundNickname('旧'.repeat(25), '默认'), /invalid_round_nickname/);
});
