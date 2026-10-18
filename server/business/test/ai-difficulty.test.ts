import test from 'node:test';
import assert from 'node:assert/strict';
import {openDatabase} from '../src/database.js';
import {describeRank,ensureRankSchema,RankService} from '../src/player-rank.js';
import {aiDifficultyForRank,teamAiDifficulty} from '../src/ai-difficulty.js';

test('Rank-derived AI: bronze through platinum low; diamond/master medium; king and supergod high',()=>{
  for(const [stars,level] of [[0,1],[2,1],[3,1],[7,1],[15,1],[24,1],[25,2],[42,2],[43,2],[60,2],[61,3],[78,3],[79,3],[1200,3]])
    assert.equal(aiDifficultyForRank(describeRank(stars)),level,describeRank(stars).label);
});

test('Highest account rank uses per-account stars, legacy conversion, unranked defaults and fails closed on missing identities',async()=>{
  const db=await openDatabase(undefined,'memory://');await ensureRankSchema(db);
  try {
    for(const id of ['a','b','c'])await db.query('INSERT INTO accounts VALUES($1,$1,$1,\'unused\',1)',[id]);
    const ranks=new RankService(db);

    for(const id of ['a','b'])await db.query(`INSERT INTO player_rank_awards
      (award_id,account_id,room_id,room_generation,request_id,points,rules_version,recorded_at)
      VALUES($1,$1,'SEED',1,$1,15,2,1)`,[id]);

    await db.query(`INSERT INTO player_rank_awards
      (award_id,account_id,room_id,room_generation,request_id,points,rules_version,recorded_at)
      VALUES('legacy','c','LEGACY',1,'legacy',600,1,1)`);
    assert.equal((await ranks.highest(['a','a','b'])).points,15);
    assert.equal(await teamAiDifficulty(db,['a','b']),1,'teammates stars were summed');
    assert.equal((await ranks.highest(['a','b','c'])).tier,'王者');
    assert.equal(await teamAiDifficulty(db,['a','b','c']),3);
    await assert.rejects(teamAiDifficulty(db,['a','missing']),/rank_unavailable/);
    await assert.rejects(teamAiDifficulty(db,[]),/rank_unavailable/);
  } finally {await db.close();}
});
