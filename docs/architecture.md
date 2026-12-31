# Architecture

The core, the iPhone app, a first Studio, a first VR app and a first Android app exist. The rest is the intended structure. Items marked *unproven* depend on the trials in [plan.md](plan.md).

## Parts

```mermaid
flowchart LR
    P[iPhone scan app] -->|scan| S[Studio: Windows, macOS, Linux]
    C[Photos, drone, floor plans, furniture] --> S
    S <-->|live, local network| V[VR app]
    S <-->|local network| A[Android app]
    S <-->|local network| P
    S --- F[(Project folder)]
```

| Part | Built with | Job |
| --- | --- | --- |
| Core (`core/`) | plain C# | Project and scan format, edits with undo, units. Every C# app uses it. |
| Studio | Unity, C# | Holds the project, edits it, does the heavy work, renders for a connected headset |
| VR app | Unity, C#, OpenXR | Walk and edit in VR, on the headset alone or rendered by the PC. Shares its code with the Studio. |
| iPhone app | Swift, RoomPlan, ARKit, Metal, and Unity for the home | Scan, reconstruct on the device, view. Without LiDAR it only takes photos and notes their places. Shows and changes the project of the Studio. |
| Android app | Unity, C# | Photos, viewing, sending furniture |
| Reconstruction tools | separate processes | Photos to 3D. A crash never takes the Studio down, and each tool can be replaced. |

## A room is 3 layers

1. **Shell:** walls, floors, ceilings, doors and windows as clean geometry with real dimensions.
2. **Objects:** every piece of furniture and every lamp on its own, whether scanned or added.
3. **Original scan:** kept unchanged, to compare with and to rebuild from.

A raw scan is one connected surface. The import splits it without asking the user:

1. **Shell:** RoomPlan supplies walls and openings. Each plane is fitted to the mesh, and what lies on it is shell. The shell is drawn from the rooms, so it continues behind and below every piece. Without RoomPlan, rooms are found in the mesh: one storey, flat ceiling, walls at right angles, no doors or windows. If the photos show little of the ceiling, the floor and what stands on it say where the room ends.
2. **Split:** each found piece spreads over the mesh from the inside of its box, up to 12 cm beyond it. Folds in the surface hold it back, so a table and the chairs under it stay apart.
3. **Missed pieces:** a leftover of 30 cm or more becomes a piece of its own, without a category. Smaller things stay with the piece they stand on. With boxes of a device, what has less than 0.2 m² of surface, what runs along the ceiling like a rail or a beam, and what the scan saw through a window or a door is left out. *Add a missing piece* can still bring it back. A found piece may grow 12 cm beyond its box, but a missed neighbour gets back what is more than 5 cm outside of it, up to the next fold. A leftover belongs to the piece it touches only if it does not reach far beyond its box: otherwise it is a neighbour that the device has missed. A box without a mesh, for example a glass table, stays a box. Photos bring no boxes at all, and in their surface everything hangs together. There the pieces are cut apart where the height changes, seen from above.
4. **Close:** a piece ends exactly at the wall and the floor. Where the scan saw nothing behind or below it, its outline goes on to them. Every hole left is capped.
5. **Colour:** each spot of a piece takes its detail from the photo that shows it best and its overall tone from several. Depth and mesh leave out what is hidden or belongs to something else. What no photo shows continues from its surroundings.
6. **Light:** the photos show how bright every surface is, and each surface lights the others. Only lamps and windows are too bright for a photo. Their strength is chosen so that every wall, floor and ceiling has one colour once the light is taken out. The lamps that were on become light sources. Direct sun is found by its patches: they are many times brighter than all other light explains, and only one direction puts the shape of the windows there. Most photos cannot show how bright they are, but the light they throw back into the room tells how strong the sun was. Behind a frame or a blind the brightness decides what lay in the sun. What was too bright for every photo, and the border of a patch, take the colour of their surroundings.
7. **Materials:** what covers most of the visible part of a wall, floor or ceiling becomes paint or a repeating texture. Pictures and rugs are left out.

