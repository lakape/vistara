using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Vistara.App;
using Vistara.Core;

namespace Vistara.Studio
{
    public enum PlanTool { Change, Scale, Move, Room, Door, Window, Passage }

    /// The home from above over the picture of its floor plan. Rooms, doors and windows are drawn and changed here.
    public sealed class PlanTable
    {
        /// So near on the screen means exactly there.
        const float ReachPixels = 10, DragPixels = 4;
        /// A corner is small, so it can be taken from a little farther away.
        const float GrabPixels = 16;

        /// What is chosen: a corner, an opening, a wall if Opening is less than 0, or a room if Wall is too.
        public readonly struct Chosen : IEquatable<Chosen>
        {
            public readonly string Room;
            public readonly int Wall, Opening;
            public readonly Vec2? Corner;
            /// Which end of a wall moves if its length is typed: the one that was clicked.
            public readonly bool MovesEnd;

            public Chosen(string room, int wall = -1, int opening = -1, Vec2? corner = null, bool movesEnd = false) => (Room, Wall, Opening, Corner, MovesEnd) = (room, wall, opening, corner, movesEnd);

            public bool Equals(Chosen other) => (Room, Wall, Opening, MovesEnd) == (other.Room, other.Wall, other.Opening, other.MovesEnd) && Nullable.Equals(Corner, other.Corner);
        }

        readonly StudioApp app;
        readonly GameObject root;
        readonly Transform picture;
        readonly UnityEngine.Material paper;
        readonly Ink floor, chosenFloor, other, walls, doors, windows, passages, live, grid, pieces;
        readonly List<Sign> signs = new List<Sign>(), numbers = new List<Sign>(), names = new List<Sign>();
        readonly AppAssets assets;
        readonly UnityEngine.Material grey;
        readonly List<Vec2> corners = new List<Vec2>();
        string? shownImage;
        PlanTool tool;
        Vec2? pointer, first, grabbed;
        /// A corner or a wall that is being moved, and what the pointer would take.
        Chosen? held, hovered;
        Vector2 pressedAt;
        bool pressed, moved;
        int used;
        double level;

        public PlanTable(StudioApp app, AppAssets assets)
        {
            (this.app, this.assets) = (app, assets);
            root = new GameObject("Plan");
            paper = new UnityEngine.Material(assets.line);
            paper.SetColor("_BaseColor", Color.white);
            picture = Sign.Shape(PrimitiveType.Quad, root.transform, paper);
            grey = Sign.Plain(assets, new Color(0.35f, 0.38f, 0.42f));
            floor = new Ink(root.transform, assets.highlight, new Color(0.29f, 0.56f, 0.85f, 0.2f), 0.01f);
            chosenFloor = new Ink(root.transform, assets.highlight, new Color(0.1f, 0.45f, 0.95f, 0.35f), 0.012f);
            other = new Ink(root.transform, assets.highlight, new Color(0.85f, 0.35f, 0.05f, 0.6f), 0.015f);
            walls = new Ink(root.transform, assets.line, new Color(0.08f, 0.25f, 0.5f), 0.02f);
            passages = new Ink(root.transform, assets.line, new Color(0.62f, 0.66f, 0.7f), 0.03f);
            doors = new Ink(root.transform, assets.line, new Color(0.8f, 0.36f, 0.05f), 0.03f);
            windows = new Ink(root.transform, assets.line, new Color(0.1f, 0.65f, 0.75f), 0.03f);
            live = new Ink(root.transform, assets.line, new Color(0.15f, 0.5f, 1f), 0.04f);
            grid = new Ink(root.transform, assets.highlight, new Color(0, 0, 0, 0.16f), 0.005f);
            pieces = new Ink(root.transform, assets.line, new Color(0.45f, 0.25f, 0.6f), 0.035f);
            root.transform.SetParent(app.Signs, false);
            root.SetActive(false);
        }

        public bool IsOn
        {
            get => root != null && root.activeSelf;
            set
            {
                root.SetActive(value);
                Forget();
                (tool, Choice) = (IsEmpty ? PlanTool.Room : PlanTool.Change, null);
            }
        }

        public PlanTool Tool
        {
            get => app.Tape.IsOn ? PlanTool.Scale : tool;
            set
            {
                app.Cancel();
                Forget();
                app.Tape.IsOn = value == PlanTool.Scale;
                if (value != PlanTool.Scale)
                    tool = value;
                Choice = null;
            }
        }

