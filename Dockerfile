# Stage 1: Build
FROM mcr.microsoft.com/dotnet/sdk:10.0-resolute AS build
ARG VERSION=1.0.0
WORKDIR /src
RUN apt-get update && apt-get install -y --no-install-recommends glslc spirv-tools \
    && rm -rf /var/lib/apt/lists/*
COPY RemuxForge.Core/ ./RemuxForge.Core/
COPY RemuxForge.Vulkan/ ./RemuxForge.Vulkan/
COPY RemuxForge.Vulkan.ShaderManifestTool/ ./RemuxForge.Vulkan.ShaderManifestTool/
COPY RemuxForge.Web/ ./RemuxForge.Web/
COPY RemuxForge.Cli/ ./RemuxForge.Cli/
RUN dotnet publish RemuxForge.Web/RemuxForge.Web.csproj -c Release -p:Version=${VERSION} -o /app
RUN dotnet publish RemuxForge.Cli/RemuxForge.Cli.csproj -c Release -p:Version=${VERSION} -p:PublishSingleFile=false --self-contained false -o /cli

# Stage 2: Runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0-resolute
WORKDIR /app
ENV LANG=C.UTF-8
ARG FFMPEG_RELEASE_BRANCH=9.1
RUN apt-get update && apt-get install -y --no-install-recommends \
    mkvtoolnix mediainfo curl xz-utils \
    libvulkan1 mesa-vulkan-drivers \
    libva2 libva-drm2 intel-media-va-driver-non-free \
    && curl -L -o /tmp/ffmpeg.tar.xz https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-n${FFMPEG_RELEASE_BRANCH}-latest-linux64-gpl-${FFMPEG_RELEASE_BRANCH}.tar.xz \
    && tar -xf /tmp/ffmpeg.tar.xz -C /tmp \
    && cp /tmp/ffmpeg-n${FFMPEG_RELEASE_BRANCH}-latest-linux64-gpl-${FFMPEG_RELEASE_BRANCH}/bin/ffmpeg /usr/local/bin/ \
    && cp /tmp/ffmpeg-n${FFMPEG_RELEASE_BRANCH}-latest-linux64-gpl-${FFMPEG_RELEASE_BRANCH}/bin/ffprobe /usr/local/bin/ \
    && rm -rf /tmp/ffmpeg* \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /app .
COPY --from=build /cli ./cli
ENV REMUXFORGE_PORT=5000
ENV REMUXFORGE_DATA_DIR=/data
EXPOSE 5000
ENTRYPOINT ["dotnet", "RemuxForge.Web.dll"]
