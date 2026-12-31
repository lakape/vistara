# Plan

## Goal

Rebuild your own rooms digitally, change them, and walk through the result at full size before anything is bought, painted or rebuilt. Problems should show up in the simulation: a passage that is too narrow, a door that hits the sofa, wrong proportions, bad light.

A scan is editable as soon as it is open in the Studio. The furniture in it can be moved, resized and deleted, and light, walls and floors can be changed, without cutting anything out by hand and before anything new is added.

Not a goal: a general CAD program, structural engineering or building permits, a cloud service.

## Pre-alpha

The core loop comes first: scan a home with an iPhone, change it in the Studio, walk through it in VR. More ways to bring in rooms and furniture follow.

**Foundation**

- [x] Project setup: dev shell, `./check`, CI, English and German texts (#1)
- [x] Privacy check before each commit and in CI: photo locations, private paths, email addresses, real scans (#1)
- [x] The Studio on Linux and macOS, and one script that packs every platform with licences and checksums (#69)
- [x] Start those builds from `release.yml` (#135)
- [x] A logo for every app (#104)
- [x] Project format: rooms, objects, lights and materials, readable by every app (#3)
- [x] Metric and imperial lengths, shown and typed (#3)
- [x] Switch between both in every app (#63)

**Try first, with throwaway code**

- [x] A furnished, textured room holds 72 fps on an entry-level standalone headset (#136)
- [ ] A scanned room splits into walls, floor and separate furniture without manual work, and still looks like the room
- [ ] An iPhone turns its own scan into a textured room without a computer. Measure time, heat and memory.

**iPhone scan app**

- [ ] Scan several rooms with LiDAR: walls, doors, windows, furniture, photos and depth
- [x] A guide, hints while scanning, and scans without LiDAR from photos (#90)
- [x] Without LiDAR: a map from above of what the photos show and what seems to be missing, and all photos of a scan (#97)
- [x] Write the scan format, and keep what an interrupted scan recorded (#5)
- [x] Look at the scanned rooms in 3D, share and delete scans (#5)
- [x] Export scans directly as 3D printable files (3MF and STL) without the Studio (#103)
- [x] Reconstruct on the iPhone and look at the result there (#121)
- [x] Tell the iPhone when the disk of the Studio is full, and why the Studio refuses a scan (#61)
- [x] Send the scan to the Studio over the local network (#16)
- [x] Open the project of the Studio, walk through it and change it, like on Android (#102)
- [x] Furniture from the share menu: 3D files and pictures. Links are pasted (#133)
- [x] The Studio rebuilds a scan in higher quality (#95)
- [x] The Studio takes a scan whose surface did not arrive (#147)
- [ ] Find out why the surface of a LiDAR scan can arrive empty

**Studio on Windows, macOS and Linux**

- [x] Open a scan with every piece of furniture as its own object, and wall and floor continued behind it (#18)
- [x] Move, rotate, resize, duplicate and delete objects, with undo and redo (#18)
- [x] Repaint walls, floors and ceilings (#18)
- [x] Textured materials: wood, tiles, wallpaper (#43)
- [x] Take the light of the scan out of the surfaces, also direct sun (#119)
- [x] Set lamps, daylight and time of day (#18)
- [x] Add furniture from a 3D file, lit like the rest of the room (#25)
- [x] Drop files on the window (Windows), read compressed 3D files, and make heavy models light enough for a headset (#47)
- [x] WebP pictures, on their own and in 3D files (#70)
- [x] Original size: a hint when an object differs from it, one click back to it, one click to make the current size the original (#18)
- [x] Axes that show how the view is turned (#98)
- [x] A list of the furniture, and adding what the scan missed (#99)
- [x] Delete, move and shorten walls and corners in the floor plan (#148)
- [x] Look at a scan with its photos, the way it really is (#149)
- [x] Walk through the rooms in first person, with the eye height standing, sitting and as a child (#18)
- [x] Export rooms, storeys or furniture as 3D printable files (3MF and STL) (#103)

**AI assistant**

- [x] An AI program on the same computer builds and changes the open home over MCP: rooms, openings, furniture, looks, light, and pictures to check its work (#58)

**VR**

- [x] Walk from room to room, by real steps, teleport or stick (#20)
- [x] Grab and change objects, colours and light inside VR (#20)
- [x] Type the address of the Studio in VR, for networks where it is not found (#49)
- [x] Live sync with the Studio in both directions, visible within 0.2 seconds (#120)
- [x] Two modes: on the headset alone, or rendered by the PC (Windows, #51)

**More sources**

- [x] Rooms from ordinary photos, taken with any phone or camera (#11, #36)
- [x] Furniture in rooms from photos is whole and apart from each other (#101)
- [x] Outdoor model from drone photos, aligned with the rooms inside (#67)
- [x] A flight plan for a drone that takes those photos (#143)
- [ ] The surroundings of the house from the same photos: fly once and see how far they reach
- [x] Floor plans: draw the rooms over a picture of the plan (#39)
- [x] Floor plans as PDF and DXF, in their real size where the file knows it (#53)
- [x] Floor plans with several storeys (#55)
- [x] Stairs between the storeys (#86)
- [x] Rooms, doors and windows from an IFC file (#57)
- [x] Furniture from a product photo and its dimensions, as an outline in the right size (#41)
- [x] Furniture from the link of a shop, with its name and size (#76)
- [x] A real 3D model from a product photo, guessed on the computer of the user, also from a photo of a furnished room (#78, #81)

**Checks in the room**

- [x] Tape measure, door swing and a warning for narrow passages (#27)
- [x] Eye height standing, sitting and as a child in VR (#20)
- [x] Notes in the room (#45)

**Android app**

- [x] See the rooms, walk through them and change them (#63)
- [x] Furniture from the share menu: 3D files and product photos (#63)
- [x] Send photos to the Studio for rooms (#64)
- [x] Export rooms or furniture as 3D printable files (3MF and STL) without the Studio (#103)