        public Chosen? Choice { get; private set; }
        /// Corners of the room that is being drawn.
        public int Corners => corners.Count;
        /// Of rooms that are drawn from now on.
        public double Height { get; set; } = 2.5;

        /// The storey on the table, as a place in the list. Undo and other devices can move it a little.
        public int Storey
        {
            get => app.Levels.Select((l, i) => (Away: Math.Abs(l - level), Index: i)).DefaultIfEmpty().Min().Index;
            set
            {
                app.Cancel();
                Forget();
                app.Tape.Restart();
                level = value < app.Levels.Count ? app.Levels[value] : 0;
                Choice = null;
            }
        }

        public double Level => Storey < app.Levels.Count ? app.Levels[Storey] : 0;
        public bool IsEmpty => !Rooms.Any();
        /// Null for a storey that was scanned.
        public Plan? Plan => app.Project.Plans.FirstOrDefault(p => Math.Abs(p.Level - Level) < Storeys.Least);

        /// The place of the picture, or of the rooms if there is none.
        public Plan Paper
        {
            get
            {
                if (Plan is { } plan)
                    return plan with { Level = Level };
                var all = Rooms.SelectMany(r => r.Floor).DefaultIfEmpty().ToArray();
                var corner = new Vec2(all.Min(c => c.X) - 1, all.Min(c => c.Y) - 1);
                return new Plan { Corner = corner, Size = new Vec2(all.Max(c => c.X) + 1 - corner.X, all.Max(c => c.Y) + 1 - corner.Y), Level = Level };
            }
        }

        float MetresPerPixel => app.Rig.Camera.orthographicSize * 2 / Mathf.Max(1, app.Rig.Camera.pixelHeight);
        double Reach => ReachPixels * MetresPerPixel;
        IEnumerable<Room> Rooms => app.Project.Rooms.Where(r => Tracing.IsAt(r, Level));

        /// The room of whatever is chosen.
        public Room? ChosenRoom => Choice == null ? null : app.Project.Rooms.FirstOrDefault(r => r.Id == Choice.Value.Room);

        /// Null if it is not there any more, for example after a step back.
        public Vec2? ChosenCorner => Choice?.Corner is { } at && ChosenRoom is { } room && Tracing.Corners(room).Any(c => Tracing.Distance(c, at) <= 0.001) ? at : (Vec2?)null;

        public Wall? ChosenWall => WallOf(Choice);

        Wall? WallOf(Chosen? chosen) => chosen is { Wall: >= 0, Opening: < 0 } c && app.Project.Rooms.FirstOrDefault(r => r.Id == c.Room) is { } room && c.Wall < room.Walls.Count ? room.Walls[c.Wall] : null;

        public Opening? ChosenOpening => Choice is { Wall: >= 0, Opening: >= 0 } c && ChosenRoom is { } room && c.Wall < room.Walls.Count && c.Opening < room.Walls[c.Wall].Openings.Count
            ? room.Walls[c.Wall].Openings[c.Opening] : null;

        void Forget()
        {
            corners.Clear();
            (pointer, first, grabbed, pressed, held, hovered) = (null, null, null, false, null, null);
        }

        // Mouse and keyboard

        public void Point(Mouse mouse, bool overInterface, bool isFree)
        {
            var at = mouse.position.ReadValue();
            var place = Place(at);
            if (mouse.leftButton.wasPressedThisFrame && !overInterface)
            {
                (pressed, moved, pressedAt) = (true, false, at);
                held = Tool == PlanTool.Change && Find(place) is { } there && (there.Corner != null || WallOf(there) != null) ? there : (Chosen?)null;
                grabbed = held != null ? held.Value.Corner ?? place : Tool == PlanTool.Move ? place : (Vec2?)null;
            }
            if (pressed && mouse.leftButton.isPressed)
            {
                moved |= Vector2.Distance(at, pressedAt) > DragPixels;
                if (moved && grabbed is { } from)
                    Drag(from, place, isFree);
                else if (moved)
                    app.Rig.Pan(mouse.delta.ReadValue());
            }
            if (pressed && mouse.leftButton.wasReleasedThisFrame)
            {
                pressed = false;
                if (moved && grabbed != null)
                    app.Commit();
                else if (!moved)
                    Click(place, isFree);
                (grabbed, held) = (null, null);
            }
            hovered = Tool != PlanTool.Change || overInterface ? null : held ?? Find(place);
            if (overInterface)
                return;
            Aim(place, isFree);
            if (mouse.rightButton.isPressed || mouse.middleButton.isPressed)
                app.Rig.Pan(mouse.delta.ReadValue());
            app.Rig.Zoom(Mathf.Clamp(mouse.scroll.ReadValue().y, -3, 3), at);
        }

