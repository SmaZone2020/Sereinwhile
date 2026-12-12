FROM node:24.13.0-bookworm-slim@sha256:4660b1ca8b28d6d1906fd644abe34b2ed81d15434d26d845ef0aced307cf4b6f

WORKDIR /app

ENV NODE_ENV=production

COPY synthetic-provider.mjs ./

USER node

EXPOSE 8080

ENTRYPOINT ["node", "/app/synthetic-provider.mjs"]
