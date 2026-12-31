# Features

What each major feature does, how to use it, and what is not obvious.

Planned features are in [plan.md](plan.md).

## Studio

**Projects.** *Import a scan* takes the folder of a scan, copies it into a new project in `Documents/Vistara` and splits it into rooms and furniture. Where the scan has depth from LiDAR, the Studio first builds the surface finer than the phone could. The folder of the scan stays as it is. *Open a project* takes a project folder. Everything is saved at once, there is no save button.

**Scan with a phone.** *Scan my home with a phone* makes an empty home, says what to do on the phone and waits for it. What the phone sends becomes the rooms by itself. That also goes for a phone without a depth sensor, which sends photos.

**Rooms from photos.** Takes a folder of ordinary photos. [photos.md](photos.md) says how to take them and what to expect. The first time, the Studio asks and loads the two free programs that it needs, COLMAP and Depth Anything 3, up to 1.1 GB from github.com and huggingface.co. On Linux COLMAP comes from the distribution. Whoever has them already chooses them in the settings. A room takes a few minutes with a graphics card and can take an hour without one. *Stop* keeps what is done, and the same photos go on from there. The photos stay where they are, and the project gets copies without places and camera data. Afterwards correct the scale with *Measure*.

**House from outside.** With nothing selected in an open home, *Outside from photos* takes a folder of photos of the house and its garden, best from a drone. It uses the same programs as rooms from photos. A folder with a finished scan of the outside works too. The model lies around the rooms by itself: walls along walls, the ground a little below the floor. Which of the 4 sides is the front nobody can tell from the photos, so check it. Without places in the photos the size is a guess: a house much shorter than its rooms becomes so large that they fit in. *Adjust* lets the edges of the rooms shine through while you drag, turn and lift the model. On foot and in VR it is what the windows show. In the overview it would cover the rooms, so there it only appears with *Show in the overview*. It keeps the light of the day of the photos and only gets darker with the evening. A new one takes the place of the old one.

**Drone flight.** *Plan a drone flight* makes the flight for those photos, for DJI drones that fly waypoints with DJI Fly: Mini 4 Pro, Mini 5 Pro, Air 3, Air 3S, Mavic 3 and Mavic 4 Pro. DJI Fly cannot import a flight, so you save one there with two opposite corners of the property, and the Studio puts its flight into that file. The card says each step. The drone goes around the house three times, each time higher and looking down more steeply, then flies in rows over it. It stops for every photo. You type how high the highest thing nearby is, and the whole flight stays 8 m above it and below 115 m. A number without a unit means metres there, or feet. The height counts from the take-off, so on a slope start at the foot of the house and count from there. The model shows what lies up to 15 m beyond the widest round. For more of the surroundings, set the two corners farther apart, up to 160 m, where you may fly and take photos. The walls under a wide roof are hard to see from that height: fly once more around the house by hand, at the height of the windows. The file says where the home is. It lies in `Documents/Vistara/Drone`, not in the project. No flight of the Studio has been flown yet, so watch the first one closely.

**Rooms from a floor plan.** Takes a plan as `.pdf`, `.dxf`, `.png`, `.jpg` or `.webp` and puts it below a new home. Of a PDF with several pages you choose one. If the PDF names one scale, like 1:100, or the DXF has a believable unit, the size is right at once. A PDF that was printed smaller than drawn is not, so check one line under *Scale*. Otherwise first click on both ends of a line with a known length and type that length. Then draw each room along the inner sides of its walls, and set doors, windows and passages with 2 clicks each. A door hangs at the first click and opens to the side of that click. In a wall between 2 rooms the opening appears on both sides. Heights start at usual values and can be typed under *Change*. *Floor plan* in the bar leads back to the drawing at any time, also when there is furniture already. A wall in the plan has to be straight.

**Rooms from an IFC file.** *Rooms from a floor plan* also takes the building model of an architect as `.ifc`. Its rooms (`IfcSpace`), doors and windows are there at once, on every storey, with the direction of north. Only these are taken: names of people, companies and the address in the file do not get into the project. A slanted ceiling becomes a flat one at its highest point, a round wall becomes straight pieces, and furniture and stairs are left out.