        Vec2 Place(Vector2 screen)
        {
            var at = app.Rig.Camera.ScreenPointToRay(screen).origin.ToVistara();
            return new Vec2(at.X, at.Z);
        }

        public void Aim(Vec2 at, bool isFree)
        {
            pointer = Tool switch
            {
                PlanTool.Room => isFree ? at : Snap(at, corners, Rooms.SelectMany(r => r.Floor)),
                PlanTool.Scale => isFree || first == null ? at : Tracing.Snap(at, Reach, new[] { first.Value }),
                _ => at,
            };
            if (Tool == PlanTool.Scale)
                app.Tape.Aim(Hit(pointer.Value), this);
            else if (Kind is { } kind && first is { } from)
                app.Preview(p => Tracing.AddOpening(p, kind, from, at, Level));
        }

        OpeningKind? Kind => Tool switch { PlanTool.Door => OpeningKind.Door, PlanTool.Window => OpeningKind.Window, PlanTool.Passage => OpeningKind.Passage, _ => null };

        RaycastHit Hit(Vec2 at) => new RaycastHit { point = at.ToUnity(Level + 0.05), normal = Vector3.up };

        public void Click(Vec2 at, bool isFree)
        {
            Aim(at, isFree);
            var place = pointer!.Value;
            switch (Tool)
            {
                case PlanTool.Scale:
                    app.Tape.Press(Hit(place), this);
                    first = app.Tape.IsDone ? (Vec2?)null : place;
                    break;
                case PlanTool.Room:
                    if (corners.Count >= 3 && Tracing.Distance(place, corners[0]) <= Reach)
                        CloseRoom();
                    else if (corners.Count == 0 || Tracing.Distance(place, corners[corners.Count - 1]) > 0.01)
                        corners.Add(place);
                    break;
                case PlanTool.Move:
                    break;
                case PlanTool.Change:
                    Choice = Find(at);
                    break;
                default:
                    if (first == null)
                    {
                        if (Rooms.Any(r => r.Walls.Any(w => Tracing.Beside(w, at).Away <= 0.6)))
                            first = at;
                        else
                            app.Tell("plan.no_wall");
                        break;
                    }
                    if (app.HasPreview)
                        app.Commit();
                    else
                        app.Tell("plan.no_wall");
                    first = null;
                    break;
            }
        }

        public void CloseRoom()
        {
            var edit = Tracing.AddRoom(app.Project, corners, Level, Height);
            if (edit == null)
            {
                app.Tell("plan.no_room");
                return;
            }
            corners.Clear();
            app.Do(_ => edit);
        }

        /// To the corners of the same room first. Those of another room lie behind a wall, which is often thinner than the reach.
        Vec2 Snap(Vec2 at, IEnumerable<Vec2> own, IEnumerable<Vec2> others)
        {
            var (near, far) = (Tracing.Snap(at, Reach, own), Tracing.Snap(at, Reach / 2, others));
            return new Vec2(near.X != at.X ? near.X : far.X, near.Y != at.Y ? near.Y : far.Y);
        }

