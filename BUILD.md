# Building and release validation

Perfect Comms separates managed compilation from release assembly. A clean
checkout can compile and run tests without prebuilt native binaries. The
packaging scripts are the only supported way to create release artifacts;
desktop packaging validates its native assets, while Starlight packaging
validates a managed-only dependency set.

## Portable local development tools

The local `dev-tools/` bundle contains the downloaded archives, extracted
Windows toolchains, Rust homes, Python build packages, and restored NuGet
package cache. Copy the entire project folder, including `dev-tools/` and
`Libs/`, to transfer it. The bundle is ignored by Git and excluded from default
MSBuild items; pushing or cloning the repository does not transfer it.

On a Windows x64 destination, install the .NET 10 SDK, Visual Studio 2022
with Desktop development with C++ and a Windows SDK (Community or Build
Tools), Git for Windows, and Python 3.14. Then double-click
`dev-tools/Start-Dev.cmd`, or dot-source `dev-tools/Enter-Dev.ps1` in a PowerShell
session that permits local scripts. Activation uses paths relative to the
bundle for `PATH`, `CARGO_HOME`, `RUSTUP_HOME`, `NUGET_PACKAGES`, and `PYTHONPATH`.
The NuGet package path includes a trailing separator so the test projects'
explicit game-library references resolve after moving the bundle.

Run the locked restores below after moving; existing `obj/` files may refer
to the old machine's paths. The bundled GCC 16.2.0 specs directly locate the
shipped default manifest, avoiding its optional-lookup bug with spaces in
installation paths. Rust proxies are regular executables so folder copies do
not require symbolic-link privileges. The bundle also includes GitHub CLI,
NASM 3.02, `cargo-audit` 0.22.2, and `cargo-about` 0.9.1. The x64 MinGW toolchain
includes the architecture-prefixed resource compiler and strip executable names
used by the APM crossfile. Existing x86 tools in a local bundle are not used.

Account authorization does not travel with the bundle. In the activated shell,
run `gh auth login --hostname github.com` for GitHub access. For Cloudflare
deployment, change to `cloudflare/perfect-comms-lobbies` and run
`npx wrangler login`. Install the locked Worker tools with `npm ci`.
Local development and deployment dry runs do not require these account logins.

This setup uses native Windows tools, not WSL. Windows x64 helpers, Pion,
and APM can be built locally; Linux and macOS builds use the existing GitHub
Actions runners. Starlight produces a managed DLL and does not require an
Android SDK or NDK.

Bullseye containers use signed Debian archive repositories to retain the glibc
2.31 baseline. Only archive metadata expiry checks are disabled; package
signatures and checksums are still verified.


## Managed gate

Use the .NET 10 SDK to build and test the net6.0 desktop plugin target against
`AmongUs.GameLibs.Steam` 2026.9.29. The current Steam game and Windows native
payloads are x64 only; Windows x86 is not supported.

```powershell
dotnet restore PerfectComms.Tests/PerfectComms.Tests.csproj --locked-mode
dotnet build PerfectComms.csproj -c Release --no-restore
dotnet test PerfectComms.Tests/PerfectComms.Tests.csproj -c Release --no-restore
```