**Changing rooms.** *Floor plan* works for every home, also for one that was scanned. Without a plan the paper is white. Under *Change*, click a corner or a wall: it turns bright blue, and near a corner is enough. Drag it to move it, or press `Del`. A deleted corner makes its wall go straight on. A deleted wall lets the walls beside it meet. For a wall you can also type the length: the end with the blue dot moves. *Add corner* puts one in the middle of the wall. Doors and windows stay in their wall, and a wall between 2 rooms moves for both.

**Storeys.** In the floor plan under *Change*, *Add storey above* or *below* takes another plan, or another page of the same file. The walls of the storey next to it shine through in orange. Set the scale if the file does not know it, then *Move picture* until both lie over each other. *Floor to floor* is the distance to the storey below; everything above moves along. In the floor plan, *Scale* corrects only the storey on the table, in the overview the whole home. With more than one storey the panel has a button for each: the overview then shows the home up to there, and on foot or in VR it takes you there.

**Stairs.** With more than one storey, *Add stairs* puts stairs along a wall of the room in view, up to the next storey, and opens the ceiling and the floor above them. They are straight or turn left or right, by a quarter or back beside the first steps. Move, turn and resize them like furniture. When the storey above is lifted, they grow with it. On foot, on a phone and in VR you walk up and down them, and nobody can step into the opening from the side. The panel says how high and deep a step is. There is no railing. Stairs that a scan has found stay a piece of furniture that nobody can walk on: delete them and add new ones.

**Overview.** Click something to change it, drag furniture to move it. Dragging beside it turns the view, scrolling zooms, the middle button pans. Walls are only drawn from the inside, so no wall is ever in the way.

**Real look.** *Real look* in the bar shows the scan with its photos on it, the way the rooms looked that day, in the overview and on foot. The first time it takes about a minute for each room. It is only there to look at, so nothing can be moved in it, and it does not show what you have changed since. Furniture that you added stands in it. Holes are places that the phone did not see. *Change the home* leads back.

**Walk.** `W` `A` `S` `D` or the arrow keys, `Shift` to go faster. Walls stop you. Furniture stops you for a moment, so that a gap below 22 cm shows. Keep walking, and you go through it. The eye height can be standing, sitting or that of a child.

| Key | |
| --- | --- |
| `F` | Overview or walk |
| `M` | Measure |
| `N` | Add a note |
| `Q` `E` | Rotate the selected furniture by 15° |
| `Ctrl Z`, `Ctrl Y` | Undo, redo |
| `Ctrl D`, `Del` | Duplicate, delete |
| `Esc` | Let go, or select nothing |

**What does not fit.** With nothing selected, the panel lists passages below 60 cm, doors that hit furniture, and furniture that stands in other furniture or in a wall. Each one has a sign in the room, also in VR. Choosing one in the list goes there. A chair under a table or something on a shelf does not count.

**Measure.** Choose two points on any surface. A line that is nearly at a right angle to the first surface becomes exactly that, which gives the width of a room or a niche. In VR, *Measure* is on the panel and the trigger sets the points. If the line has another length in reality, type it in the Studio: the whole home gets that scale. Furniture that was added keeps its size and only moves along.

**Notes.** *Add note* or `N`, then choose a point on a wall, on the floor or on a piece of furniture, and type. A note on furniture moves along with it, and is deleted with it. The panel lists all notes and leads to each one. *Done* takes a note out of the room, but it stays in the list. In VR there are short texts to choose from, and the Studio can change them later.

**Furniture.** Sizes can be typed in any unit, for example `1.2 m`, `120` or `4 ft 1 in`. A number alone is centimetres, or inches with imperial units. With *Keep proportions* the other 2 sizes follow. A lamp that belongs to a piece moves with it.

**List of furniture.** With nothing selected, the panel lists what stands in each room of the storey in view, with its size. Choosing a piece goes there. *What is it?* corrects what the scan took it for.

**What the scan missed.** *Add a missing piece* asks what it is and where it stands. Near a wall it turns its back to it. The piece is a box in the usual size, which can be moved, turned and resized. In the Studio, *Take its shape from the scan* then cuts out what lies in the box, with its colours, also when it was a part of another piece. That needs the scan the project was made from and takes about a minute.