        void Drag(Vec2 from, Vec2 to, bool isFree)
        {
            if (Tool == PlanTool.Move)
            {
                if (Plan is { } plan)
                    app.Preview(p => p.Plans.FirstOrDefault(o => o.Id == plan.Id) is { } now
                        ? Edit.Of(Change.Replace(now, now with { Corner = new Vec2(now.Corner.X + to.X - from.X, now.Corner.Y + to.Y - from.Y) })) : null);
                return;
            }
            if (!(held is { } chosen))
                return;
            if (chosen.Corner == null)
            {
                app.Preview(p => p.Rooms.FirstOrDefault(r => r.Id == chosen.Room) is { } room && chosen.Wall < room.Walls.Count ? Tracing.SlideWall(p, room, chosen.Wall, from, to, isFree ? 0 : Reach) : null);
                Choice = chosen;
                return;
            }
            var place = to;
            // With the rooms as they were before the drag.
            app.Preview(p =>
            {
                var rooms = p.Rooms.Where(r => Tracing.IsAt(r, Level)).ToArray();
                var own = rooms.First(r => r.Id == chosen.Room);
                if (!isFree)
                    place = Tracing.Snap(own, from, to, Reach);
                if (!isFree && place.Equals(to))
                {
                    var others = rooms.Where(r => !Tracing.Corners(r).Any(c => Tracing.Distance(c, from) <= 0.001)).SelectMany(r => r.Floor);
                    place = Snap(to, own.Floor.Where(c => Tracing.Distance(c, from) > 0.001), others);
                }
                return Tracing.MoveCorner(p, from, place, Level);
            });
            Choice = new Chosen(chosen.Room, corner: app.HasPreview ? place : from);
        }

        Chosen? Find(Vec2 at)
        {
            var corner = Rooms.SelectMany(r => Tracing.Corners(r).Select(c => (Is: new Chosen(r.Id, corner: c), Away: Tracing.Distance(c, at)))).Where(c => c.Away <= GrabPixels * MetresPerPixel).OrderBy(c => c.Away).ToArray();
            if (corner.Length > 0)
                return corner[0].Is;
            var openings = Rooms.SelectMany(r => r.Walls.SelectMany((w, i) => w.Openings.Select((o, n) =>
            {
                var (along, away) = Tracing.Beside(w, at);
                return (Is: new Chosen(r.Id, i, n), Away: away, Fits: along >= o.Offset - Reach && along <= o.Offset + o.Width + Reach);
            }))).Where(o => o.Fits && o.Away <= Reach).OrderBy(o => o.Away).ToArray();
            if (openings.Length > 0)
                return openings[0].Is;
            var walls = Rooms.SelectMany(r => r.Walls.Select((w, i) =>
            {
                var (along, away) = Tracing.Beside(w, at);
                return (Is: new Chosen(r.Id, i, movesEnd: along > Tracing.Distance(w.Start, w.End) / 2), Away: away);
            })).Where(w => w.Away <= Reach).OrderBy(w => w.Away).ToArray();
            if (walls.Length > 0)
                return walls[0].Is;
            return Rooms.Where(r => Tracing.Contains(r, at)).OrderBy(r => Tracing.Area(r.Floor)).FirstOrDefault() is { } room ? new Chosen(room.Id) : (Chosen?)null;
        }

        /// Takes back the last point. False if there is none.
        public bool StepBack()
        {
            if (corners.Count > 0)
                corners.RemoveAt(corners.Count - 1);
            else if (first != null)
            {
                app.Cancel();
                app.Tape.Restart();
                first = null;
            }
            else
                return false;
            return true;
        }

        public void Escape()
        {
            app.Cancel();
            if (corners.Count > 0 || first != null || grabbed != null)
            {
                app.Tape.Restart();
                Forget();
            }
            else if (Choice != null)
                Choice = null;
            else
                Tool = PlanTool.Change;
        }

        // Changes to what is chosen

        public void Delete()
        {
            if (ChosenOpening != null)
                ChangeOpening(_ => null);
            else if (ChosenCorner is { } corner)
            {
                if (!Try(p => Tracing.RemoveCorner(p, corner, Level)))
                    return;
            }
            else if (ChosenWall != null)
            {
                var wall = Choice!.Value.Wall;
                if (!Try(p => p.Rooms.FirstOrDefault(r => r.Id == Choice.Value.Room) is { } now ? Tracing.RemoveWall(now, wall) : null))
                    return;
            }
            else if (Choice is { } old && (old.Corner != null || old.Wall >= 0))
            {
                // It has gone in the meantime. The room it was in stays.
            }
            else if (ChosenRoom is { } room)
                app.Do(p => p.Rooms.FirstOrDefault(r => r.Id == room.Id) is { } now ? Edit.Of(Change.Delete(now)) : null);
            Choice = null;
        }

