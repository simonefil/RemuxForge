# ![icon](icons/icon-48.png) RemuxForge

RemuxForge is a cross-platform utility for technical MKV workflows. Remux and Split read MKV, MP4, AVI and M2TS/TS sources and always write MKV:

- **Remux**: import audio tracks and subtitles from another release, with optional speed correction, Automatic sync (FrameSync) for a constant offset or Edit alignment (Deep Analysis) for edited releases, plus a timeline editor to adjust the alignment by hand.
- **Split**: cut files into episodes or parts, by chapters, times or frames, or build the parts by hand in a cut editor, while preserving VFR timing, chapters, audio and subtitles; join parts back into one file. Frame-exact cuts re-encode only the frames next to each cut, for H.264, HEVC, MPEG-2, Xvid/DivX, MS-MPEG4, H.263, AV1 and VP9; VC-1 and interlaced video are cut on keyframes.
- **Metadata**: batch-edit MKV container, track metadata and managed Matroska tags through reusable rule presets, written by hand or generated with AI, with separate analysis and apply steps; edit a single file by hand, chapters included.
- **Advanced rename**: preview and apply batch filename changes from the Metadata workspace, using stacked rename methods.

It ships as a scriptable CLI, a WebUI for local browsers or headless servers, and a native desktop shell for Windows and Apple Silicon Macs. The browser and desktop editions use the same Blazor UI and processing engine; the [wiki](https://github.com/simonefil/RemuxForge/wiki) documents them in full.

For questions, feedback and ideas, join the RemuxForge [Discord](https://discord.gg/JpHWKGyaqF) server, where you can talk with the developer and other users.

## Requirements

- [MKVToolNix](https://mkvtoolnix.download/) (`mkvmerge`, `mkvextract`, `mkvpropedit`)
- [ffmpeg](https://ffmpeg.org/) (`ffmpeg`, `ffprobe`)
- [MediaInfo CLI](https://mediaarea.net/en/MediaInfo) (`mediainfo`), required by Split, Automatic sync and Edit alignment
- UTF-8 locale on Linux

The optional Vulkan SIFT backend for Deep Analysis requires a Vulkan 1.2 loader and a compatible compute device with timeline semaphore support. CPU SIFT is the default and does not require Vulkan. On macOS, Vulkan is provided through MoltenVK.

Tool paths are auto-detected or configurable from the WebUI under **Settings ▸ Tool paths**. On Windows and Linux, FFmpeg 9 stable and ffprobe are downloaded automatically when missing; on macOS install the FFmpeg 9 full build with `brew install ffmpeg-full`.

Supported targets:

| Platform | Architectures |
|----------|---------------|
| Windows | x64 |
| Linux | x64, ARM64 |
| macOS | x64, ARM64 |
| Docker | x64 |

## Quick start

Download the desktop installer, CLI or WebUI archive for your platform from the [releases page](https://github.com/simonefil/RemuxForge/releases).

Desktop:

- On Windows, run the installer and launch RemuxForge from the Start menu.
- On macOS, open the DMG and copy RemuxForge to Applications. The app is not signed by Apple: [Deploy](https://github.com/simonefil/RemuxForge/wiki/Deploy) shows how to open it the first time.

The desktop shell starts the local WebUI automatically. Its settings and runtime data are stored in the operating system's application-data directory, outside the installed application bundle.

WebUI:

```bash
# Windows
RemuxForge.Web.exe

# Linux/macOS
chmod +x RemuxForge.Web
./RemuxForge.Web
```

Open `http://localhost:5000`. The port can be changed with `REMUXFORGE_PORT` or `--port <number>`.

Docker:

```bash
docker run -d \
  --name remuxforge \
  -p 5000:5000 \
  -e REMUXFORGE_DATA_DIR=/data \
  -v /path/to/config:/data:rw \
  -v /path/to/media:/media:rw \
  draknodd/remuxforge:latest
```

Paths typed in the WebUI are resolved inside the container. See [Docker](https://github.com/simonefil/RemuxForge/wiki/Docker) for Compose, permissions and GPU acceleration, [Settings](https://github.com/simonefil/RemuxForge/wiki/Settings#data-and-environment) for the data directory, and [CLI](https://github.com/simonefil/RemuxForge/wiki/CLI#environment-variables) for the environment variables.

### Container environment variables

| Variable | Applies to | Default | Purpose |
|---|---|---|---|
| `REMUXFORGE_DATA_DIR` | CLI, WebUI | Executable directory; `/data` in the Docker image | Parent directory of `.remux-forge`, which holds settings, presets and temporary files. Mount it as a volume. |
| `REMUXFORGE_PORT` | WebUI | `5000` | HTTP port. Takes precedence over `--port`; a value outside 1-65535 falls back to `5000`. |
| `REMUXFORGE_LOG_FILE` | CLI, WebUI | Disabled | Append log lines to this file. |
| `REMUXFORGE_LANG` | CLI, WebUI | `Ui.Language`, else `en` | Interface, log and console language at start-up, `en` or `it`, in place of the saved one. `--lang` takes precedence in the CLI. |
| `Logging__LogLevel__Default` | WebUI | `Information` | Minimum level for host and framework log lines in `docker logs`. |
| `Logging__LogLevel__<Category>` | WebUI | Inherits `Default` | Overrides the level for one category, for example `Logging__LogLevel__Microsoft.AspNetCore`. |

The `Logging__` variables use the standard ASP.NET Core configuration, so they apply without any config file. Accepted levels, from most to least verbose: `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`, `None`. The job log shown in the WebUI is separate and is not affected. The full reference for the first four variables is on the [CLI](https://github.com/simonefil/RemuxForge/wiki/CLI#environment-variables) wiki page.

To keep `docker logs` limited to warnings and errors:

```yaml
environment:
  - Logging__LogLevel__Default=Warning
  - Logging__LogLevel__Microsoft.AspNetCore=Warning
```

## CLI

`RemuxForge.Cli` runs Remux, Split and Metadata jobs from scripts and schedulers:

```bash
RemuxForge.Cli --mode remux|split|metadata [options]
RemuxForge.Cli --help
```

Every option, its defaults, the validation rules and ready-to-use recipes are on the [CLI](https://github.com/simonefil/RemuxForge/wiki/CLI) wiki page.

In Remux mode, `--prefer-english-source-audio` keeps one Source audio track: default English, otherwise first English, otherwise default audio, otherwise first audio. It replaces the Source audio language and codec filters; manual Advanced track selection takes precedence. Selection follows container track order and language metadata, not commentary detection. The WebUI exposes the same rule under Tracks > Keep Source as **Single source audio (prefer English)**, and saves it in remux presets. Existing presets keep their current behavior until enabled.

Run the focused selection checks with `dotnet run --project tests/RemuxForge.TrackSelection.Tests -c Release` (requires the build prerequisites, including `glslc`).

## Documentation

The [wiki](https://github.com/simonefil/RemuxForge/wiki) covers the desktop app and the WebUI, which share the same interface, plus the CLI.

| | |
|---|---|
| Install and run | [Deploy](https://github.com/simonefil/RemuxForge/wiki/Deploy) · [Docker](https://github.com/simonefil/RemuxForge/wiki/Docker) · [Quick start](https://github.com/simonefil/RemuxForge/wiki/Quick-Start) · [Interface overview](https://github.com/simonefil/RemuxForge/wiki/Interface-Overview) |
| Remux | [Wizard](https://github.com/simonefil/RemuxForge/wiki/Remux-Wizard) · [Workspace](https://github.com/simonefil/RemuxForge/wiki/Remux-Workspace) · [EditMap editor](https://github.com/simonefil/RemuxForge/wiki/Remux-EditMap-Editor) · [Synchronization](https://github.com/simonefil/RemuxForge/wiki/Remux-Synchronization) |
| Split | [Wizard](https://github.com/simonefil/RemuxForge/wiki/Split-Wizard) · [Plan review and workspace](https://github.com/simonefil/RemuxForge/wiki/Split-Workspace) · [Cut editor](https://github.com/simonefil/RemuxForge/wiki/Split-Cut-Editor) · [Join parts](https://github.com/simonefil/RemuxForge/wiki/Split-Join-Parts) |
| Metadata | [Workspace](https://github.com/simonefil/RemuxForge/wiki/Metadata-Workspace) · [Preset editor](https://github.com/simonefil/RemuxForge/wiki/Metadata-Presets) · [Create preset with AI](https://github.com/simonefil/RemuxForge/wiki/Metadata-AI-Preset) · [Manual edit](https://github.com/simonefil/RemuxForge/wiki/Metadata-Manual-Edit) · [Advanced rename](https://github.com/simonefil/RemuxForge/wiki/Bulk-Rename) |
| Reference | [Settings](https://github.com/simonefil/RemuxForge/wiki/Settings) · [CLI](https://github.com/simonefil/RemuxForge/wiki/CLI) · [Codecs and languages](https://github.com/simonefil/RemuxForge/wiki/Codec-and-Language-Reference) · [Metadata fields](https://github.com/simonefil/RemuxForge/wiki/Metadata-Reference) |
| Something is wrong | [Troubleshooting](https://github.com/simonefil/RemuxForge/wiki/Troubleshooting) |
| Project | [Internals](https://github.com/simonefil/RemuxForge/wiki/Internals) · [Development](https://github.com/simonefil/RemuxForge/wiki/Development) |

## Build from source

The CLI and WebUI require the .NET 10 SDK. Desktop packages also require Node.js/npm, Rust and the platform prerequisites documented by Tauri.
The Windows MSI must be built on a native Windows host; `release.sh` delegates that build to the configured Windows worker.

```bash
dotnet build RemuxForge.Cli -c Release
dotnet build RemuxForge.Web -c Release

docker build -t remuxforge .

cd RemuxForge.Desktop
npm install
npm run build

# Or select an explicit desktop release target
npm run build:macos-arm64
npm run build:windows-x64
```

The desktop build publishes `RemuxForge.Web` as a self-contained sidecar and bundles its static assets automatically. Explicit-target installers are written under `RemuxForge.Desktop/src-tauri/target/<target>/release/bundle`; native untargeted builds use `RemuxForge.Desktop/src-tauri/target/release/bundle`.
Public desktop artifacts also require platform signing: Authenticode on Windows, and Developer ID signing plus notarization/stapling on macOS.
The .NET CLI and WebUI can be published for every RID from one machine. Native Windows is required for the WiX MSI and remains the preferred environment for execution testing and Authenticode signing. `release.sh` runs on the Linux release host, delegates native desktop builds to the configured workers and writes `SHA256SUMS` for all collected artifacts.

Use build-only mode to compile and preserve release artifacts without building or pushing Docker images, creating Git tags or publishing a GitHub release:

```bash
./release.sh v1.2.3 "Local build test" --build-only

# Build only one native desktop target
./release.sh v1.2.3 "Windows desktop build test" --build-only --target desktop-win-x64
./release.sh v1.2.3 "macOS desktop build test" --build-only --target desktop-osx-arm64
```

Target selection is intentionally restricted to build-only mode so that a partial artifact set cannot be published as a release. Windows workers can authenticate with either `WINDOWS_SSH_IDENTITY_FILE` or `WINDOWS_SSH_PASSWORD` in `.env`.

Project layout, publish commands and the localization rules are in [Development](https://github.com/simonefil/RemuxForge/wiki/Development).

## Contributing

Contributions are welcome when they are technical, reproducible and scoped.

- Open an issue for bugs or behavioral changes.
- Include sample command lines, tool versions and relevant MediaInfo/ffmpeg output when reporting processing issues.
- Keep pull requests focused on one change.
- Run the relevant build or test command before submitting.
- Keep copyrighted media samples out of the repository.

## License

RemuxForge is licensed under the [GNU GPLv3](LICENSE).

## Sponsor

If RemuxForge is useful to you, sponsorship is available through [Buy Me a Coffee](https://www.buymeacoffee.com/simonefil).