All of it is `core/src/Import/`, steps 5 to 7 start at `Coloring.cs`. The split (steps 1 to 4) is measured on 8 real rooms of a public dataset with LiDAR, 4 of them kept apart from tuning, except for two rules (small things on a shelf, beams) that were added after a look at them. The result of RoomPlan was pretended from the annotations: a few centimetres and degrees off, a fifth of the pieces missing and one invented. In the 4 rooms, 101 of 105 annotated pieces become an object of their own, and 80 are clean: at least 80 % of their surface and little that is not theirs. Without RoomPlan it is 7 of 35, so a scan with LiDAR needs it. A real result of RoomPlan is *unproven*. `VISTARA_IMPORT_REPORT=<folder> dotnet test core/test -c Release --filter Report` measures the split and draws it, `VISTARA_COLOR_PROOF=<folder>` with `--filter Proof` does the same for colour and light.

Known limits: whatever is flatter than about 4 cm, like a carpet or the foot of a lamp, counts as floor or wall. Hidden sides are always a guess, and glass and mirrors will show errors first. Colour assumes dull surfaces: a reflection stays in the texture. So does direct sun if the windows are not known, which is the case without RoomPlan. In a real room about every fourth piece keeps something of its neighbour or lacks a part, and each room gets 4 to 7 more pieces than were annotated. Most are real things: curtains, radiators, open doors, lamps and plants. One or two are bits of a wall, the ceiling or another piece. A thing with less than 0.2 m² of surface that stands alone, like a small lamp, is left out. All of this can be corrected by hand.

## Reconstruction

- The iPhone reconstructs its own scan with `ios/Vistara/Rebuild/`, so a room can be seen without a computer (*unproven* on a real iPhone).
  1. **Surface:** the depth pictures are merged as in the Studio, in cells of 2.2 cm. Only blocks near a surface exist. The surface of ARKit fills what no picture shows. Then edges shrink where the surface moves by less than a quarter of a cell, which leaves some thousand triangles for each room.
  2. **Pictures:** the surface is cut into flat charts on up to 3 pictures of 4096 pixels. Each tile of 8 by 8 pixels takes its detail from the photo that shows it best and its tone from up to 4. The depth of the finished surface, checked against that of the sensor, says what is hidden.
  3. **Brightness:** the exposure of each photo and what several photos show together say how they differ. Each place gets the brightness of the photos around it, so a dark room does not turn black beside a bright one. The light stays in the colours.
  - It runs on the processor, not on the graphics chip: that was fast enough and can be tested without an iPhone. A few photos at most are in memory at once. With little free memory it uses larger cells and one picture, and it stops before iOS would end the app.
  - An invented flat of 5 rooms with 405 photos takes about 20 seconds on 4 cores of a test computer and 550 MB of memory, without reading the files.
- The Studio builds the surface of a LiDAR scan again before it takes the rooms apart, with `photos/`: all depth pictures are merged at the places the phone noted, in cells of 2 cm. The phone builds its own while it is carried around, with triangles of a few centimetres. Its surface fills what no picture shows and says what is a wall or a table. A photo whose depth lies more than 6 cm beside it is left out. Where the phone sent no surface, the depth pictures make it alone. It takes a few seconds for a room, needs no download, and the scan itself is not changed. If it fails, the surface of the phone is used.
  - Measured in 2 furnished rooms of a public dataset with laser depth, with a surface as coarse as a phone builds it: the median error falls from 2.7 and 3.3 cm to 2.3 and 2.2 cm, and 90 % of the surface is within 4.4 and 6.7 cm instead of 6.3 and 10.4 cm. The sensor itself is about 2 cm off, so smaller cells gain nothing. The depth network and COLMAP gained nothing either. What is thinner than the depth pictures can show, such as the pole of a lamp, goes missing.
  - Pieces of a scan keep at most 20,000 triangles, so a finer scan is not heavier for a headset.
- Devices that cannot reconstruct send their photos to the Studio, which does it for them.
- `photos/` is a program of its own that turns ordinary photos into a scan ([how to use it](photos.md)):
  1. **Positions:** COLMAP (BSD) finds where each photo was taken. A phone without a depth sensor notes that itself, with ARKit. Then COLMAP only compares photos that can see the same, and an own bundle adjustment corrects the noted places but keeps them close to where the phone was sure to be: photos of a white wall share too little to be placed by that alone. No photo is lost, and size and the way up are known.
  2. **Depth:** COLMAP compares neighbouring photos, which needs CUDA and leaves plain walls empty. A network, Depth Anything 3 Metric (Apache-2.0, code and weights), guesses the depth of every pixel, on Windows with DirectML on any graphics card, otherwise on the processor. The guess is bent towards what COLMAP measured, and gives way where both agree. With places from a phone COLMAP does not compare, because that gained nothing.
  3. **Agreement:** each guess is a few percent off in its own way, and a chair in 10 photos would be there 10 times. So all depth images together are brought to the sizes and tilts at which their surfaces meet, and then each bends a little towards the mean of those that see the same.
  4. **Surface:** all depth images are merged into one mesh, turned upright with the main walls along the axes.
