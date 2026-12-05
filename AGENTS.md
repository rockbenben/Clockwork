# AGENTS.md

Clockwork is a Windows-only WPF tray application targeting .NET 10. It ships as a per-user x64 installer and as self-contained or runtime-dependent portable ZIPs for x64 and ARM64. This file is the repository agreement for coding agents. Tool-specific instruction files should point here.

## Before editing

- Check `git status --short` and recent `git log`. Preserve existing edits and staging. Match the surrounding style and keep the change focused on the requested task.
- Read [CONTRIBUTING.md](CONTRIBUTING.md) for the repository layout and development workflow, and the relevant sections of the [English](docs/USAGE.md) and [Chinese](docs/USAGE.zh.md) usage guides for product behavior.
- Check [CI](.github/workflows/ci.yml) for the actual build, test, and release gates.
- For WPF layout, DPI, activation, tray, or test harness changes, consult the `wpf-desktop` skill's relevant pitfalls and development-switch sections when available.

## Implementation constraints

- Preserve PerMonitorV2 behavior. Use `WindowSizing` and `VisualTreeHelper.GetDpi` as appropriate to read the current monitor's work area and DPI. Every `SizeToContent` window needs a work-area-based height cap and a conservative XAML `MaxHeight` fallback. Cap the scrolling body separately and keep action buttons outside it.
- Keep the existing foreground and z-order guards. Never call `SetWindowPos` on a `Topmost` window.
- Preserve single-instance behavior, config resolution, and startup behavior. Configuration and state live next to the portable executable or under `%APPDATA%\Clockwork\`. Run tests against isolated data and instances, without changing user files, startup entries, or the running app.
- Put first-run defaults in `RootConfig.Default()` and new-item defaults in the corresponding editor. When a default changes, verify both fresh config and old config that omits the field. Omitted fields must retain their previous behavior.
- Keep the application offline except for user-initiated or explicitly enabled update checks. Do not add telemetry, cloud calls, or silent network activity.
- Preserve confirmations and report failures for destructive actions such as deleting entries, releasing ports, or removing startup items. Add a prompt, extra step, or notification only to address a demonstrated risk or confusion.

## Localization and documentation

- Add each UI string to the neutral Simplified Chinese `Strings.resx` and all 17 satellites in `app/Resources/`. Supply a nonempty translation in each file and keep placeholders and parameter order consistent. Follow local punctuation and number formatting.
- Update the relevant [README](README.md), [Chinese README](README.zh.md), and both usage guides in the same change as user-visible behavior. Keep the README summaries short and put detailed instructions in the guides.
- Use comments to explain why an implementation choice matters. Avoid hardcoded line numbers, test counts, release versions, and session notes. Label historical references clearly and preserve past plans and research in `docs/superpowers/` and `docs/research/`.

## Verification

Start with the narrowest relevant check, then run the local build and test gate on Windows with the SDK selected by [global.json](global.json). The MTP minimum catches runs that execute zero tests.

```powershell
dotnet build app/Clockwork.csproj -c Debug
dotnet test --project app.Tests/Clockwork.Tests.csproj -c Debug -- --minimum-expected-tests 1
```

- Run `--smoke` from the built `Clockwork.exe` before completion, including after XAML or window-option changes. Run `--selftest` when the modal dialog chain changes. Use fresh verdict markers to confirm results. See [self-checks](CONTRIBUTING.md#self-checks) for executable switches, marker files, and screenshot options.
- Use a separate Windows test machine or CI for checks that open a full-screen topmost overlay or install a real global mouse hook. This includes the unfiltered smoke check, the full test suite, and `--hookprobe`. For a targeted smoke check, `CW_SMOKE_WINDOWS` selects window name prefixes. Choose windows that avoid the overlay on a workstation in use.
- For layout changes, use the normal window opening path to verify that action buttons fit the actual monitor work area. The screenshot harness sets its own height cap and can render content that is outside the visible screen. For real key delivery, `--keysend` needs the foreground. Treat an unavailable foreground as a skipped check.
- Check localization tests and resource coverage. Run `python tools/audit_comment_refs.py` after renames or documentation edits. Review the findings and account for historical references and example paths before changing anything.
- Run `git diff --check` and report which checks ran, which were skipped, and whether anything was pushed or released.

## Commits and releases

- After a Git task with file changes, make one local commit with a one-line English Conventional Commit title. Include only this task's changes and skip empty commits. Keep build outputs, screenshots, logs, local settings, temporary configs, and files under `.qoder-credits/` out of commits.
- Get explicit maintainer approval before pushing, tagging, publishing a release, or changing published assets. Correct a published defect with a new version and preserve existing assets.
- The `vX.Y.Z` tag supplies the build version, and CI requires the tagged commit to be in `main`'s history. Keep publication automatic after the mechanical checks. The `release` environment records deployments and should require no human approval. Check its live settings before reporting which protection rules are active.
- CI runs tests and self-checks, packages the release assets once, and verifies both ARM64 ZIPs on native Windows ARM64 before uploading the same assets to a draft. Before publication, Linux compares the draft checksum manifest with the packaged manifest, verifies that `SHA256SUMS.txt` covers every downloadable release asset and checks it with `sha256sum -c`. Use LF line endings for the checksum file. Publication sets `make_latest` and checks `releases/latest`.
- Before a release, check outdated and vulnerable packages with `dotnet list package --outdated` and `dotnet list package --vulnerable --include-transitive`, and review GitHub Action majors manually. Keep Dependabot disabled. For release changes, recheck the derived version and verify the published latest release and assets separately from the workflow result.
