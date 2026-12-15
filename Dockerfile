# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183
#
# SW-0032/SW-0074 application image: the real .NET Host plus the built MobileWeb
# client. The runtime and client remain independently replaceable; the Host only
# serves the static build through its existing SEREINWHILE_WEB_ROOT path.
# Release-candidate version default: 0.1.0-rc.1 (override with --build-arg VERSION).

FROM node:24.13.0-bookworm-slim@sha256:4660b1ca8b28d6d1906fd644abe34b2ed81d15434d26d845ef0aced307cf4b6f AS web

WORKDIR /web

COPY src/Sereinwhile.MobileWeb/package.json src/Sereinwhile.MobileWeb/package-lock.json ./
RUN npm ci --ignore-scripts --no-fund --no-audit

COPY src/Sereinwhile.MobileWeb/ ./
RUN node prepare.mjs && npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.300@sha256:c0790639332692a0d56cdd81ed581cfd24d040d9839764c138994866df89a3b6 AS build

WORKDIR /src

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    NUGET_XMLDOC_MODE=skip

COPY src/ src/
RUN dotnet publish src/Sereinwhile.Host/Sereinwhile.Host.csproj \
    -c Release \
    -o /out \
    -p:UseAppHost=false \
    --no-self-contained \
    && dotnet publish src/Sereinwhile.Admin/Sereinwhile.Admin.csproj \
    -c Release \
    -o /admin \
    -p:UseAppHost=false \
    --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7 AS runtime

ARG VERSION=0.1.0-rc.1
LABEL org.opencontainers.image.title="Sereinwhile Host" \
      org.opencontainers.image.description="Self-hosted single-owner cognitive agent Host and Web client" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.licenses="Apache-2.0"

WORKDIR /app

ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true \
    HOME=/tmp \
    SEREINWHILE_WEB_ROOT=/app/wwwroot

COPY --from=build /out ./
COPY --from=build /admin ./admin
COPY --from=web /web/dist ./wwwroot
COPY prompts/ /app/prompts/

USER $APP_UID

EXPOSE 5217

ENTRYPOINT ["dotnet", "Sereinwhile.Host.dll"]
