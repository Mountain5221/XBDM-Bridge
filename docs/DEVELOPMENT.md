# Development

Prerequisites: Git, PowerShell 7, stable .NET 10 SDK. global.json requests 10.0.100 minimum with latestFeature roll-forward within 10.0; prereleases are excluded. CI installs a stable 10.0.x SDK.

From the repository root:

    pwsh -NoProfile -File ./scripts/validate.ps1

On Linux x64 the same script builds and tests the headless projects only. Use a glibc-based distribution. To run just the headless tests on either platform, use `dotnet test tests/XbdmBridge.Tests -c Release`.

On Windows, the individual stages are:

    dotnet --info
    dotnet restore XbdmBridge.slnx
    dotnet build XbdmBridge.slnx -c Release --no-restore
    dotnet test XbdmBridge.slnx -c Release --no-build --no-restore
    dotnet run --project src/XbdmBridge.Cli -c Release --no-build -- --help
    dotnet run --project src/XbdmBridge.Cli -c Release --no-build -- --version

On Windows, run the desktop app with `dotnet run --project src/XbdmBridge.App -c Release --no-build`. The CLI provides foreground capture, offline analysis, recorded comparisons and retained-file extraction. The retired `serve` command exits 1 with a diagnostic; help and version exit 0. The validation script checks these exit codes, help/version output, and representative ignore paths. Restore requires NuGet access. The CLI capture test runs a child process against a loopback mock and verifies its finalized journal. The test suite requires no Xbox SDK/runtime binaries or Xbox.

## Release packages

For a new release, set the version in `Directory.Build.props` and replace [RELEASE_NOTES.md](RELEASE_NOTES.md) with only the changes since the last release. The first line must read `## What's new in XBDM Bridge <version>` using the project version. The package script checks this heading before building.

After the release changes land on `main`, select **Actions → Build release packages → Run workflow** on that branch. The Windows and Ubuntu jobs run the same validation and package checks as pull requests. Each extracts its archive, runs the CLI and verifies the runtime notices. A successful manual run provides two artifacts, `XbdmBridge-win-x64` and `XbdmBridge-linux-x64`. Each contains the archive, its `.sha256` file and the release notes from the same revision.

Download both artifacts from the same successful run. From an empty folder on Linux, replace `RUN_ID` with the run number from the Actions URL and check the hashes.

```sh
gh run download RUN_ID
(cd XbdmBridge-win-x64 && sha256sum -c *.sha256)
(cd XbdmBridge-linux-x64 && sha256sum -c *.sha256)
cmp XbdmBridge-win-x64/RELEASE_NOTES.md XbdmBridge-linux-x64/RELEASE_NOTES.md
```

Publishing is a separate manual step. Use the tested commit for the tag, the four archive and checksum files as release assets and one copy of `RELEASE_NOTES.md` as the release body. Update the README download links once the assets are live.

## Local packaging

Use a serviced .NET 10 SDK for distribution. SDK 10.0.405 targets runtime 10.0.16. Check `dotnet --version` in the checkout before publishing. Updating the shared runtime alone does not refresh self-contained builds.

