# Photos to a scan

`photos/` turns a folder of ordinary photos into a scan. The Studio starts it with *Rooms from photos*. On its own it explains its arguments when it is started without any.

It is part of the Studio, in `Photos/`. `Builds.cs` puts it there if `nix develop .#release -c scripts/pack photos` has made it before.

## What it needs

| Tool | Licence | Where from |
| --- | --- | --- |
| [COLMAP](https://github.com/colmap/colmap/releases) 4.2 | BSD | `--colmap`, `VISTARA_COLMAP` or `PATH` |
| [Depth Anything 3 Metric Large](https://huggingface.co/depth-anything/DA3METRIC-LARGE) as [ONNX](https://huggingface.co/Heliosoph/da3metric-large-onnx) with 504 x 504 pixels | Apache-2.0, code and weights | `--depth-model` or `VISTARA_DEPTH_MODEL` |

The program itself downloads nothing: the Studio does, once and after asking, and checks the hash of each file. With `--places <scan folder>` it starts from what a phone noted about its photos, and then the depth network alone is as good as both together. Otherwise, without CUDA the depth network does all the work, which is less exact. Without the network, plain walls stay empty. At least one of the two has to be there.

## How to take the photos

- 60 to 100 for each room, and a few more in every doorway
- Each photo shows more than half of the one before, from half a step further. Turning on the spot gives no depth.
- Once around along the walls with a view across the room, then once more with the camera tilted down and once tilted up. The ceiling shows the shape of the room.
- Hold the phone still. All lamps on, no flash, one focal length, no edited or cropped photos.
- A white wall needs something in the picture that has texture: a corner, a frame, furniture.
- Measure one long distance, such as the length of a wall, and mark its ends.

## What to expect

Measured against laser scans, after aligning both, with 26 to 38 sharp photos of a good camera. Half of the surface is closer to the truth than the median, 90 % closer than the second number.

| | Median | 90 % | Share of the room found, to 5 cm |
| --- | --- | --- | --- |
| Small office, white walls | 2.5 cm | 15 cm | 85 % |
| Large room, shelves and seats | 2.7 cm | 19 cm | 74 % |
| Courtyard, 20 m wide | 4.2 cm | 24 cm | 71 % |

Other ways, in the small office:

| | Median | 90 % | Share of the room found, to 5 cm |
| --- | --- | --- | --- |
| Without CUDA | 3.3 cm | 15 cm | 79 % |
| Without the network | 1.5 cm | 4 cm | 21 % |

- Good enough to recognise a room, to place furniture and to judge how it feels. Not good enough to check a passage to the centimetre: measure those.
- Large plain walls bend by 10 to 15 cm. The import may then take a piece of wall for furniture.
- There are false surfaces behind windows, in openings and at the edges of furniture. What no photo shows stays open.
- A walk through a home with too little overlap falls apart into pieces, and only the largest becomes the scan. Of 168 frames from a video of a furnished home 59 did, those to 3.2 cm (median) and 14 cm (90 %), and the import found no room in them. The photos of the others are listed with the reason `overlap`.
- Without a measured distance the scale was 3 to 12 % off, with one 0.4 %, from the places in drone photos 0.5 %.
- With places from a phone every photo counts. Of 13 photos of the office, far apart and with places that were 2 cm and 1 degree off, all found their place, and the scale was 1.4 % off. Without the places 10 did, and it was 5 % off.
- Photos of a phone that noted their places, measured in 2 furnished rooms of a public dataset against the depth sensor of a phone, with about 50 photos each and in the same size: half of the surface is within 5 cm, 90 % within 13 to 17 cm. The size was 1 % off in one room and 10 % in the other, where the noted places do not fit the sensor either. It takes about 40 seconds for a room.
- Depth images end at 65 m, so those of drone photos are mostly empty. The surface is not affected.

## Talking to it

One JSON object per line:

```json
{"step":"cameras","done":0.42}
{"step":"depth","done":0.38,"photo":34,"photos":89}
{"result":"done","scale":"guess","photos":26,"placed":25,"left":[{"photo":"IMG_7.jpg","reason":"overlap","near":"IMG_8.jpg"}],"advice":["ceiling"]}
{"result":"failed","reason":"no_overlap"}
{"result":"cancelled"}
```

- The texts are in `texts/` as `photos.step.*`, `photos.scale.*`, `photos.left.*`, `photos.advice.*` and `photos.failed.*`. `{photo}` is `near` or `detail`.
- The line `cancel` on its input stops it. `work/` in the scan folder keeps what is done, and the same command goes on from there. It has no metadata of the photos.
- Exit codes: 0 done, 1 failed, 2 wrong arguments, 3 cancelled
- `vistara-photos --surface <scan folder> <mesh.ply>` builds the surface of a LiDAR scan again from its depth pictures, and needs none of the tools above. The Studio does that with every scan of a phone with LiDAR.
- `vistara-photos --plan <file.pdf|file.dxf> <picture.png> [--page 2]` draws a floor plan instead and ends with `{"result":"done","pages":2,"metres":12.3,"exact":true}`. `metres` is the width of the picture in the home, 0 if nobody knows it, and a guess without `exact`.
