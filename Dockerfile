# ==============================================================================
# Stage 1: Build Uno Platform WebAssembly Frontend
# ==============================================================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build-wasm
WORKDIR /src

# Install python3 and ensure `python` is in PATH (required by Emscripten/emcc toolchain) and wasm-tools workload
RUN apt-get update && apt-get install -y --no-install-recommends python3 python-is-python3 \
    && ln -sf /usr/bin/python3 /usr/bin/python \
    && rm -rf /var/lib/apt/lists/*
RUN dotnet workload install wasm-tools

# Copy solution files and central package management props for caching
COPY global.json ./
COPY Cantus.slnx ./
COPY Directory.Build.props ./
COPY Directory.Packages.props ./

# Copy Core, Generators and Client source code
COPY src/Cantus.Generators/ src/Cantus.Generators/
COPY src/Cantus.Core/ src/Cantus.Core/
COPY src/Cantus.Client/ src/Cantus.Client/

ARG APP_VERSION=0.2.0-dev
ARG COMMIT_SHA=""

# Publish WASM Client
RUN dotnet publish src/Cantus.Client/Cantus.Client/Cantus.Client.csproj \
    -f net10.0-browserwasm \
    -c Release \
    -p:Version=${APP_VERSION} \
    -p:SourceRevisionId=${COMMIT_SHA} \
    -o /app/wasm_publish

# ==============================================================================
# Stage 2: Build ASP.NET Core 10 Server Backend
# ==============================================================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build-server
WORKDIR /src

COPY global.json ./
COPY Cantus.slnx ./
COPY Directory.Build.props ./
COPY Directory.Packages.props ./
COPY src/Cantus.Generators/ src/Cantus.Generators/
COPY src/Cantus.Core/ src/Cantus.Core/
COPY src/Cantus.Infrastructure/ src/Cantus.Infrastructure/
COPY src/Cantus.Server/ src/Cantus.Server/

ARG APP_VERSION=0.2.0-dev
ARG COMMIT_SHA=""

# Publish ASP.NET Core Web API / SignalR Host
RUN dotnet publish src/Cantus.Server/Cantus.Server.csproj \
    -c Release \
    -p:DebugType=embedded \
    -p:Version=${APP_VERSION} \
    -p:SourceRevisionId=${COMMIT_SHA} \
    -o /app/server_publish

# ==============================================================================
# Stage 3: Lightweight Production Runtime Image
# ==============================================================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Configure default container environment
ENV ASPNETCORE_URLS=http://+:5000 \
    ASPNETCORE_ENVIRONMENT=Production \
    DATA_DIR=/app/data \
    DOTNET_RUNNING_IN_CONTAINER=true

# Expose default HTTP port
EXPOSE 5000

# Create persistent state directory and static web root
RUN mkdir -p /app/data /app/wwwroot && chown -R $APP_UID:$APP_UID /app/data

# Copy server binaries
COPY --from=build-server /app/server_publish .

# Copy compiled Uno WASM frontend assets into server wwwroot
COPY --from=build-wasm /app/wasm_publish/wwwroot/ ./wwwroot/

# Declare persistent storage mount for SQLite & DataProtection keys
VOLUME ["/app/data"]

USER $APP_UID

ENTRYPOINT ["dotnet", "Cantus.Server.dll"]