        /// False if a room would not be one any more, and the user knows.
        bool Try(Func<Project, Edit?> change)
        {
            var worked = false;
            app.Do(p =>
            {
                var edit = change(p);
                worked = edit != null;
                return edit;
            });
            if (!worked)
                app.Tell("plan.needed");
            return worked;
        }

        public void SetLength(double metres)
        {
            if (ChosenWall != null && Choice is { } c)
                Try(p => p.Rooms.FirstOrDefault(r => r.Id == c.Room) is { } room ? Tracing.SetLength(p, room, c.Wall, metres, c.MovesEnd) : null);
        }

        /// In the middle of the wall. It is chosen, so the next drag takes it.
        public void AddCorner()
        {
            if (!(ChosenWall is { } wall) || !(Choice is { } c))
                return;
            var middle = Tracing.At(wall, Tracing.Distance(wall.Start, wall.End) / 2);
            if (Try(p => p.Rooms.FirstOrDefault(r => r.Id == c.Room) is { } room ? Tracing.AddCorner(room, c.Wall, middle) : null))
                Choice = new Chosen(c.Room, corner: middle);
        }

        public void ChangeRoom(Func<Room, Room> change)
        {
            if (ChosenRoom is { } room)
                app.Do(p => p.Rooms.FirstOrDefault(r => r.Id == room.Id) is { } now ? Edit.Of(Change.Replace(now, change(now))) : null);
        }

        public void ChangeOpening(Func<Opening, Opening?> change)
        {
            if (ChosenOpening != null && ChosenRoom is { } room)
                app.Do(_ => Tracing.ChangeOpening(app.Project, room, Choice!.Value.Wall, Choice.Value.Opening, change));
        }

        // Drawing

        public void Update(Camera eye)
        {
            if (!IsOn || !app.IsOpen)
                return;
            ShowPicture(Paper);
            var pixel = MetresPerPixel;
            used = 0;
            foreach (var ink in Inks)
                ink.Begin(pixel, (float)Level);
            // The storey below shines through, or the one above a basement.
            var beside = Storey > 0 ? Storey - 1 : 1;
            foreach (var room in app.Project.Rooms.Where(r => app.Levels.Count > 1 && Storeys.At(app.Levels, r.Level) == beside))
                foreach (var wall in room.Walls)
                    other.Line(wall.Start, wall.End, 4);
            var chosen = Choice is { Wall: < 0, Corner: null } ? ChosenRoom : null;
            foreach (var room in Rooms)
            {
                (room == chosen ? chosenFloor : floor).Fill(room);
                foreach (var wall in room.Walls)
                    walls.Line(wall.Start, wall.End, 3);
                for (var i = 0; i < room.Walls.Count; i++)
                    for (var n = 0; n < room.Walls[i].Openings.Count; n++)
                        DrawOpening(room, room.Walls[i], room.Walls[i].Openings[n], Choice?.Equals(new Chosen(room.Id, i, n)) == true);
                if (room == chosen)
                    foreach (var wall in room.Walls)
                        Length(wall.Start, wall.End, eye);
                else if (room.Name != "")
                    Write(new Vec2(room.Floor.Average(c => c.X), room.Floor.Average(c => c.Y)), room.Name, eye);
                if (Tool == PlanTool.Change)
                    foreach (var corner in Tracing.Corners(room))
                        walls.Dot(corner, 6);
            }
            if (Tool == PlanTool.Change)
                DrawChosen(eye);
            foreach (var stairs in app.Project.Furniture.Where(f => f.Stairs != null && (Math.Abs(Stairs.Foot(f) - Level) < Stairs.Step || Math.Abs(Stairs.Top(f) - Level) < Stairs.Step)))
                DrawSteps(stairs);
            DrawPointer(eye);
            for (var i = used; i < signs.Count; i++)
                signs[i].Hide();
            foreach (var ink in Inks)
                ink.End();
        }

        Ink[] Inks => new[] { floor, chosenFloor, other, walls, doors, windows, passages, live, grid, pieces };