Before each release, check the [current .NET 10 servicing release](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and review the minimum in `Copy-RuntimeNotices` in `scripts/publish.ps1`. The script checks the published runtime configurations and rejects mismatched versions or versions below 10.0.16. This is an offline minimum check. It does not discover future patches.

The package includes the matching runtime pack licenses under `licenses/`, including the Core runtime third-party notices. Publication stops before archive creation if required files are missing or empty. Use a fresh output folder when retrying.

`pwsh -NoProfile -File ./scripts/publish.ps1` publishes the desktop app and CLI as one self-contained Windows x64 folder at `artifacts/publish/XbdmBridge-<version>-win-x64`, with `LICENSE.txt` and the release documentation: [RELEASE_README.md](RELEASE_README.md) copied as `README.md`, plus `GETTING_STARTED.md`, `TRANSPORT.md`, `PRIVACY.md` and `PROTOCOL_EVIDENCE.md`. Public packages omit debug symbols. The release README is written for downloaded copies; keep it in step with the app. The script fails if any of these files links to a relative file that is not in the published folder. Add `-Zip` for a zip beside it, or `-Output <folder>` for another location. The folder runs without an installed .NET runtime: start `XbdmBridge.App.exe`, or run `XbdmBridge.Cli.exe --help`. The script runs no tests (run `validate.ps1` first), refuses to overwrite earlier output, and creates no tag or release. The version comes from `Directory.Build.props`.

On Linux x64, run the validation script first, then publish and check the extracted CLI.

```sh
pwsh -NoProfile -File ./scripts/publish.ps1 -Runtime linux-x64
tar -xzf artifacts/publish/XbdmBridge-*-linux-x64.tar.gz
cd XbdmBridge-*-linux-x64
./XbdmBridge.Cli --version
./XbdmBridge.Cli --help
```

The Linux package contains the self-contained CLI, the [Linux README](LINUX_README.md), the same user guides and the Core runtime notices. The script writes a folder and a tar.gz archive beside it to preserve executable permissions. Use a fresh output folder or pass `-Output`. Linux publishing requires `tar` and a Linux x64 host for the executable check.

On Windows, default storage is `%LOCALAPPDATA%\XbdmBridge` wherever the app runs, so source builds and downloaded copies share recordings. Version 1.1.0 and earlier used the checkout when running inside it. If recordings, saved files or notes remain there, **Recordings** and the CLI `recordings` command show where they are. Nothing is moved automatically. Close the app and move the checkout's `captures-local`, `sessions-local` and `data` folders to the new location, merging any folders that already exist. To keep using the checkout, choose **Settings → Custom local folder** and select it. Each build output folder has its own storage setting.

## Local research

Keep reference archives outside Git, preferably in a separate absolute research root. ResearchPaths describes five local-only locations: references-local, captures-local, sessions-local, profiles-local and data. The type does not create directories or grant filesystem access. Root-level copies under the checkout are ignored, but ignore rules are not a security boundary. Never force-add private material. Current builds record local JSONL journals and reopen portable JSON archives. The desktop retains supported transfer payloads and annotations in its configured local research root.

Run `pwsh -NoProfile -File ./scripts/proxy-stress.ps1` for a focused loopback stress check. Record the revision, environment, commands, results and limitations in the pull request.

## Secret check

Install [Gitleaks 8](https://github.com/gitleaks/gitleaks/releases) and put it on `PATH`. Turn on the pre-commit hook once per clone:

    git config core.hooksPath .githooks

The hook runs `scripts/check-secrets.ps1` on staged changes and blocks the commit if it finds a possible secret. It also blocks the commit when Gitleaks or PowerShell 7 is missing. Run the script yourself to check at any time, or add `-History` to check every commit in the clone. The check runs locally.

`.gitleaks.toml` adds a rule for 32-character hex values, the shape of a console CPU key. A GUID without hyphens or an MD5 hash also matches. For synthetic values, prefer `0123456789abcdef0123456789abcdef`, which is allowed. The check does not read binary files or recognize recordings, and `git commit --no-verify` skips it. Review staged files as well.

## Decisions

- Core has no project dependencies. Server references Core, and CLI and App use Server. The Windows-targeted WPF app stays separate from headless tests. SQLite and extension assemblies are deferred until real use.
- .NET 10, nullable, deterministic builds and warnings-as-errors. xUnit v2 and runner/Test SDK versions are explicitly pinned. Transitive lock files are not used.
- Typed IDs and immutable byte-range metadata keep recording separate from parsing. The relay never depends on a decoder; offline readers interpret recordings afterwards.
- The listener is loopback-only, port 730 by default, or an available port when set to 0 (tests use 0). Queue, capture, line and deadline limits are bounded defaults chosen by the bridge, not protocol facts.
- GitHub Actions validates the full solution on Windows and the CLI on Ubuntu x64 for pull requests and pushes to `main`. The Linux job also extracts and runs the self-contained package. Run `validate.ps1` locally before opening a pull request.
