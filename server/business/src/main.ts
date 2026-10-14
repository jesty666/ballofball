import { resolve } from 'node:path';
import { openDatabase } from './database.js';
import { HttpRoomHost } from './lobby.js';
import { createApp } from './app.js';

const internalKey = process.env.BALL_INTERNAL_KEY, ticketKey = process.env.BALL_TICKET_KEY;
if (!internalKey || !ticketKey || Buffer.byteLength(internalKey) < 32 || Buffer.byteLength(ticketKey) < 32)
  throw new Error('BALL_INTERNAL_KEY and BALL_TICKET_KEY must contain at least32 UTF-8 bytes');
const roomHostUrl = process.env.BALL_ROOM_HOST_URL ?? 'http://127.0.0.1:7081';
const publicRoomUrl = process.env.BALL_PUBLIC_ROOM_URL ?? 'ws://127.0.0.1:7081';
const publicUdpUrl = process.env.BALL_PUBLIC_UDP_URL ?? 'udp://127.0.0.1:7082';
const database = await openDatabase(process.env.DATABASE_URL, resolve(process.env.BALL_DATABASE_DIR ?? '../data/business'));
const { app } = await createApp({ database, roomHost: new HttpRoomHost(roomHostUrl, internalKey), ticketKey, publicRoomUrl, publicUdpUrl });
await app.listen({ port: Number(process.env.PORT ?? 7080), host: process.env.BALL_BIND_HOST ?? '127.0.0.1' });
for (const signal of ['SIGINT', 'SIGTERM'] as const) process.once(signal, () => { app.close().catch(error => { app.log.error(error); process.exitCode = 1; }); });