The Android target is `PerfectComms.Starlight.csproj`, a net10.0 plugin compiled
with `ANDROID` and `STARLIGHT` against the managed assemblies shipped in
[Starlight 2.3.2](https://github.com/All-Of-Us-Mods/starlight-releases/tag/2320)
for the December Among Us update. The build downloads the pinned APK once,
verifies its SHA-256, and extracts the required references under
`artifacts/starlight-host/2320`. Host assemblies are not distributed with the
plugin. NuGet dependencies are restored with `--locked-mode`.

The Cloudflare Worker uses an exact Wrangler lockfile. Its hibernating Durable
Object holds live lobby state on host WebSocket connections and pushes
snapshot/upsert/remove events to browser WebSockets without D1 polling. CI runs
the request, ownership, expiry, rate-limit, and TURN tests, then builds the
deployment bundle in dry-run mode.

## Native gate

CI runs formatting, strict Clippy, and every `pc-capture` target test. It also
runs the real Pion WebRTC v4.2.17 offer/answer/trickle-ICE/DTLS/SRTP/Opus
loopback on Windows and Linux, then forces two Linux helpers through the
deployed Cloudflare TURN service and requires relayed Opus audio telemetry in
both directions. The full helper workflow builds and smoke-tests Windows
x64, Linux x64, the final APM-containing/signature-verified universal macOS
app, the matching desktop Pion C-shared transport libraries, and desktop WebRTC
APM libraries.

Desktop helpers require sidecar protocol 18 for OBS recording control and
privacy-safe recording metadata; Pion ABI remains 3. Rebuild every platform's
helper and Pion companion together; older binaries must not be packaged.
Voice clients use game protocol 9 and host-settings schema 5. All voice participants
must update together. The mobile interop contract remains ABI 5.

Standalone voice uses targeted RPC 249. This ID is not reserved across mods.
Reactor uses ID 0 in the Perfect Comms namespace, not the game's RPC 0. Neither
mode probes other IDs. The merged Starlight interop probe passes native and managed
SDP and ICE through the voice packet codecs in both directions. Set
`PERFECTCOMMS_INTEROP_DIAGNOSTICS=1` to report peak voice packet sizes without
logging connection addresses. The game transport adds its own headers.

RustSec audits every native lockfile during CI. The desktop codec is the bundled
libopus 1.6.1 source from the pinned `opusic-sys` binding, compiled with DRED on
every native target. The Pion module and its transitive Go dependencies are
locked in `native/pc-pion/go.sum`; CI also verifies the generated license
inventory.

Android is not part of the native gate. Capture runs independently of Unity frames.
The plugin uses the host's `UnityEngine.AndroidJNIModule` to open `AudioRecord`
with `VOICE_COMMUNICATION` and the requested session effects. If the recorder or
requested effects are unavailable, capture falls back to Starlight's approved
`libstarlight.so` interface with software processing. The net10.0 managed media
project owns Opus, mixing, and peer transport. The Starlight distribution has no
Android Pion, NDK-built library, or other native payload.

The Starlight/Pion probe drives capture and playback on fixed 20 ms ticks.
Encoding and correlation work do not add drift to the simulated audio clock;
the probe still requires 16 consecutive correlated playback frames.

Pion release builds require Go 1.26.10 exactly. Build and optionally stage one
target with:

```bash
bash scripts/build-pion.sh <win-x64|linux-x64> --stage
```

Build both macOS architecture slices before `mac-universal`; the normal
`scripts/build-mac.sh` flow does this automatically and seals
`libpc-pion.dylib` into the app before signing. For a manual macOS build, run
`mac-x64` and `mac-arm64` without `--stage`, then run `mac-universal --stage`.

## Optional Windows OBS plugin

The recording integration targets native Windows x64. Build against OBS 32.2.2
so the same DLL loads on both OBS 32.2.2 and 33.0.3. With PowerShell, CMake 3.24+,
Visual Studio x64 C++ tools, and a Windows SDK installed, run from the repository
root:

```powershell
pwsh -File scripts/build-obs-plugin.ps1 -Configuration Release
```

The script downloads SHA-256-pinned official OBS 32.2.2 source/runtime archives,
generates import libraries from official DLL exports, builds the plugin, runs
CTest by default, and creates `artifacts/PerfectComms-OBS-win-x64.zip`.
`-SkipTests` explicitly skips CTest. Optional `-ObsRoot`, `-ObsSource`, and
`-BuildDirectory` select existing runtime/source roots and the build directory;
caller-supplied SDK/runtime roots are not hash-verified downloads.

MSVC builds statically link the C/C++ runtime. Before uploading the ZIP, CI runs
`scripts/verify-release-assets.py --pe-no-private-runtime` against the plugin DLL
to reject unbundled compiler-runtime dependencies.

The script checks the extracted ZIP for `plugins/perfect-comms-obs/perfect-comms-obs.dll`,
the README, GPL/LGPL texts, and the scoped GPL conversion notice. It does not
install anything. See [installation by OBS version](native/obs-plugin/README.md)
for the modern, portable, and OBS 32 locations.

Close OBS and Among Us before adding `-TestRuntimes`, as CI does. This option
uses the current user's local voice pipe and downloads the SHA-256-pinned
OBS 33.0.3 source and runtime. The tests load the packaged DLL with both
versions of libobs in a temporary folder. They check discovery with an old
copy present, source registration, connection failures, reconnection, and
stereo audio delivery. They do not test recording sync in the OBS frontend.

The native-helper workflow builds/uploads `obs-plugin-win-x64`; the release
workflow publishes `PerfectComms-OBS-win-x64.zip` alongside the existing desktop
assets as an optional download. Starlight remains a separate managed-only DLL
with its existing packaging guards. This plugin build does not establish local
Linux/macOS rebuilds or compatibility with other OBS versions.

## Release assembly

The tag workflow downloads the complete desktop helper matrix and invokes:

```bash
bash scripts/package-release.sh Release
```

For a local desktop package, stage every artifact generated by the helper
workflow under `Libs/pc-capture`, `Libs/dsp`, and `Libs/pion`, then run
`scripts/package-release.ps1`. Desktop packaging requires all three helpers,
the desktop APM libraries, and the Windows x64 and Linux x64 Pion
libraries; the universal macOS Pion dylib is already sealed inside the signed
helper app. Missing or empty files are a hard error.

Build the managed Android release DLL with either command:

```bash
bash scripts/package-starlight.sh Release
```

```powershell
pwsh scripts/package-starlight.ps1 -Configuration Release
```

Both commands create exactly `artifacts/PerfectCommsStarlight.dll`. The managed
media stack and its pinned managed dependencies are merged into that assembly
at build time. The DLL also embeds the Perfect Comms license, Starlight
third-party notices, and the complete SIPSorcery license. Validation rejects
native payloads, unmanaged imports outside Starlight's exact capture ABI,
executable extraction, unexpected sibling DLLs or archives, and any output
other than the single managed assembly. The Android release asset is
`PerfectCommsStarlight.dll`. It is not an APK and contains no native Android payload.
The DLL remains a GitHub release asset. Android players get Perfect Comms
through the Starlight app without manually installing the DLL.

Desktop packaging publishes `PerfectComms.dll`. The desktop DLL embeds its
cross-platform native helpers, managed runtime dependencies, and complete
third-party notices. BepInEx remains an external desktop runtime requirement
and is never downloaded, staged, or published by the release workflow.

On a deeply nested Windows checkout, set `PC_CARGO_TARGET_DIR` to a short Git
Bash path such as `/d/pc-target` before running `scripts/build-helpers.sh` to
avoid the legacy MSVC/CMake `MAX_PATH` limit.

GitHub only publishes release assets after the managed tests, native quality
gate, cross-platform helper builds, DSP smoke tests, and shared-core RTC
loopback all succeed for that exact tagged commit. The workflow also rejects a
tag that is not the current `main` tip, or whose version does not exactly match
the project, plugin, assembly, file, and informational versions.

### Reference-only API package

A desktop managed build produces the reference assembly and XML documentation used by the developer package. Package and smoke-test it without staging native release assets:

```bash
dotnet build PerfectComms.csproj -c Release
bash scripts/package-api.sh Release
```

On Windows, use `pwsh scripts/package-api.ps1 -Configuration Release`. Both commands create `artifacts/PerfectComms.Api.<PerfectCommsApiPackageVersion>.nupkg`, validate that it contains only `ref/net6.0` compiler assets, compile a real consumer through `PackageReference`, and fail if `PerfectComms.dll` is copied to that consumer's output. Desktop release packaging runs the same gate automatically.

Tagged releases publish the package through NuGet.org Trusted Publishing. One-time repository setup is required:

1. Set the GitHub Actions repository variable `NUGET_USER` to the NuGet.org profile name that owns the package.
2. In that NuGet.org account's **Trusted Publishing** settings, add a GitHub Actions policy for owner `artriy`, repository `Perfect-Comms`, and workflow file `release.yml`. Do not set an environment unless the publish job is updated to use the same environment.

The workflow requests only a short-lived OIDC credential; no long-lived NuGet API key is stored.

### GitHub release rehearsal

Before tagging, open **Actions -> Release -> Run workflow** and run it against
`main`. A manual run never creates a GitHub Release. It runs the complete
managed, native, RTC, desktop, Starlight, and packaging gates, then uploads
four Actions artifacts for 14 days:

- `PerfectComms-standalone-dlls-*`, containing the desktop `PerfectComms.dll`;
- `PerfectComms-Starlight-testers-*`, containing the Android release DLL `PerfectCommsStarlight.dll`;
- `PerfectComms-OBS-*`, containing the optional `PerfectComms-OBS-win-x64.zip` OBS plugin;
- `PerfectComms-api-nuget-*`, containing the reference-only `PerfectComms.Api.<PerfectCommsApiPackageVersion>.nupkg`.

### Publishing a release

1. Set `<Version>` and `<InformationalVersion>` to `X.Y.Z` and
   `<AssemblyVersion>` and `<FileVersion>` to `X.Y.Z.0` in both
   `PerfectComms.csproj` and `PerfectComms.Starlight.csproj`, set
   `VoiceChatPluginMain.Version` to `X.Y.Z`, update `PluginVersion` in
   `Starlight/DependencySanitizer/Program.cs` to `new(X, Y, Z, 0)`, and set
   `<PerfectCommsApiPackageVersion>` to the immutable NuGet version published for that API contract.
2. Add the matching `## Perfect Comms vX.Y.Z` changelog entry, commit the changes
   on `main`, and wait for every workflow triggered by that push.
3. Run the manual Release rehearsal and inspect its packaged artifacts.
4. Create and push tag `vX.Y.Z` on that tested `main` commit.

The tag run repeats every gate, verifies the tag is the current `main` tip,
and checks the desktop and Starlight versions against the tag. Each GitHub
Release includes `PerfectComms.dll`, `PerfectCommsStarlight.dll`, and the
optional `PerfectComms-OBS-win-x64.zip`. Missing assets block publication.
The release notes come from the matching `CHANGELOG.md` section. The
reference-only API package goes to NuGet.org using OIDC, not GitHub Releases.

The Docs workflow rebuilds the site from `main` after a successful tag release
so the download links include the new assets. Run `npm ci` and `npm run dev`
in `docs/` to preview it locally.
