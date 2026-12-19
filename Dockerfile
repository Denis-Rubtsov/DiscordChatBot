# Сборка: podman build -t ghcr.io/denis-rubtsov/discordchatbot .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY DiscordChatBot/DiscordChatBot.csproj DiscordChatBot/
RUN dotnet restore DiscordChatBot/DiscordChatBot.csproj
COPY DiscordChatBot/ DiscordChatBot/
RUN dotnet publish DiscordChatBot/DiscordChatBot.csproj -c Release -o /out --no-restore

# Для DAVE берём ту же версию libdave, что и при установке на VPS.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS dave
RUN apt-get update && apt-get install -y --no-install-recommends curl unzip \
 && case "$(dpkg --print-architecture)" in \
      amd64) arch=X64; sha=2470a131dbf39a820d893ba3d6f01373fc597868caffd6a30a8746e441ed5ede ;; \
      arm64) arch=ARM64; sha=2848ca62da5c8303626cfa410827f37735455f614256311fc320b35c7c6a1975 ;; \
      *) exit 1 ;; \
    esac \
 && curl -fsSL --retry 3 -o /tmp/dave.zip "https://github.com/discord/libdave/releases/download/v1.1.1/cpp/libdave-Linux-${arch}-boringssl.zip" \
 && echo "$sha  /tmp/dave.zip" | sha256sum -c - \
 && unzip -j /tmp/dave.zip lib/libdave.so -d /tmp

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
LABEL org.opencontainers.image.source=https://github.com/Denis-Rubtsov/DiscordChatBot
# Голосовой чат Discord.Net подгружает нативные libopus и libsodium по имени libopus.so/libsodium.so,
# а эти симлинки (без .0/.23 в конце) есть только в -dev пакетах.
RUN apt-get update \
 && apt-get install -y --no-install-recommends libopus-dev libsodium-dev \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=dave /tmp/libdave.so .
# Токены приходят из Podman-секретов через переменные окружения, состояние лежит в /data
USER $APP_UID
ENTRYPOINT ["dotnet", "DiscordChatBot.dll"]

# CI упаковывает ровно ту сборку, которая прошла тесты.
FROM runtime AS ci
COPY published/ .

FROM runtime AS final
COPY --from=build /out .