- The house from outside is one piece of furniture of the kind `outside`: moving, undo, saving and sync need nothing else for it. It has no collider and no shadow, and checks, plans and storeys leave it out.
- Photos carry no scale. One measured distance sets it, otherwise the places in drone photos. Without both, the network guesses it.
- One photo of a piece becomes a model with BiRefNet lite and TripoSR (both MIT, code and weights) as ONNX, in the photo program. The first finds the piece in front of any background, unless the picture is clear around it. The second answers how dense any place in a cube is. The surface where that crosses a threshold is turned upright by the directions of its faces and the size from the shop, stretched to that size, and painted: with the photo where the camera saw it, otherwise with the colours of the network. The Studio loads one fixed version of both and checks their hashes. Newer networks have better backs, but need a graphics card with much memory.
- Networks whose weights exclude commercial use, such as MoGe-2 or the larger multi-view models of Depth Anything 3, are not used.

## Data

- A project is an ordinary folder without a database:
  - `project.json`: rooms, materials, furniture, lights, daylight, pictures of floor plans, notes
  - `assets/`: models and textures, named by the hash of their content. Patterns like wood or tiles are only a name, a size and a colour in `project.json`: each app draws them itself
  - `scans/<id>/`: `scan.json`, `mesh.ply`, `photos/`, `depth/`. `scan.json` is written last and says that the scan is complete. On the iPhone, `rooms.json` beside it names the first photo of each room of a scan without LiDAR. Only its map needs that, so neither sending nor sharing includes it. The same goes for `cache/`, what *Build in 3D* made of the scan. It is written somewhere else and moved there when it is complete.
  - `cache/`: can be rebuilt at any time. `real/<id>/` holds the real look of a scan, one model for every 6 m of the home
- `core/src/Project.cs` and `core/src/Scan.cs` define both files, `fixtures/invented/` has a sample of each. Apps in other languages test against the samples.
- Right-handed, Y up, as in glTF and ARKit. `unity/Assets/App/Border.cs` is the only place that converts for Unity. It mirrors X, as glTFast does with models.
- `mesh.ply` is binary little endian: vertices as float x, y, z, faces as a list of int with a uchar `class` (0 none, 1 wall, 2 floor, 3 ceiling, 4 table, 5 seat, 6 window, 7 door).
- A file with a newer `format` is refused, so an older app never drops what it does not know.
- Files always store metres. Metric or imperial is a display setting, so a project looks the same to everyone who opens it.
- Models are glTF. In a project they are never packed and at most 40,000 triangles each: the Studio unpacks and simplifies them once when they are added, so that headsets and phones need no decoder and get little to load. Meshopt is unpacked and models are simplified by own code in `core/src/Import`, Draco by the Unity package for it.
- Every object keeps its original size next to its current one.
- An edit holds the changed parts before and after. Undo and sync use the same edits, and undo leaves what someone else changed since.
- The Studio holds the valid state. When two devices change the same object, the last change wins, and an object someone is holding is locked for the others.
- A headset keeps a copy, works without the Studio and syncs later. [sync.md](sync.md) has the protocol.
- A change shows on the other side within 0.2 seconds. Measured on one computer with 10 rooms and 200 pieces, 72 pictures a second and the encrypted connection: 4 to 24 ms in the median and 66 ms at worst, and 59 to 65 ms and 77 ms if the line takes 50 ms. Real Wi-Fi, the slower processor of a headset and the time until its display lights up come on top and are *unproven*.
  `VISTARA_SYNC_REPORT=<file>` with the play test `SyncTimeTest` measures it again.
- `sync.json` in a project folder has the id of the project. On a device that is not the Studio it also has the last state and the edits that are still to be sent, in place of `project.json`.

