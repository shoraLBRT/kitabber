# syntax=docker/dockerfile:1
# Images of the backend hosts (E01-03): one build, four targets. Context: the repository root.
#   docker build -f backend/Dockerfile --target api .      (also: workers, migrator, telegram-gateway)
# Base images are pinned by digest; Renovate updates tag and digest together.
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0@sha256:bef136a371963aaa46ec97882845ef6f54dec15728bb4b128b1c2a400ffbc9b4
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0@sha256:12b1135f5f8b3c0a214f2a680ff2033dff4f684f445d6c697d9524ceeb303586

FROM ${SDK_IMAGE} AS build
WORKDIR /src
ENV DOTNET_NOLOGO=true DOTNET_CLI_TELEMETRY_OPTOUT=true
# .editorconfig: the same analyzer rules as verify; generated migrations are skipped.
COPY global.json Directory.Build.props .editorconfig ./
COPY backend/ backend/
# Platform.Mail builds in the product name and palette from their single place (ADR-0011).
COPY brand/brand.json brand/
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    for project in Api Workers Migrator Telegram.Gateway; do \
        dotnet publish "backend/src/$(echo "$project" | tr . /)/Platform.$project.csproj" -c Release -o "/out/$project" --nologo -v q -p:UseAppHost=false || exit 1; \
    done

FROM ${RUNTIME_IMAGE} AS runtime
WORKDIR /app
# The image runs as the non-root user of the base image; settings and secrets come from the environment (ADR-0007).
USER $APP_UID

FROM runtime AS api
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /out/Api ./
ENTRYPOINT ["dotnet", "Platform.Api.dll"]

FROM runtime AS workers
# FFmpeg transcodes uploaded videos into HLS qualities and a poster (ADR-0135); the distribution's build is enough.
USER root
# Retries ride out a flaky package mirror; APT_MIRROR replaces archive/security.ubuntu.com when they are unreachable
# (CI passes the Azure mirror the GitHub runners use, #500). Empty keeps the base image's sources.
ARG APT_MIRROR=
RUN if [ -n "$APT_MIRROR" ]; then \
        sed -i -E "s#https?://(archive|security)\.ubuntu\.com/ubuntu/?#${APT_MIRROR}/#g" /etc/apt/sources.list.d/ubuntu.sources; \
    fi \
    && apt-get -o Acquire::Retries=5 update \
    && apt-get -o Acquire::Retries=5 install -y --no-install-recommends ffmpeg \
    && rm -rf /var/lib/apt/lists/*
USER $APP_UID
COPY --from=build /out/Workers ./
ENTRYPOINT ["dotnet", "Platform.Workers.dll"]

# The only service that talks to Telegram (ADR-0236): no open port; it may run on a server of its own.
FROM runtime AS telegram-gateway
COPY --from=build /out/Telegram.Gateway ./
ENTRYPOINT ["dotnet", "Platform.Telegram.Gateway.dll"]

FROM runtime AS migrator
COPY --from=build /out/Migrator ./
ENTRYPOINT ["dotnet", "Platform.Migrator.dll"]
CMD ["migrate"]
