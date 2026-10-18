import { ApiError } from './auth.js';

// LevelConfig.NewLevel / LevelSettleLvTableConfig from the supplied package.
// Full stars remain visible; the following earned star promotes to the next node.
export const RANK_NODES = [
  [0,0,0,2,'bronze'],[3,1,0,3,'silver'],
  [7,2,1,3,'gold'],[11,2,2,3,'gold_ii'],
  [15,3,1,4,'platinum'],[20,3,2,4,'platinum_ii'],
  [25,4,1,5,'diamond'],[31,4,2,5,'diamond_ii'],[37,4,3,5,'diamond_iii'],
  [43,5,1,5,'master'],[49,5,2,5,'master_ii'],[55,5,3,5,'master_iii'],
  [61,6,1,5,'king'],[67,6,2,5,'king_ii'],[73,6,3,5,'king_iii'],[79,7,0,0,'supergod'],
] as const;
const tiers=['青铜','白银','黄金','白金','钻石','大师','王者','超神'];
const romans=['','I','II','III'];
export const RankRules=Object.freeze({version:3,diamondAt:25,masterAt:43,kingAt:61,supergodAt:79,
  freeThrough:[60,60,60,60,25,10,3,1],teamsThrough:[10,10,10,10,4,3,2,1]});
export type PlayerRank={points:number;tier:string;tierIndex:number;stars:number;label:string;division:number;
  nextTierPoints:number;rulesVersion:number;starSlots:number;supergodStage:number;icon:string;seasonId?:string};
export function describeRank(points:number):PlayerRank {
  if(!Number.isSafeInteger(points)||points<0)throw new ApiError(400,'invalid_rank_points');
  const index=RANK_NODES.findLastIndex(node=>points>=node[0]);
  const [base,tierIndex,division,starSlots,icon]=RANK_NODES[index];
  const progress=points-base;
  const supergodStage=tierIndex===7?Math.min(10,Math.max(1,Math.ceil(progress/100))):0;
  const stars=tierIndex===7?progress-(supergodStage-1)*100:progress;
  const name=tiers[tierIndex]+romans[division];
  return {points,tier:tiers[tierIndex],tierIndex,division,starSlots,icon,supergodStage,stars,rulesVersion:3,
    label:tierIndex===7?`超神${supergodStage}段 ${stars}星`:name+(stars?` · ${stars}星`:''),
    nextTierPoints:tierIndex===7?points+1:RANK_NODES[index+1][0]};
}
// Old snapshots keep their original interpretation. They never become this
// season's progress merely because a player opens a historical result.
export function describeRankV2(points:number):PlayerRank {
  const t=points<20?Math.floor(points/5):points<45?4:points<70?5:points<95?6:7;
  const base=t<4?t*5:[20,45,70,95][t-4],stars=t===7?points-base:(points-base)%5;
  const division=t>=4&&t<7?5-Math.floor((points-base)/5):0;
  return {points,tier:tiers[t],tierIndex:t,stars,division,starSlots:t===7?0:5,supergodStage:0,
    icon:['bronze','silver','gold','platinum','diamond','master','king','supergod'][t],rulesVersion:2,
    label:tiers[t]+(division?`${division} · ${stars}星`:stars?`${stars}星`:''),nextTierPoints:t===7?points+1:(Math.floor(points/5)+1)*5};
}
export function migrateV2Points(points:number):number {
  const old=describeRankV2(points),oldStarts=[0,5,10,15,20,45,70,95],oldWidths=[5,5,5,5,25,25,25];
  const starts=[0,3,7,15,25,43,61,79],widths=[3,4,8,10,18,18,18];
  return old.tierIndex===7?79+points-95:starts[old.tierIndex]+
    Math.floor((points-oldStarts[old.tierIndex])*widths[old.tierIndex]/oldWidths[old.tierIndex]);
}
export function rankPromoted(before:PlayerRank,after:PlayerRank) {
  return after.tierIndex>before.tierIndex || after.tierIndex===before.tierIndex &&
    (after.rulesVersion>=3?after.division>before.division || after.supergodStage>before.supergodStage:
      after.division>0&&after.division<before.division);
}
export function legacyStarSql(alias='') {
  const p=alias?alias+'.':'';
  const v1=`COALESCE(SUM(CASE WHEN ${p}rules_version=1 THEN ${p}points ELSE 0 END),0)::bigint`;
  const v2=`COALESCE(SUM(CASE WHEN ${p}rules_version=2 THEN ${p}points ELSE 0 END),0)::bigint`;
  return `(CASE WHEN (${v1})>=700 THEN 95+((${v1})-700)/100 WHEN (${v1})>=400 THEN 20+((${v1})-400)/4 ELSE (${v1})/20 END+(${v2}))::bigint`;
}