**Add furniture.** With nothing selected, *Add furniture* takes a `.glb` file. The piece appears on a free place of the room in view, in the size that the file gives, and that size becomes its original size. A file in centimetres or millimetres is recognised because the piece would be longer than 20 m. If the size is still wrong, type the right one and choose *Set as original size*. Only what is in the file itself is shown: links to other files or to the internet are not followed. Models packed with Draco or meshopt are unpacked, and WebP pictures in them become ordinary ones. KTX2 pictures are not read. A model with more than 40,000 triangles or pictures larger than 1024 pixels is simplified so that a headset can draw it, and the Studio says so. The file it came from stays as it is.

**Drop files on the window** (Windows). Models become furniture, several at once too. A picture covers the selected surface, or becomes furniture from a photo if nothing is selected. With no project open, a project, a scan, a folder with photos or a floor plan starts what the button for it would start.

**Furniture from a link.** *Add furniture* also takes a link: to the page of a piece in a shop, to a `.glb` file or to a picture. From a page the Studio takes the 3D file if there is one. Otherwise it takes the product photo and fills in name, width, depth and height where the page says them, so check them: some pages also give the size of the parcel. The Studio visits the page once, when you give it the link, without cookies and without anything about your home. Some shops only let browsers in. Then save a picture of the piece and use that.

**Furniture from a photo.** *Add furniture* also takes a product photo as `.png`, `.jpg` or `.webp` and asks for the size that the shop gives. The even background is cut away, and what is left is as deep as the piece. So it has the right size and looks right from the front, but not from the side. A photo at an angle or with a room behind it works less well: with a room behind it, the whole photo stands on a box. Background that the piece encloses completely, as between the boards of a shelf, stays, unless the picture is clear there. The 3D model below has none of these limits.

**A 3D model from the photo.** Select a piece from a photo in the Studio and choose *3D model from the photo*. Two networks do that on your computer: BiRefNet cuts the piece out, also when there is a room behind it, and TripoSR guesses the whole shape. It takes about 20 to 40 seconds while you go on working, and then the model takes the place of the outline. The first time, the Studio asks and loads both, about 580 MB from huggingface.co. From then on every new piece from a photo gets its model by itself, unless it is thinner than 8 cm like a picture on the wall. *Undo* brings the outline back. The photo may be taken at an angle or from above: the piece is straightened and gets exactly the size you typed. What the photo shows stays sharp, the rest is a guess, so the back can look wrong and thin parts can melt together. The whole piece must be in the photo, and it must be the main thing there, with nothing close behind it.

**Colours.** A colour goes on the wall that was clicked, on all walls of the room, on the floor or on the ceiling. Other rooms with the same paint keep it.

**Wood, tiles and wallpaper.** The same place has planks, herringbone, tiles, metro tiles, stripes, woodchip and concrete. Each one takes any colour, its width can be set, and it can be turned by a quarter. *Own picture* in the Studio puts a `.png`, `.jpg` or `.webp` there, for example of a wallpaper from a shop. Type how wide the picture is in reality. The picture has to repeat without a seam, otherwise its edges show.

**Light.** With nothing selected, the panel has time, day, latitude and the direction of north. The sun stands where it really would and shines in through the windows only. The picture adapts to the brightness like an eye, but a night stays darker than a day.

**Devices.** *Connect device* pairs a headset or phone with a code. A scan that arrives is imported at once. [sync.md](sync.md) has the details.

**AI assistant.** An AI program on the same computer can build and change the open home while you watch: "draw this plan", "make the bath 50 cm wider", "put a round table with 4 chairs here". It is off until you switch it on under *Settings*.

1. Under *Settings*, set *AI assistant* to *On* and choose *Copy command for Claude Code*. Other programs that know MCP over HTTP take what *Copy settings for other programs* gives.
2. Run the command once in a terminal. The address and the key stay the same after that.
3. Start the AI program while the Studio is open, and say what you want. It can also open your projects or start a new one.

It can do what you can: create rooms or bring them in from a PDF, DXF, picture or IFC file, move walls, set doors and windows, add, resize, move and delete furniture, paint, set lamps and daylight, and leave notes. The room behind a wall that moves gives way. Furniture comes from a `.glb` file, from a product photo, or the assistant builds it from simple bodies. After each step the Studio tells it what does not fit any more, and it can look at the home from above, from outside or from inside a room. Each step is one *Undo* for you. It says which sizes it has guessed, so check those.

