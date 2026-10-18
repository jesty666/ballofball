FROM node:24-bookworm-slim@sha256:a5f4366e834695d5f363b920c104953a535d3a9864d1bdf74566a0ebe01daee5
WORKDIR /app
COPY business/package.json business/package-lock.json ./
RUN npm ci --omit=dev --no-audit --no-fund && npm cache clean --force
COPY business/dist/ ./dist/
COPY deployment/business-health.mjs ./business-health.mjs
ENV NODE_ENV=production BALL_DATABASE_DIR=/data/business PORT=7080 BALL_BIND_HOST=::
HEALTHCHECK --interval=30s --timeout=8s --start-period=90s --retries=3 CMD ["node", "business-health.mjs"]
STOPSIGNAL SIGTERM
CMD ["node", "dist/main.js"]
