import { REMOTE_SPORES } from './spore-remote-catalog.js';
// Stable IDs, explicit prices; not controlled by client request bodies.
export const SPORE_PRICES:Readonly<Record<number,number>>=Object.freeze({
  ...Object.fromEntries(REMOTE_SPORES.map(s=>[s.id,s.price])),
  8:800,11:1200,14:1800,19:800,22:1800,24:2400,28:1200,30:1800,32:2400,
  35:1200,38:1800,42:2400,46:3200,51:800,55:1200,59:1800,64:2400,70:3200,
});