        /// One storey for somebody who has to read places from the picture: a grid in metres, the indexes of the walls, and the furniture. Eye looks at all of it afterwards. Only for a table that the user does not see.
        public void Picture(Camera eye, int storey)
        {
            root.transform.SetParent(null, false);
            root.SetActive(true);
            level = app.Levels[storey];
            var paper = Paper;
            ShowPicture(paper);
            var pieces = app.Project.Furniture.Where(f => f.Source != FurnitureSource.Outside && Storeys.At(app.Levels, f.Position.Y - f.Size.Y / 2) == storey).ToArray();
            var all = Rooms.SelectMany(r => r.Floor).Concat(pieces.SelectMany(Corners)).Append(paper.Corner).Append(new Vec2(paper.Corner.X + paper.Size.X, paper.Corner.Y + paper.Size.Y)).ToArray();
            var (left, top, right, bottom) = (Math.Floor(all.Min(c => c.X)), Math.Floor(all.Min(c => c.Y)), Math.Ceiling(all.Max(c => c.X)), Math.Ceiling(all.Max(c => c.Y)));
            var size = Math.Max(right - left, bottom - top);
            var (margin, step) = (size * 0.05, size > 60 ? 10 : size > 25 ? 5 : size > 12 ? 2 : 1);

            eye.orthographic = true;
            eye.orthographicSize = (float)Math.Max((bottom - top) / 2 + margin * 1.5, ((right - left) / 2 + margin * 1.5) / eye.aspect);
            eye.fieldOfView = 40;
            eye.transform.SetPositionAndRotation(new Vec2((left + right - margin) / 2, (top + bottom - margin) / 2).ToUnity(level + eye.orthographicSize / Mathf.Tan(20 * Mathf.Deg2Rad)), Rig.Down);
            var pixel = eye.orthographicSize * 2 / eye.pixelHeight;
            foreach (var ink in Inks)
                ink.Begin(pixel, (float)level);
            var (usedNumbers, usedNames, usedSigns) = (0, 0, 0);

            for (var x = left; x <= right; x += size > 60 ? 10 : 1)
                grid.Line(new Vec2(x, top), new Vec2(x, bottom), (int)Math.Round(x) % 5 == 0 ? 3 : 1);
            for (var z = top; z <= bottom; z += size > 60 ? 10 : 1)
                grid.Line(new Vec2(left, z), new Vec2(right, z), (int)Math.Round(z) % 5 == 0 ? 3 : 1);
            for (var x = Math.Ceiling(left / step) * step; x <= right; x += step)
                Tag(numbers, ref usedNumbers, grey, new Vec2(x, top - margin * 0.7), $"{x:0}", 0.6f);
            for (var z = Math.Ceiling(top / step) * step; z <= bottom; z += step)
                Tag(numbers, ref usedNumbers, grey, new Vec2(left - margin * 0.7, z), $"{z:0}", 0.6f);

            foreach (var piece in pieces)
            {
                if (piece.Stairs != null)
                    DrawSteps(piece);
                var c = Corners(piece);
                for (var i = 0; i < 4; i++)
                    this.pieces.Line(c[i], c[(i + 1) % 4], i == 0 ? 6 : 2);
                Tag(names, ref usedNames, this.pieces.Material, new Vec2(piece.Position.X, piece.Position.Z), Short(piece.Name != "" ? piece.Name : piece.Category), 0.45f);
            }
            foreach (var lamp in app.Project.Lights.Where(l => l.Furniture == null && Storeys.At(app.Levels, l.Position.Y) == storey))
                live.Dot(new Vec2(lamp.Position.X, lamp.Position.Z), 7);
            foreach (var room in Rooms)
            {
                floor.Fill(room);
                for (var i = 0; i < room.Walls.Count; i++)
                {
                    var wall = room.Walls[i];
                    walls.Line(wall.Start, wall.End, 3);
                    foreach (var opening in wall.Openings)
                        DrawOpening(room, wall, opening, false);
                    var length = Tracing.Distance(wall.Start, wall.End);
                    if (length < margin * 0.5)
                        continue;
                    // On the inner side, beside the middle, where a door often is.
                    var at = Tracing.At(wall, length * 0.3);
                    var (x, y) = ((wall.End.Y - wall.Start.Y) / length, -(wall.End.X - wall.Start.X) / length);
                    var inside = Tracing.Contains(room, new Vec2(at.X + x * 0.02, at.Y + y * 0.02)) ? 1 : -1;
                    Tag(numbers, ref usedNumbers, grey, new Vec2(at.X + x * inside * margin * 0.35, at.Y + y * inside * margin * 0.35), i.ToString(), 0.45f);
                }
                Tag(signs, ref usedSigns, walls.Material, new Vec2(room.Floor.Average(c => c.X), room.Floor.Average(c => c.Y)), Short(room.Name != "" ? room.Name : room.Id), 0.7f);
            }
            foreach (var (pool, count) in new[] { (numbers, usedNumbers), (names, usedNames), (signs, usedSigns) })
                for (var i = count; i < pool.Count; i++)
                    pool[i].Hide();
            foreach (var ink in Inks)
                ink.End();

            void Tag(List<Sign> pool, ref int count, UnityEngine.Material ground, Vec2 at, string text, float by)
            {
                if (count == pool.Count)
                    pool.Add(new Sign("Sign", root.transform, assets, ground));
                pool[count++].Show(at.ToUnity(level + 0.3), text, eye, by);
            }

            // The front first.
            static Vec2[] Corners(Furniture f) => new[] { (-0.5f, 0.5f), (0.5f, 0.5f), (0.5f, -0.5f), (-0.5f, -0.5f) }
                .Select(c => (f.Position.ToUnity() + f.Rotation.ToUnity() * new Vector3(c.Item1 * (float)f.Size.X, 0, c.Item2 * (float)f.Size.Z)).ToVistara()).Select(c => new Vec2(c.X, c.Z)).ToArray();
            static string Short(string text) => text.Length > 18 ? text.Substring(0, 17) + "." : text;
        }

