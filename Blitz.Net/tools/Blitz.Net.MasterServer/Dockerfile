# Blitz.Net master server (Native AOT, linux-x64).
# Build from the Blitz.Net folder:   docker build -f tools/Blitz.Net.MasterServer/Dockerfile -t blitz-master .
# Run:                               docker run -p 27900:27900/udp blitz-master
# Made by Gravicode Studios, led by Kang Fadhil.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
# Native AOT needs the platform linker and zlib headers.
RUN apt-get update && apt-get install -y --no-install-recommends clang zlib1g-dev && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY Directory.Build.props global.json PACKAGE.md ./
COPY assets/icon ./assets/icon
COPY src/Blitz.Net ./src/Blitz.Net
COPY src/Blitz.Net.Networking ./src/Blitz.Net.Networking
COPY src/Blitz.Net.Online ./src/Blitz.Net.Online
COPY tools/Blitz.Net.MasterServer ./tools/Blitz.Net.MasterServer
RUN dotnet publish tools/Blitz.Net.MasterServer/Blitz.Net.MasterServer.csproj -c Release -r linux-x64 \
    -p:PublishAot=true -o /out

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0 AS final
WORKDIR /app
COPY --from=build /out/blitz-master ./blitz-master
ENV BLITZ_MASTER_PORT=27900 \
    BLITZ_MASTER_STATS_INTERVAL=30
EXPOSE 27900/udp
USER $APP_UID
# docker stop sends SIGTERM: the server notifies clients, saves ratings (if configured) and exits.
ENTRYPOINT ["./blitz-master"]