Only programs on this computer that have the key get in. The Studio itself sends nothing to the internet, but the AI program does: what it reads about the home, with the pictures it takes, goes to the company behind it. Switch it off if you do not want that.

## iPhone app

**Scan a home.** Tap *New scan*. The first time, three pages say how to walk; *How it works* shows them again. Walk along the walls until the room is complete, tap *Room done*, and go on in the next room or finish. One hint at a time says what helps: slower, more light, closer, the ceiling too. A hint stays for at least 2 seconds. If a call interrupts the scan, go back to where you were. When the app goes to the background, the scan ends and is saved.

- With LiDAR the iPhone finds the rooms itself and shows them in 3D. *Build in 3D* below shows them the way they really look.
- Without LiDAR it takes photos by itself and notes where each one was taken, about 60 for a room. Walk sideways, because turning on the spot gives no depth. There is nothing in 3D on the iPhone: the Studio builds the rooms from the photos.
- A small map from above shows the room while you take photos: dots where photos were taken, blue where the camera looked, orange where something still seems to be missing. It turns with you, so what is orange on its left is on your left. If you end a room with orange left, the app asks once. The map does not know walls or furniture, so it cannot see what is hidden behind a cupboard, and it says nothing about the ceiling and the floor.
- The page of the scan has the same map of all rooms, and all photos below it. Tap a photo to see it large, and swipe to the next one.

**Build in 3D.** On the page of a scan with LiDAR, the iPhone turns the scan into rooms with the colours of the photos, without a computer and without the internet. You can go on using the app meanwhile, but leave it open: in the background the calculation rests, and if iOS ends the app, it starts again from the beginning. It goes slower when the iPhone gets warm, and waits while you scan or while *My home* is open. *Stop* ends it, and the scan stays as it was. Afterwards the scan opens with *Real look*, and *Rooms* shows the clean ones. What no photo shows gets the colour of its surroundings, and what the scan has never seen stays open. A line below says how long it took, how much memory the app needed and how warm the iPhone got. The result only stays on this iPhone: it is neither sent nor shared, and *Delete the real look* frees its space.

**From my photos.** Makes a scan of up to 300 photos that are already on the iPhone. [photos.md](photos.md) says which ones work. The app only sees the photos you choose. They become JPEG and keep what the camera wrote into them, also the place, because it helps to find out where they were taken. A photo that cannot be read is left out.

**Send a scan to the Studio.** Open a scan and tap *Send to Studio*. The first time, choose *Connect device* in the Studio, compare the 6 digits on both devices and confirm on both. If the digits differ, say no: someone else may have answered. If the app does not find the Studio, type its address as `host` or `host:port`.

