# Vistara

Phase: pre-alpha
Rules: fast

Scan a home, change it, walk through it in VR. `docs/architecture.md` has the parts and the decisions, `docs/plan.md` the current phase.

## Commands

- `nix develop`, then `./check`. CI runs the same.
- Without Nix, turn on the commit hooks once: `git config core.hooksPath .githooks`

## This repository is public

- Nothing in it may point to a contributor: no names, addresses, paths, networks or own devices, also not in issues, commits, test names and measurements. Name a performance profile, not a device.
- No real scans, photos, floor plans or screenshots of real rooms. Invented test data goes to `fixtures/invented/`.
- `scripts/privacy` finds the leaks a machine can find. Look at every image yourself before it is committed.
- Words that only you must avoid go into `~/.config/vistara/blocklist`, one regular expression per line. Never add them to the repository.
- Docs state a decision as it is now, without its history.

## Texts

Every text of the apps is in `texts/en.json` and `texts/de.json`, with the same keys and placeholders.
