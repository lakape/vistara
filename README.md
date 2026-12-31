<img src="assets/icon.svg" width="64" height="64" alt="">

# Vistara

Scan your home, rearrange the furniture that is really in it, change light and colours, and walk through the result in VR.

[![CI](https://github.com/lakape/vistara/actions/workflows/ci.yml/badge.svg)](https://github.com/lakape/vistara/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/lakape/vistara)](LICENSE)

[Features](#features) · [Getting Started](#getting-started) · [Development](#development) · [Documentation](#documentation) · [License](#license)

> **Pre-alpha.** Nothing to install yet. The features below are the goal, and [the plan](docs/plan.md) shows what is done.

## Features

- **Scan and edit at once:** the furniture in a scan is separate from the start. Move it, resize it or delete it, and the wall and floor behind it are there.
- **Light and colours:** repaint walls, swap floors, place lamps and change the time of day.
- **Furniture from the web:** add a 3D file, the link of a shop or a product photo with its dimensions to the scanned room. A photo becomes a real 3D model on your own computer.
- **Tell an AI what you want:** connect Claude Code or another AI program, and it draws rooms, moves walls and furnishes them in the open Studio while you watch.
- **Walk through it:** from room to room in VR or on the desktop, with changes shared live between both.
- **Stays with you:** no account, no cloud, no telemetry. Scans never leave your devices.
- **English & German:** English by default, switchable to German in the app.
- **Metric & imperial:** metres and centimetres, or miles, feet and inches.

## Getting Started

There is no release yet.

## Development

```sh
nix develop
./check
```

The Studio, the VR app and the Android app are the Unity project in `unity/`. To build them, run `nix develop .#release -c scripts/pack photos`, then the methods of `Vistara.Editor.Builds` in Unity, then `scripts/pack <version>` in the same shell. It puts everything into `dist-release/`. `gh workflow run release -f version=v0.1.0-dev.1` does all of that on GitHub and puts the packages into a draft.

The iPhone app is in `ios/` and needs a Mac with Xcode: `ios/test` builds and tests it. *My home* in it is made with Unity and optional:

1. Run `Vistara.Editor.Builds.Ios` in Unity, on any system. It exports an Xcode project to `unity/Build/iOS`, with `VISTARA_SIMULATOR=1` one for the simulator.
2. On the Mac, run `ios/unity <folder of the exported project>`. It puts the framework into `ios/Frameworks/`, and every build of the app takes it from there.

## Documentation

- [Plan & Roadmap](docs/plan.md)
- [Features](docs/features.md)
- [Architecture](docs/architecture.md)
- [UI Design Rules](docs/design.md)
- [Changelog](CHANGELOG.md)

## License

[Apache-2.0](LICENSE)