## Privacy

- Everything stays on the user's devices. No account, no telemetry, no silent upload.
- Devices pair with a code and talk encrypted over the local network.
- The apps open a page on the internet only when the user gives them its link, without cookies.
- An outside service is only ever opt-in and never receives a scan. An AI assistant that the user connects can read the open home, and the settings of the Studio say how it is connected.
- The surroundings of the house come from the drone photos and from no map service. The large ones need an account and the exact place of the home, and forbid to keep what they show.
- A project knows its place in whole degrees only, enough for the sun. The exact place is in the file of a drone flight, which stays outside of the project.
- Locations are removed from photos in every export. Logs contain no paths and no device names.
- Tests and screenshots use invented rooms only. `scripts/privacy` guards the repository before each commit and in CI.

## Decisions

- **Unity** drives the Studio, the VR app, the Android app and the home in the iPhone app from one code base. It needs a licence for CI and does not build in the Nix shell, so shared logic lives in plain C# that is tested without Unity. `unity/` uses `core/src` as a local package, so there is no copy to keep in step.
- **The view is a function of the project.** `ProjectView` in `unity/Assets/App/` gets a project and builds again what is another object than before. A change that is still being made is an edit that is only applied to what is shown. `Workbench` holds what a user can do with a project and `Forms` the panel for it. The Studio, the VR app and the Android app are built on these three and add their own way to look and point. `Follower` is the part of an app that follows a Studio: pairing, the copy, the address.
- **A storey is not kept in the project.** Rooms and plans have a level, and levels less than 50 cm apart are one storey (`core/src/Storeys.cs`). So a scan of two floors and a home drawn over two plans are the same thing, and no edit can leave a room without a storey.
- **Stairs are furniture without a model.** They only have a shape, so moving, undo and sync need nothing else. `core/src/Stairs.cs` has the steps, what they cut out of floors and ceilings, and on which height somebody stands. Every app draws and walks with it. The physics of Unity only keeps people out of walls and furniture.
- **A floor plan is only a picture below the home.** What is drawn over it are ordinary rooms and ordinary edits, so a home from a plan can do all that a scanned one can. `core/src/Tracing.cs` holds the rules for it. PDF and DXF are turned into that picture by the photo program: PDFium (Apache-2.0) is native code, and a broken file must not take the Studio with it. DXF has an own reader for lines, arcs and blocks. Texts and hatches are left out, DWG and binary DXF are not read.
- **The Unity project is not linked to an account.** No cloud project, no analytics. `scripts/privacy` refuses a link.
- **IFC has an own reader** (`core/src/Import/StepFile.cs`, `IfcHome.cs`). The usual libraries for it are native and large, and rooms need only a small part of the format: extrusions, faces and placements. What cannot be read costs that one room, and the Studio says so.
- **An AI assistant works through the Studio, not on the files.** The Studio is an MCP server (`core/src/Agent/`), so every step is an edit like any other: checked, live on all devices, with undo. The tools speak in rooms, walls and metres and leave the geometry to the core. It listens on 127.0.0.1 only, asks for a key, refuses calls from web pages and is off by default. The Studio has no AI of its own and calls none.
- **Builds are packed by `scripts/pack`,** on Linux, also those for Windows and macOS. It gives programs the right to run, which Windows does not know, takes the paths of Nix out of the photo program, signs the Mac app with nobody's signature, and collects the licence of every package. A Mac still asks before it opens an app that Apple does not know.
- **GitHub builds the packages, all but the iPhone app.** `release.yml` installs Unity from Unity itself, in no foreign image, because the password of the account passes through it. The password is in the environment `release`, which only main can use, and the log of Unity is never shown, because it can hold the name of the account. The result is a draft. A tag with Android stops there, because an app that is signed with a key for one build can never be updated.
- **The iPhone app is native and embeds the Unity part for the home.** It uses RoomPlan, ARKit and Metal directly. *My home* is the same code as the Android app (`unity/Assets/Phone`), built as a framework by `ios/unity` and loaded when somebody opens it, so there is no second editor to write and the scan app starts as fast as without it. The framework is not in the repository, and the app builds, runs and passes its tests without it, only without that entry.
  - Both parts share the key of the iPhone, because for the Studio it is one device, with one connection. So the scan app stops sending while the home is open and goes on afterwards.
  - Files from other apps come in as documents that the app can open, not through a share extension. An extension would be a second app to sign, and could only hand files over through a shared container. `Door.swift` puts them where `Inbox.cs` looks, in the same form as `Door.java`. The price: links and some photos are not in the share menu, so *My home* takes them itself.
  - The key lies in the keychain. While the home is open, a copy lies in the private folder of the app (`HomeFolder.swift`), in the format of `Identity.cs`: only for this app, encrypted until the first unlock, in no backup, and not in Documents, which the Files app shows. The way back deletes it, and so does the next start if the app was ended before that.
  - iOS lets an app ask the whole network only through its own service search. So the scan app looks for the Studio, checks its key without saying who asks, and writes its address to `studio.txt` there, which `Follower.cs` reads again and again.
  - Going back unloads Unity, which saves the copy, ends its connection to the Studio, and lets the next start read the key anew. If it were only paused, both parts would stay connected with the same key. The memory stays with the app until it ends: about 270 MB with an invented flat of 2 rooms in the simulator, also after opening it several times.
