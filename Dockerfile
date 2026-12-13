# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0-resolute AS native

WORKDIR /src

RUN apt-get update && apt-get install -y --no-install-recommends \
        build-essential \
        cmake \
        ninja-build \
        git \
        ca-certificates \
        libmbedtls-dev \
    && rm -rf /var/lib/apt/lists/* 

ARG LUXON_BUILD_TYPE="RelWithDebInfo"
ARG LUXON_SERVER_COMMIT_HASH="e9d1f87df3fa15f4ac5415846fc5976797873792"

RUN git init -q && \
    git remote add origin https://gitlab.com/luxon_project/LuxonServer.git && \
    git fetch --depth 1 origin "$LUXON_SERVER_COMMIT_HASH" && \
    git checkout FETCH_HEAD && \
    git submodule update --init --recursive --depth 1

RUN cmake -S . -B build -G Ninja \
        -DCMAKE_BUILD_TYPE="$LUXON_BUILD_TYPE" \
        -DLUXON_SERVER_BUILD_FFI=ON \
        -DLUXON_SERVER_EXPOSE_FULL_FFI=ON \
        -DLUXON_ENET_ENABLE_METRICS=ON \
        -DLUXON_SERVER_ENABLE_WEBSERVER=ON \
        -DLUXON_SERVER_USE_SANMAKE=ON && \
    cmake --build build --parallel

FROM mcr.microsoft.com/dotnet/sdk:10.0-resolute AS dotnet

WORKDIR /src
COPY [".", "."]

RUN dotnet publish Luxon.Server.Host/Luxon.Server.Host.csproj -c Release -o out/host

# Publish the plugin straight into the stable layout the host loads from:
#   <base>/plugins/<Name>/<Version>/<AssemblyName>
# (see PluginAssemblyLoadContext). Version must match plugin.yml (v1).
RUN dotnet publish Luxon.Server.GluonPlugin/Luxon.Server.GluonPlugin.csproj -c Release -o out/host/plugins/GluonPlugin/v1

FROM mcr.microsoft.com/dotnet/runtime:10.0-resolute AS runtime

RUN apt-get update && apt-get install -y --no-install-recommends libmbedtls21 libubsan1 \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app

COPY --from=native /src/build/libluxon_server_ffi.so /usr/lib/x86_64-linux-gnu/libluxon_server.so
RUN ldconfig

# The published host carries its plugins under ./plugins/<Name>/<Version>/.
COPY --from=dotnet /src/out/host/ ./

EXPOSE 5055/udp 5056/udp 5058/udp 27000/udp 27001/udp 27002/udp

ENTRYPOINT ["dotnet", "Luxon.Server.Host.dll"]

LABEL org.opencontainers.image.source=https://github.com/SapiensAnatis/LuxonServerIntegration
LABEL org.opencontainers.image.description="Luxon Server C# integration"
