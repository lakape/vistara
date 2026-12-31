# UI design rules

Every UI change follows these principles and recorded decisions.
Only document what no linter or test checks. Nothing here may be reversed without asking the maintainer.

## Principles

- English default, German selectable in the app.

## Decisions

- **The logo is two walls that meet as a V,** with an open white door in the right one, on graphite: `assets/icon.svg`. It uses the blues of the Studio and no warm colour.
- **A scan is editable at once.** Furniture, walls, floors and light can be changed as soon as the scan is open in the Studio. No step asks the user to cut out or mark anything first.
- **Scanned and added furniture behave the same.** Both are moved, resized, deleted and lit in the same way.
- **All furniture is listed by room** while nothing is selected, one room open at a time. *Add a missing piece* on top of the list is for what the scan did not recognise: a kind and a place are enough. While a place is chosen, the Studio shows in orange what the scan saw and no piece has. Taking the shape from the scan is one step to undo.
- **Resizing is free, with a way back.** When an object differs from its original size, a hint shows it with 2 buttons:
  - *Reset to original size*
  - *Set as original size*, for dimensions that arrived wrong
- **After a scan without LiDAR the app shows a map from above** of where photos were taken and what seems to be missing, and all photos. The map draws no walls, because nobody knows them yet. While scanning it is there too, small, and turns with the user. It never keeps anybody from ending a room.
- **A corner or a wall of the floor plan can be clicked, dragged and deleted.** Near it is enough to hit it.
- **The Studio also shows the scan the way it really looks,** with the photos on it, like the iPhone does.
- **Units can be switched in the app** between metric (m, cm) and imperial (miles, feet, inches).
- **The user walks through the rooms,** from one to the next, in VR and in the Studio.
- **Axes in every app** at the upper right of the rooms, like in Blender: x red, y green, z blue and up, with darker balls at the other ends. They are shown until somebody hides them in the settings. A click on a ball shows the home from that side, and dragging anywhere in their circle turns the view freely, also to below. The home never stands on its head. In VR they float at the panel, or over the left hand while there is none.
- **Undo and redo** are Ctrl+Z and Ctrl+Y on every keyboard, by the letter on the key.
- **Nobody gets stuck:** on foot every gap can be passed, also the narrowest. That a passage is too narrow is said by the warning.
- **Checks are part of the app:** tape measure, door swing, warning for narrow passages, eye height standing, sitting and as a child, notes in the room.