**My home.** Shows the project that is open in the Studio, to look at it, walk through it and change it, like the [Android app](#android-app) with the same fingers. The entry is above the scans as soon as the iPhone is paired with a Studio. The iPhone keeps a copy, which also opens without the Studio. What is changed there is sent as soon as the Studio is found again. *Scans* at the top leads back.

- It can be held upright or on its side. The rest of the app stays upright.
- While the home is open, no scan is sent. Sending goes on afterwards by itself.
- Language, units and whether the axes are shown are the same in both parts, wherever they are changed.
- VoiceOver reads the entry, but not what is inside the home.

**Furniture from other apps.** In Files, Mail and other apps that hold files, choose *Share* and then *Open in Vistara* or *Copy to Vistara* for a `.glb` file or a picture. Vistara says when the piece is ready, and *Open My home* places it: a model in its real size, a picture asks for the size that the shop gives. If a scan is running, that comes after the scan. A file that comes before the iPhone knows a Studio waits. The copy of a picture has no place and no camera data in it.

- The Photos app may not offer Vistara. Then choose *Change*, *Add furniture* and *Photos* in *My home*.
- iOS offers the link of a page only to app extensions, and Vistara has none. Copy the link, then choose *Change*, *Add furniture* and *Paste a copied link* in *My home*.

**3D print.** Open a LiDAR scan and tap the cube button to export it directly on the iPhone as `.3mf` or `.stl`, without the Studio. Choose between the clean rooms model (solid base, thickened walls with doors and windows, optional furniture) or the thickened scanned surface, pick a scale (fit to 180 mm, 1:50, 1:100 or 1:200), and share the file to Files, AirDrop or a slicer app.

- After a lost connection it goes on by itself where it stopped, as long as the app is open. In the background it pauses. The iPhone does not lock itself while it sends.
- *Is on the Studio* means that the Studio has checked every file. The scan stays on the iPhone until you delete it there.
- With several paired Studios, the first one that answers gets the scan.
- Only complete scans can be sent, one after the other.
- Settings lists the paired Studios by day, because devices never exchange names. Removing one there does not remove the iPhone from the Studio.

## Android app

**Connecting.** Open a project in the Studio and choose *Connect device* there. The phone finds it and both show the same code. If it does not, choose *Type the address of the Studio* on the phone. The phone keeps a copy, which also works away from home. What is changed there is sent as soon as the Studio is found again.

**Looking and changing.** *Overview* shows the home from outside, *Walk* goes through the rooms at eye height. Tap something to change it: sizes, colours, wallpaper, light and notes are the same as in the Studio.

| Fingers | |
| --- | --- |
| Tap | Choose. Tap the same wall or floor again to choose nothing |
| One, on the chosen piece | Move it |
| One, anywhere else | Look around |
| Two | Move the picture and zoom, in the overview |
| Round button at the lower left | Walk. Walls stop you, furniture for a moment |

**Furniture from other apps.** In a browser, a shop or the gallery, choose *Share* and then *Vistara*. A `.glb` file becomes a piece in its real size, a picture asks for the size that the shop gives. *Add furniture* in the app opens files on the phone. The copy of a picture has no place and no camera data in it. The link of a page works like in the Studio.

**Rooms from photos.** Choose *Change*, then *Rooms from photos*, and pick 60 to 100 photos of each room, taken as [photos.md](photos.md) says. Ten or more pictures from the share menu count as photos of rooms too. They go to the Studio, also later if it is not there right now, and it builds the rooms beside what is in the project. That can take an hour. What was stopped goes on when the project is opened again, and photos that did not become a room stay in the project without being tried again. These photos keep what the camera wrote into them, because it helps to find out where they were taken.

**3D print.** Choose *3D print* in the drawer (or select a piece of furniture first) to export the local copy of the home, a storey or one piece as `.3mf` or `.stl`, even without the Studio, and share it directly to a slicer app or save it. The Studio offers the same *3D print* export in the top bar and saves to `Documents/Vistara/3D-Print`.

## VR

**Connecting.** Open a project in the Studio and choose *Connect device* there. The headset finds it and both show the same code. Where a network does not let devices find each other, choose *Type the address of the Studio* and enter what the Studio shows. From then on the headset opens whatever is open in the Studio, and every change shows on both sides. Without the Studio the last project stays usable, and its changes are sent later.

| Control | |
| --- | --- |
| Left stick | Walk. Walls stop you, furniture for a moment |
| Right stick, sideways | Turn by 30° |
| Right stick, forward | Aim, let go to jump there |
| Trigger | Choose what the ray points at, press buttons |
| Grip | Carry furniture. Near pieces follow the hand and can be lifted, far ones slide over the floor. The stick of the same hand turns the piece |
| A or X | Show or hide the panel at this hand |
| B or Y | Undo |

**Drawn by the computer** (Windows). A headset that is connected to the computer and shows its programs can also leave the drawing to it, which helps with large homes and headsets without their own processor. In the Studio choose *Connect device*, then *Walk in VR on this computer*. There is no code to compare. The Studio itself draws fewer pictures meanwhile, and closing it ends VR too.

**Eye height.** *Standing* is your real height. While you sit, it adds the 45 cm that a chair takes away, until you get up. *Sitting* is 1.2 m and *Child* 1 m. For that the floor moves, not you.

**First opening.** The first time a headset or phone opens a home, it prepares the furniture for its graphics chip, which can take a few minutes. You can walk around meanwhile. A piece is a plain box until it is ready, and the panel says how many are. The next time they are there within seconds.

**Frame rate.** *Show frame rate* in the settings of the panel hangs a small display low in the picture: frames per 
second, how many of the last 10 seconds came too late, and the time of a frame. An entry-level headset needs 72, with 
close to 0 % too late. While pieces are still loading for the first time it is worse.