- **Rooms and furniture are meshes.** They can be split, relit and drawn on a standalone headset.
- **Headsets are reached through OpenXR.** The build switches on every headset and controller that the OpenXR package knows. That list is written for each build and never committed. On Windows the same program is the Studio, and with `--vr <port>` the VR app: a second process that the Studio starts, pairs with itself and serves over the same protocol as a headset in the network, so there is only one way for changes. It uses Direct3D 11. `VISTARA_PRETENDED_HEADSET=1` builds it with the mock runtime of the OpenXR package, to try it without a headset.
- **Photos are read with LibJpeg.NET** (BSD), which is C# only, so nothing native ships and a broken photo cannot reach memory. Every release has to mention it and the Independent JPEG Group.
- **The Android app takes files through a door of its own.** `Door.java` copies what another app shares or the user chooses into a private folder, and `Inbox.cs` picks it up there. So Unity never opens the file of another app itself, pictures of furniture arrive upright and without their metadata, and a broken file cannot stop the app twice. Outgoing 3D print files go through `ExportProvider.java`, a read-only `ContentProvider` limited to `cache/export`.
- **3D print export works offline in every app.** `core/src/PrintModel.cs` (used by the Studio and Android) and `ios/Vistara/PrintModel.swift` (native iPhone) build watertight solid geometry (floor slab, thickened walls with door/window cutouts, exterior corner fills, open top by default, furniture and stairs, or thickened raw LiDAR surfaces), converted to millimetres, Z-up, resting on Z = 0, as binary `.stl` or `.3mf`.
- **Performance profiles** set the limits: basic (entry-level standalone headsets, 72 fps), comfort (faster standalone headsets, 90 fps), phone (60 fps) and PC. Models are simplified once for all of them when they are added.
- **Headsets and phones make models lighter themselves** (`LightModels.cs`), once, and keep the result in `cache/`. The project stays the same for every device. That it holds 72 fps is *unproven*: draw calls and triangles are counted on a computer.
  - All of it is done beside the frames, one thing after the other on a single thread of low priority (`Aside.cs`). Between two frames there is only the upload, about 2 ms for a picture of 2048 pixels on a computer. So the pictures are unpacked and compressed in the core (`LightPicture.cs`, `Etc.cs`) and not by Unity, which can do that only between two frames. Large arrays are used again (`Spare.cs`), because the garbage collector stops every thread. PNG of 8 bit with colours and JPEG are read there, the rare other kinds by Unity.
  - Pictures are compressed for the graphics chip. A picture of 2048 pixels then takes 3 MB in place of 21, and does not have to be unpacked at each start.
  - Far away a model is drawn with a quarter and then a sixteenth of its triangles, so that they stay about as large in the picture. A piece of 1 m has all of them up to about 2.5 m. The shadow of the sun uses the same ones.
  - An invented home of 5 rooms with 25 scanned pieces, 20,000 triangles and a picture of 2048 pixels each, asks for up to 141 draw calls and 131,000 triangles in the views that were counted, with the shadow. Without this it was up to 786,000 triangles and 530 MB of pictures.
  - Lamps cast no shadow there and at most 2 light each piece. Both eyes are drawn in one pass. Foveated rendering is off until somebody can look at it.
