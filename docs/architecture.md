# Architecture

Nothing is built yet. This is the intended structure. Items marked *unproven* depend on the trials in [plan.md](plan.md).

## Parts

```mermaid
flowchart LR
    P[iPhone scan app] -->|scan| S[Studio: Windows, macOS, Linux]
    C[Photos, drone, floor plans, furniture] --> S
    S <-->|live, local network| V[VR app]
    S <-->|local network| A[Android app]
    S --- F[(Project folder)]
```

| Part | Built with | Job |
| --- | --- | --- |
| Core (`core/`) | plain C# | Project and scan format, edits with undo, units. Every C# app uses it. |
| Studio | Unity, C# | Holds the project, edits it, does the heavy work, renders for a connected headset |
| VR app | Unity, C#, OpenXR | Walk and edit in VR, on the headset alone or rendered by the PC. Shares its code with the Studio. |
| iPhone app | Swift, RoomPlan, ARKit, Metal | Scan, reconstruct on the device, view. Needs LiDAR. |
| Android app | Unity, C# | Photos, viewing, sending furniture |
| Reconstruction tools | separate processes | Photos to 3D. A crash never takes the Studio down, and each tool can be replaced. |

## A room is 3 layers

1. **Shell:** walls, floors, ceilings, doors and windows as clean geometry with real dimensions.
2. **Objects:** every piece of furniture and every lamp on its own, whether scanned or added.
3. **Original scan:** kept unchanged, to compare with and to rebuild from.

A raw scan is one connected surface. The import splits it without asking the user:

1. **Find:** RoomPlan supplies walls, openings and a box with a category for each piece of furniture. Masks from the photos refine the edges.
2. **Split:** each piece becomes its own object with its own mesh and texture.
3. **Fill:** the shell continues behind and below each object, with material grown from the visible part.
4. **Close:** sides the camera never saw get a simple surface.
5. **Relight:** the light of the day of the scan is estimated and taken out of the textures. Windows and lamps that were found become light sources.

This is *unproven* in the quality we want. Hidden sides are always a guess, and glass, mirrors and strong shadows will show errors first. A wrong split can be corrected by hand, but the normal case needs no correction.

## Reconstruction

- The iPhone reconstructs its own scan, so a room can be seen without a computer (*unproven* for whole homes).
- The Studio rebuilds the same scan in higher quality from the original photos and depth.
- Devices that cannot reconstruct send their photos to the Studio, which does it for them.
- Photos carry no scale. Without LiDAR, one measured distance sets it.
- Candidate for camera positions: COLMAP (BSD).

## Data

- A project is an ordinary folder without a database:
  - `project.json`: rooms, materials, furniture, lights, daylight
  - `assets/`: models and textures, named by the hash of their content
  - `scans/<id>/`: `scan.json`, `mesh.ply`, `photos/`, `depth/`. `scan.json` is written last and says that the scan is complete.
  - `cache/`: can be rebuilt at any time
- `core/src/Project.cs` and `core/src/Scan.cs` define both files, `fixtures/invented/` has a sample of each. Apps in other languages test against the samples.
- Right-handed, Y up, as in glTF and ARKit. Unity converts at its own border.
- `mesh.ply` is binary little endian: vertices as float x, y, z, faces as a list of int with a uchar `class` (0 none, 1 wall, 2 floor, 3 ceiling, 4 table, 5 seat, 6 window, 7 door).
- A file with a newer `format` is refused, so an older app never drops what it does not know.
- Files always store metres. Metric or imperial is a display setting, so a project looks the same to everyone who opens it.
- Models are glTF.
- Every object keeps its original size next to its current one.
- An edit holds the changed parts before and after. Undo and sync use the same edits, and undo leaves what someone else changed since.
- The Studio holds the valid state. When two devices change the same object, the last change wins, and an object someone is holding is locked for the others.
- A headset keeps a copy, works without the Studio and syncs later. [sync.md](sync.md) has the protocol.
- `sync.json` in a project folder has the id of the project. On a device that is not the Studio it also has the last state and the edits that are still to be sent, in place of `project.json`.

## Privacy

- Everything stays on the user's devices. No account, no telemetry, no silent upload.
- Devices pair with a code and talk encrypted over the local network.
- An outside service is only ever opt-in and never receives a scan.
- Locations are removed from photos in every export. Logs contain no paths and no device names.
- Tests and screenshots use invented rooms only. `scripts/privacy` guards the repository before each commit and in CI.

## Decisions

- **Unity** drives the Studio, the VR app and the Android app from one code base. It needs a licence for CI and does not build in the Nix shell, so shared logic lives in plain C# that is tested without Unity.
- **The iPhone app is native.** It uses RoomPlan, ARKit and Metal directly.
- **Rooms and furniture are meshes.** They can be split, relit and drawn on a standalone headset.
- **Headsets are reached through OpenXR.** Vendor features sit behind a small layer.
- **Performance profiles** set the limits: basic (entry-level standalone headsets, 72 fps), comfort (faster standalone headsets, 90 fps) and PC. The Studio simplifies models for the connected profile and keeps the original.
