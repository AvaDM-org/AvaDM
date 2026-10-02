# Pre-release updates (issue #70)

Goal: test a build through the real updater without making it the latest stable release. A Settings toggle makes the update
check offer pre-releases.

## Decisions

| Question | Decision |
| --- | --- |
| What does the check offer with the toggle on? | The newest published release **by version**, stable or pre-release. A tester on `4.2.0-rc.1` is offered stable `4.2.0` when it ships. |
| How are pre-releases made? | By hand on GitHub (a release with "pre-release" ticked). `release.yml` is **not** changed in this issue, so it still only builds `vX.Y.Z` tags. |
| Default | Off. |
| Downgrades | Never. Turning the toggle off while on a pre-release offers nothing until a newer stable exists. |

Consequence of "by hand": the app side can be unit-tested, but an end-to-end test needs a release whose assets (named like the
stable ones, with the version in the name) were built and uploaded manually. Revisit a `release.yml` change when that gets tedious.

## Behaviour

- **Off**: exactly today. `GET /repos/AvaDM-org/AvaDM/releases/latest` (never returns drafts or pre-releases).
- **On**: `GET /repos/AvaDM-org/AvaDM/releases?per_page=30`. Drop drafts and tags that are not a version, pick the highest by
  semver precedence. One request either way, so the 60/hour unauthenticated rate limit is not a concern. GitHub orders the
  list by creation date, not version, which is why the highest is picked by comparing, not by taking the first.
- The rest of the flow (asset matched by channel suffix, `SHA256SUMS.txt` verification, apply, relaunch) is untouched; asset
  suffixes such as `-win-x64-setup.exe` match whatever precedes them.
- The startup check and "Check now" both read the toggle.

## Version model

`System.Version` cannot express `4.1.1-rc.1`, and `AssemblyVersion` drops the suffix, so:

- New small type `ReleaseVersion` (major, minor, patch, pre-release identifiers) in `Services/`, with `TryParse` (strips a leading
  `v` and any `+build` metadata) and `IComparable` following SemVer 2.0 precedence: a version with a pre-release is lower than
  the same version without; identifiers compare numerically if both numeric, numeric lower than alphanumeric, otherwise
  ordinally; a shorter list is lower when the rest is equal.
- The running version comes from `AssemblyInformationalVersionAttribute` (`-p:Version=4.1.1-rc.1` puts `4.1.1-rc.1+<sha>` there),
  falling back to the assembly version, then `0.0.0`. `CurrentVersionDisplay` shows the same value (so About shows `4.1.1-rc.1`),
  keeping "what Settings shows is what the check compares".
- `Normalize` and the 3-part `Version` workaround go away.
- Anything that does not parse (`nightly`, `v4.1`) is skipped when scanning the list. A 2-part tag is not a release.

## Code changes

1. `ReleaseVersion` + tests (precedence table below).
2. `UpdateService.CheckForUpdateAsync(bool includePrereleases, CancellationToken)`: pick the endpoint, add `prerelease` and `draft` to
   `GitHubRelease`, pure `SelectRelease(IEnumerable<GitHubRelease>)` for the selection so it is testable without HTTP.
   `UpdateCheckResult` gains `IsPrerelease` for the UI label.
3. `UiPreferencesRepository.IncludePrereleasesKey = "IncludePrereleases"`, read in `LoadStoredPreferences` next to the other
   update pref, passed through `MainWindowViewModel` to `SettingsViewModel`. Missing or unparseable = off.
4. `SettingsViewModel.IncludePrereleases` (observable, saved with `SavePreferenceAsync`, like `AutoUpdateEnabled`); both check
   paths pass it to the service.
5. `SettingsView.axaml`: a switch row between "Check for updates on launch" and "Check now" in the UPDATES group
   (the existing `last` class stays on "Check now"). Title "Include pre-release versions", helper "Get test builds before
   they are released. They can be unstable." Update card title and toast add "(pre-release)" when `IsPrerelease`.
6. Docs in the same commit as the UI: `docs/DESIGN.md` settings table, the CLAUDE.md Auto-update section (endpoint now depends
   on the toggle; the `/releases/latest` note), CHANGELOG.

## Open points (small, my proposal unless you say otherwise)

- **Changing the toggle**: if no update is downloading or installing, re-run a (non-silent) check straight away so the card and
  status text reflect the new setting. Without it the card keeps showing the result from the old setting until the next check.
- **Changelog version**: this is a feature, so `## [4.2.0] - Unreleased`. The #69 fix branch opens `4.1.1`; the two sections will
  conflict trivially when the second branch merges.

## Tests

`ReleaseVersion` precedence (from the SemVer spec): `1.0.0-alpha < 1.0.0-alpha.1 < 1.0.0-alpha.beta < 1.0.0-beta < 1.0.0-beta.2 <
1.0.0-beta.11 < 1.0.0-rc.1 < 1.0.0`, `4.1.1-rc.1 > 4.1.0`, `4.1.1-rc.1 < 4.1.1`, `v` prefix and `+build` ignored, junk rejected.
`SelectRelease`: skips drafts and junk tags, picks the highest regardless of list order, stable beats its own pre-release, empty
list gives null. Toggle default off and round trip through the preferences store. Manual: the Windows installer channel with a
hand-made pre-release, toggle on and off.
