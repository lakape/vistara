# Vistara

Phase: pre-alpha
Rules: fast

Scan a home, change it, walk through it in VR. `docs/architecture.md` has the parts and the decisions, `docs/plan.md` the current phase.

## Commands

- `nix develop`, then `./check`. CI runs the same.
- Without Nix, turn on the commit hooks once: `git config core.hooksPath .githooks`

- After a change of the format: `VISTARA_WRITE_FIXTURES=1 dotnet test core/test` rewrites the samples in `fixtures/invented/`, and `format` goes up once there are files to keep.
- Unity project: `unity/`, version in `unity/ProjectSettings/ProjectVersion.txt`. `unity test unity --mode PlayMode` runs its tests, not in CI. `Vistara.Editor.Setup.Run` writes the project settings, materials and the scene: change them there. `Vistara.Editor.Builds` builds the Studio, the VR app and the Android app. The OpenXR package adds `m_configObjects` to `EditorBuildSettings.asset` in an open editor: leave that out of commits. A new file in `core/src` needs the `.meta` that Unity makes for it.
- iPhone app: `ios/test` on a Mac with Xcode, also in CI. Your signing team goes into `ios/Local.xcconfig` (`DEVELOPMENT_TEAM = ...`), never into the project. `ios/unity <exported Xcode project>` builds the part made with Unity into `ios/Frameworks/`, which is never committed. The app and its tests must work without it, as in CI.

## This repository is public

- Nothing in it may point to a contributor: no names, addresses, paths, networks or own devices, also not in issues, commits, test names and measurements. Name a performance profile, not a device.
- No real scans, photos, floor plans or screenshots of real rooms. Invented test data goes to `fixtures/invented/`.
- `scripts/privacy` finds the leaks a machine can find. Look at every image yourself before it is committed.
- Words that only you must avoid go into `~/.config/vistara/blocklist`, one regular expression per line. Never add them to the repository.
- Docs state a decision as it is now, without its history.

## Texts

Every text of the apps is in `texts/en.json` and `texts/de.json`, with the same keys and placeholders.