        public void Hide() => root.SetActive(false);

        /// The first step is the thick one.
        void DrawSteps(Furniture stairs)
        {
            var tiles = Stairs.Tiles(stairs.Stairs!.Value, stairs.Size);
            foreach (var tile in tiles)
            {
                var c = Stairs.Outline(stairs, tile);
                for (var i = 0; i < 4; i++)
                    pieces.Line(c[i], c[(i + 1) % 4], tile.Equals(tiles[0]) && i == 2 ? 5 : 1.5f);
            }
        }

        void DrawOpening(Room room, Wall wall, Opening opening, bool isChosen)
        {
            var ink = isChosen ? live : opening.Kind switch { OpeningKind.Door => doors, OpeningKind.Window => windows, _ => passages };
            var (start, end) = (Tracing.At(wall, opening.Offset), Tracing.At(wall, opening.Offset + opening.Width));
            ink.Line(start, end, 6);
            if (opening.Kind != OpeningKind.Door || !opening.OpensInward || opening.Hinge == Hinge.None)
                return;
            // The leaf and its way.
            var (hinge, shut) = opening.Hinge == Hinge.Start ? (start, end) : (end, start);
            var (x, y) = (shut.X - hinge.X, shut.Y - hinge.Y);
            var middle = Tracing.At(wall, opening.Offset + opening.Width / 2);
            var side = Tracing.Contains(room, new Vec2(middle.X - y * 0.05, middle.Y + x * 0.05)) ? 1 : -1;
            Vec2 Leaf(double angle) => new Vec2(hinge.X + x * Math.Cos(angle) - side * y * Math.Sin(angle), hinge.Y + y * Math.Cos(angle) + side * x * Math.Sin(angle));
            const int Steps = 12;
            for (var i = 0; i < Steps; i++)
                ink.Line(Leaf(Math.PI / 2 * i / Steps), Leaf(Math.PI / 2 * (i + 1) / Steps), 1);
            ink.Line(hinge, Leaf(Math.PI / 2), 2);
        }

        void DrawChosen(Camera eye)
        {
            if (hovered?.Corner is { } near)
                live.Dot(near, 10);
            else if (WallOf(hovered) is { } wall)
                live.Line(wall.Start, wall.End, 4);
            if (ChosenCorner is { } corner)
            {
                live.Dot(corner, 12);
                foreach (var beside in ChosenRoom!.Walls.Where(w => Tracing.Distance(w.Start, corner) <= 0.001 || Tracing.Distance(w.End, corner) <= 0.001))
                    Length(beside.Start, beside.End, eye);
            }
            else if (ChosenWall is { } own)
            {
                live.Line(own.Start, own.End, 6);
                live.Dot(Choice!.Value.MovesEnd ? own.End : own.Start, 11);
                Length(own.Start, own.End, eye);
            }
        }

