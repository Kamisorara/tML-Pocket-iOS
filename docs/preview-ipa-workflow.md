# Automatic Preview IPA prereleases

Every push to any branch runs **Preview IPA prerelease**. It builds the current
launcher in Release configuration, then publishes a new GitHub **prerelease**
containing:

- `tModLoader-Preview-<version>-<build>-bundled.ipa`
- `tModLoader-Preview-<version>-<build>-game-free.ipa`
- `SHA256SUMS.txt`

Both IPAs include the experimental CoreCLR JIT backend and Mono JITless mode.
They have ad-hoc signatures and must be re-signed by a sideloading tool before
installation. No Apple certificate, personal profile or device list is published.
The existing development JIT companion/debugger is still required for this
experimental backend; AltServer-only JIT compatibility has not been verified.

Prerelease tags are `preview-<workflow-run-id>-<attempt>`, with the exact pushed
commit as their target. Branch names are not used as shell commands or release
tags. Pushes to tags do not trigger another build. Builds are not canceled when
another commit arrives, so each successful branch push gets its own prerelease.
The workflow can also be started manually from Actions.
Checkout explicitly skips submodules, including `website`; the IPA build does
not require website sources or submodule credentials.

## One-time bundled-game input

The game files are excluded from git. Before the first workflow run:

1. Create a **draft** release in this repository with tag `preview-build-inputs`.
2. Attach a copy of `dist/tModLoader-Preview-0.1.27-48.ipa` named
   **`preview-base.ipa`**. Keep the draft as the build input; do not publish it.
3. Push the workflow, or rerun a previously failed run after attaching the file.

With an authenticated GitHub CLI, the equivalent is:

```sh
gh release create preview-build-inputs --draft --title "Preview build inputs" \
  --notes "Pinned game payload used by the Preview IPA workflow. Keep this release as a draft."
input_dir=$(mktemp -d)
cp dist/tModLoader-Preview-0.1.27-48.ipa "$input_dir/preview-base.ipa"
gh release upload preview-build-inputs "$input_dir/preview-base.ipa"
rm -r "$input_dir"
```

The expected SHA-256 is stored in `scripts/launcher-channels.json` under
`preview.artifact_sha256`. CI verifies that hash and the complete Legacy
baseline before extracting `BundledGames`. It never copies a provisioning
profile from the input. The bundled output must pass the same baseline checks
and stay at or below 300,000,000 bytes. The game-free IPA is checked separately
for the absence of bundled games and profiles.

No additional repository secrets are needed: the download uses the built-in
`GITHUB_TOKEN`. Both the build and publishing jobs require `contents: write`:
GitHub only exposes draft releases to callers with push access, so a read-only
build token reports `release not found` even when the draft exists. Checkout
does not persist credentials. Keep the input release as a draft. Leave the
bundled-game input disabled to build a smaller game-free dual-runtime IPA for
launcher, JIT acquisition and native probe testing; import game files after
installation.
Fork pull requests do not run this workflow. A missing or
incorrect seed input fails the build before compiling the runtime.

## Toolchain and caching

The workflow uses an Apple Silicon `macos-15` runner, .NET SDK/workload set
10.0.100 and Xcode 26.0.1. If the runner image stops providing that Xcode version,
set the repository variable `PREVIEW_XCODE_VERSION` to an installed compatible
26.0 version. Update the SDK/workload and Xcode together for other versions.

CI writes a workspace `global.json` pinning SDK 10.0.100 with roll-forward
disabled and checks the selected version before installing workloads. Installing
an SDK with `setup-dotnet` alone does not prevent the CLI from selecting a newer
SDK already on the runner. The pin applies to subsequent builds in this job;
local SDK selection is unchanged.

CoreCLR is built from the pinned source using the existing iOS JIT scripts.
Its staged framework is cached by runner architecture, Xcode selection and
runtime build/patch scripts. The managed and native launcher hosts are rebuilt
from the current commit even on cache hits. The first build is substantially
slower than subsequent builds.

Artifacts are retained for 14 days in Actions as well as attached to the
prerelease. Published prereleases are not marked as the latest stable release.
The frozen Ather2D release IPAs and the XR build-43 archive are never overwritten.

## Local packaging check

After building the experimental app with the existing build scripts:

```sh
python3 scripts/package-preview-prerelease.py \
  --app .artifacts/coreclr-release/bin/RotatingArtLauncher.iOS/release_ios-arm64/RotatingArtLauncher.iOS.app \
  --game-source dist/tModLoader-Preview-0.1.27-48.ipa \
  --output .artifacts/preview-prerelease
```
