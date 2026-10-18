import { SPORES } from './spore-catalog.js';
import { REMOTE_SPORES } from './spore-remote-catalog.js';
export type SporeDefinition={id:number;name:string;resource:string;metric:string;target:number;task:string;
  price?:number;category?:string;rarity?:number;featured?:boolean;achievementMetric?:string;achievementTarget?:number;achievementTask?:string};
export const ALL_SPORES:readonly SporeDefinition[]=[...SPORES,...REMOTE_SPORES];
export const SPORE_CATEGORIES=['all','classic','rose','sun','forest','ocean','violet','snow','shadow','rainbow'] as const;
export type SporeView={offset:number;limit:number;filter:'shop'|'owned'|'locked'|'achievements';query:string;category:string;sort:'default'|'newest'|'priceAsc'|'priceDesc'};