        void DrawPointer(Camera eye)
        {
            foreach (var corner in corners)
                live.Dot(corner, 4);
            for (var i = 0; i + 1 < corners.Count; i++)
                live.Line(corners[i], corners[i + 1], 3);
            if (!(pointer is { } at) || Tool == PlanTool.Change || Tool == PlanTool.Scale || Tool == PlanTool.Move)
                return;
            live.Dot(at, 5);
            if (first is { } from)
                live.Dot(from, 4);
            if (corners.Count == 0)
                return;
            live.Line(corners[corners.Count - 1], at, 2);
            Length(corners[corners.Count - 1], at, eye);
        }

        void Length(Vec2 a, Vec2 b, Camera eye)
        {
            var metres = Tracing.Distance(a, b);
            if (metres > 40 * MetresPerPixel)
                Write(new Vec2((a.X + b.X) / 2, (a.Y + b.Y) / 2), Texts.Show(metres), eye);
        }

        void Write(Vec2 at, string text, Camera eye)
        {
            if (used == signs.Count)
                signs.Add(new Sign("Sign", root.transform, assets, walls.Material));
            signs[used++].Show(at.ToUnity(Level + 0.3), text, eye);
        }

        /// White paper without a plan.
        void ShowPicture(Plan plan)
        {
            picture.SetPositionAndRotation(new Vec2(plan.Corner.X + plan.Size.X / 2, plan.Corner.Y + plan.Size.Y / 2).ToUnity(Level), Rig.Down);
            picture.localScale = new Vector3((float)plan.Size.X, (float)plan.Size.Y, 1);
            if (shownImage == plan.Image)
                return;
            shownImage = plan.Image;
            if (paper.mainTexture != null)
                UnityEngine.Object.Destroy(paper.mainTexture);
            paper.mainTexture = plan.Image == "" ? null : app.Picture(plan.Image);
        }

        /// Flat shapes of one colour that are drawn again for every picture, so that lines keep their width on the screen.
        sealed class Ink
        {
            readonly UnityEngine.Mesh mesh = new UnityEngine.Mesh();
            readonly List<Vector3> points = new List<Vector3>();
            readonly List<int> triangles = new List<int>();
            readonly float above;
            float pixel, level;

            public UnityEngine.Material Material { get; }

            public Ink(Transform parent, UnityEngine.Material like, Color color, float above)
            {
                this.above = above;
                Material = new UnityEngine.Material(like);
                Material.SetColor("_BaseColor", color);
                Material.SetFloat("_Cull", 0);
                mesh.MarkDynamic();
                var shape = new GameObject("Ink");
                shape.transform.SetParent(parent, false);
                shape.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = shape.AddComponent<MeshRenderer>();
                (renderer.sharedMaterial, renderer.shadowCastingMode) = (Material, ShadowCastingMode.Off);
            }

            public void Begin(float pixel, float level)
            {
                (this.pixel, this.level) = (pixel, level);
                points.Clear();
                triangles.Clear();
            }

            public void End()
            {
                mesh.Clear();
                mesh.SetVertices(points);
                mesh.SetTriangles(triangles, 0);
            }

            Vector3 On(Vec2 at) => at.ToUnity(level + above);

            public void Line(Vec2 from, Vec2 to, float pixels)
            {
                var (a, b) = (On(from), On(to));
                var along = (b - a).normalized * (pixels * pixel / 2);
                var side = new Vector3(-along.z, 0, along.x);
                Quad(a - along + side, b + along + side, b + along - side, a - along - side);
            }

            public void Dot(Vec2 at, float pixels)
            {
                var (middle, r) = (On(at), pixels * pixel);
                Quad(middle + new Vector3(-r, 0, 0), middle + new Vector3(0, 0, r), middle + new Vector3(r, 0, 0), middle + new Vector3(0, 0, -r));
            }

            public void Fill(Room room)
            {
                var corners = room.Floor.Select(On).ToArray();
                foreach (var (a, b, c) in RoomMesh.Triangles(corners))
                {
                    triangles.AddRange(new[] { points.Count, points.Count + 1, points.Count + 2 });
                    points.AddRange(new[] { corners[a], corners[b], corners[c] });
                }
            }

            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                var n = points.Count;
                points.AddRange(new[] { a, b, c, d });
                triangles.AddRange(new[] { n, n + 1, n + 2, n, n + 2, n + 3 });
            }
        }
    }
}
