using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using Vistara.Core;

namespace Vistara.App
{
    /// The panel for what is selected, and the pieces it is made of. The Studio has a keyboard for it, a headset has buttons in place of fields.
    public abstract class Forms
    {
        static readonly string[] Paints =
        {
            "#f4f2ee", "#e6dfd3", "#d9c7ae", "#c98f6b", "#a9b8a0", "#6f8574", "#9fb4c4", "#4f6d86", "#d9b7b0", "#a65f56", "#5b5a5e", "#2f3136",
        };

        static readonly string[] Woods =
        {
            "#e3d3b8", "#d9b98c", "#c79f6b", "#b98f63", "#a97c50", "#8c5f3c", "#6b4a32", "#4a3527", "#33261e", "#cfc8bc", "#a39a8d", "#7d766c",
        };

        /// Where there is no keyboard. The text can be typed in the Studio later.
        static readonly string[] Thoughts = { "note.socket", "note.color", "note.move", "note.away", "note.measure", "note.repair", "note.nice" };

        /// Small pictures of the patterns, made once.
        static readonly Dictionary<Pattern, Texture2D> Samples = new Dictionary<Pattern, Texture2D>();

        readonly Workbench work;
        readonly bool hasKeyboard;
        protected readonly ScrollView panel;
        protected bool sliding, changed;
        bool pressed;
        bool keepsShape = true;
        /// The piece whose kind is asked for, and the room whose furniture is listed.
        string? asksWhat, opened;
        /// The note whose text is being typed.
        string? writes;
        /// Enter was pressed, so nothing more is written.
        bool leaves;

        /// The photo of a piece that is being added, and what the shop says about it: width, height, depth.
        (string File, Texture2D Look) photo;
        string pieceName = "";
        readonly double?[] pieceSize = new double?[3];

        protected Forms(Workbench work, bool hasKeyboard)
        {
            (this.work, this.hasKeyboard) = (work, hasKeyboard);
            panel = new ScrollView { name = "panel" };
            panel.AddToClassList("panel");
            Hold(panel);
            Texts.Changed += () => changed = true;
        }

        /// Pressing a button leaves the field before, and that draws the panel again. The button must still be there when it is let go.
        protected void Hold(VisualElement part)
        {
            part.RegisterCallback<PointerDownEvent>(_ => pressed = true, TrickleDown.TrickleDown);
            part.RegisterCallback<PointerUpEvent>(_ => pressed = false, TrickleDown.TrickleDown);
            // A button that is pressed gets the events of the pointer alone.
            part.RegisterCallback<PointerCaptureOutEvent>(_ => pressed = false, TrickleDown.TrickleDown);
            part.RegisterCallback<PointerLeaveEvent>(_ => pressed = false);
        }

        /// A slider or field that is in use must not be replaced under the hand of the user.
        protected bool IsUsed => sliding || work.HasPreview || pressed || (writes != null && work.Selected?.Id == writes);

        /// Null where files cannot be chosen.
        protected virtual Action? AddFurniture => null;
        /// Covers a surface with an own picture. Null where files cannot be chosen.
        protected virtual Action? AddPicture => null;

        /// A key of the texts.
        public abstract void Say(string key);

        // A piece from a photo

        /// False if this is not a picture. Size has width, height and depth, where they are known already.
        protected bool BeginPiece(string file, string? name = null, double?[]? size = null)
        {
            var look = Workbench.Look(file);
            if (look == null)
            {
                Say("photo_piece.failed");
                return false;
            }
            if (photo.Look != null)
                UnityEngine.Object.Destroy(photo.Look);
            (photo, pieceName, changed) = ((file, look), name ?? Workbench.NameOf(file), true);
            for (var i = 0; i < 3; i++)
                pieceSize[i] = size?[i];
            return true;
        }

        /// What cannot be seen in the photo.
        protected void DrawPiece(VisualElement card, Action close)
        {
            var picture = new Image { image = photo.Look, scaleMode = ScaleMode.ScaleToFit };
            picture.AddToClassList("photo");
            card.Add(picture);
            Entered(Field(card, "plan.name", pieceName), text =>
            {
                pieceName = text.Trim();
                return true;
            });
            Size("size.width", 0);
            Size("size.depth", 2);
            Size("size.height", 1);
            card.Add(new Label(Texts.Get("photo_piece.help")));
            var row = Add(card, "row");
            Button(row, "scan.close", close);
            var add = Button(row, "photo_piece.add", () =>
            {
                var missing = new[] { ("size.width", 0), ("size.depth", 2), ("size.height", 1) }.FirstOrDefault(s => pieceSize[s.Item2] == null).Item1;
                if (missing != null)
                {
                    card.Q<TextField>(missing)?.Focus();
                    return;
                }
                close();
                _ = work.AddPhoto(photo.File, pieceName, new Vec3(pieceSize[0]!.Value, pieceSize[1]!.Value, pieceSize[2]!.Value));
            });
            add.AddToClassList("main");

            void Size(string key, int axis) => Entered(Digits(Field(card, key, pieceSize[axis] is { } metres ? Texts.Show(metres) : "")), text =>
            {
                if (!Core.Length.TryRead(text, Texts.Units, out var wanted) || !Fits(wanted))
                    return false;
                pieceSize[axis] = wanted;
                return true;
            });
        }

        // For what is selected

        /// Help is a key of the texts, shown when nothing is selected.
        protected void DrawSelection(string help)
        {
            if (work.Tape.IsOn)
            {
                Title(Texts.Get("measure.title"));
                if (work.Tape.IsDone && hasKeyboard)
                {
                    DrawRealLength();
                    Help("measure.real.help");
                }
                Help("measure.help");
                Buttons(("measure.end", ToggleTape));
            }
            else if (work.PlacesNote)
            {
                Title(Texts.Get("note.title"));
                Help("note.place");
                Buttons(("note.cancel", () => work.PlaceNote(false)));
            }
            else if (work.Missing.IsOn)
            {
                Title(Texts.Get("pieces.missing"));
                Help(work.Missing.Kind == null ? "pieces.kind" : "pieces.place");
                DrawLeft();
                DrawKinds(work.Missing.Kind, kind => work.PlaceMissing(true, kind));
                Buttons(("note.cancel", () => work.PlaceMissing(false)));
            }
            else if (work.SelectedNote is { } note)
                DrawNote(note);
            else if (work.SelectedFurniture is { } piece)
                DrawFurniture(piece);
            else if (work.SelectedLight is { } lamp)
            {
                Title(lamp.Name != "" ? lamp.Name : Texts.Get("light.title"));
                DrawLamp(lamp);
                Buttons(("scan.delete", work.Delete));
            }
            else if (work.SelectedRoom is { } room)
                DrawSurface(room, work.Selected!);
            else
                DrawHome(help);
        }

        /// To go from one storey to another. Nothing if there is only one.
        protected void DrawStoreys()
        {
            if (work.Levels.Count < 2)
                return;
            var ground = work.Levels.Select((l, i) => (Away: Math.Abs(l), Index: i)).Min().Index;
            var row = Add(panel, "choice");
            for (var i = 0; i < work.Levels.Count; i++)
            {
                var index = i;
                var button = new Button(() => (work.Storey, changed) = (index, true)) { name = "storey" + i, text = Texts.Get(i == ground ? "storey.ground" : i > ground ? "storey.upper" : "storey.lower", ("number", Math.Abs(i - ground).ToString(Texts.Culture))) };
                button.EnableInClassList("chosen", i == work.Storey);
                row.Add(button);
            }
        }

        protected void DrawRealLength() =>
            Entered(Digits(Field(panel, "measure.real", Texts.Show(work.Tape.Metres!.Value))), text => Core.Length.TryRead(text, Texts.Units, out var real) && work.SetLength(real));

        protected void ToggleTape() => work.Measure(!work.Tape.IsOn);

        void DrawNote(Note note)
        {
            Title(Texts.Get("note.title"));
            if (hasKeyboard)
                Write(note);
            else
            {
                if (note.Text != "")
                    panel.Add(new Label(note.Text));
                Subtitle("note.choose");
                foreach (var key in Thoughts)
                    Button(panel, key, () => work.Do(work.Noted(note.Id, n => n with { Text = Texts.Get(key) })));
            }
            var done = new Toggle(Texts.Get("note.done")) { name = "note.done", value = note.Done };
            done.RegisterValueChangedCallback(e => work.Do(work.Noted(note.Id, n => n with { Done = e.newValue })));
            panel.Add(done);
            Buttons(("scan.delete", work.Delete), ("note.close", () => work.Select(null)));
        }

        void Write(Note note)
        {
            var field = new TextField { name = "note.text", value = note.Text, multiline = true, maxLength = Rules.LongestNote };
            field.AddToClassList("writing");
            field.RegisterCallback<FocusInEvent>(_ => writes = note.Id);
            field.RegisterCallback<FocusOutEvent>(_ => Save());
            // The panel can be drawn again before the field is left.
            field.RegisterCallback<DetachFromPanelEvent>(_ => Save());
            panel.Add(field);
            if (note.Text == "")
                field.schedule.Execute(() => field.Focus());

            void Save()
            {
                if (writes != note.Id)
                    return;
                (writes, changed) = (null, true);
                if (work.IsOpen)
                    work.Do(work.Noted(note.Id, n => n with { Text = field.value.Trim() }));
            }
        }

        void DrawFurniture(Furniture piece)
        {
            var isOutside = piece.Source == FurnitureSource.Outside;
            Title(Texts.NameOf(piece));
            foreach (var finding in work.Problems.Where(f => f.Furniture == piece.Id || f.Other == piece.Id))
                Add(panel, "hint").Add(new Label(Warnings.Describe(finding, work.Project)));
            if (piece.Stairs is { } steps)
                DrawSteps(piece, steps);
            else if (!piece.HasOriginalSize)
            {
                var hint = Add(panel, "hint");
                var o = piece.OriginalSize;
                hint.Add(new Label(Texts.Get("size.differs", ("original", $"{Texts.Show(o.X)} × {Texts.Show(o.Z)} × {Texts.Show(o.Y)}"))));
                Button(hint, "size.reset", () => work.Do(work.Piece(piece.Id, f => f.ResetSize())));
                Button(hint, "size.set_original", () => work.Do(work.Piece(piece.Id, f => f.SetSizeAsOriginal())));
            }
            if (!isOutside && piece.Stairs == null)
                DrawWhat(piece);
            Size("size.width", piece.Size.X, (s, v) => new Vec3(v, s.Y, s.Z));
            Size("size.depth", piece.Size.Z, (s, v) => new Vec3(s.X, s.Y, v));
            Size("size.height", piece.Size.Y, (s, v) => new Vec3(s.X, v, s.Z));
            if (!isOutside && piece.Stairs == null)
            {
                var shape = new Toggle(Texts.Get("size.proportions")) { value = keepsShape };
                shape.RegisterValueChangedCallback(e => keepsShape = e.newValue);
                panel.Add(shape);
            }

            var forward = piece.Rotation.ToUnity() * Vector3.forward;
            var turn = Mathf.Repeat(Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg, 360);
            Slider("furniture.turn", 0, 359, Mathf.Repeat(Mathf.Round(turn), 360), v => v.ToString("0") + "°",
                v => work.Piece(piece.Id, f => f with { Rotation = Workbench.Turned(f.Rotation, v - turn) }));
            if (isOutside)
            {
                var lowest = (float)(piece.Position.Y - piece.Size.Y / 2);
                Slider("outside.level", Mathf.Min(-5, lowest), Mathf.Max(2, lowest), lowest, v => Texts.Show(v),
                    v => work.Piece(piece.Id, f => f with { Position = new Vec3(f.Position.X, f.Position.Y + v - lowest, f.Position.Z) }));
                Buttons(("scan.delete", work.Delete));
                Help(OutsideHelp);
                return;
            }
            Buttons(("furniture.duplicate", work.Duplicate), ("scan.delete", work.Delete));
            DrawShape(piece);
            if (work.SelectedLight is { } lamp)
            {
                Subtitle("light.title");
                DrawLamp(lamp);
            }

            void Size(string key, double metres, Func<Vec3, double, Vec3> with)
            {
                Func<Project, Edit?> To(double wanted) => work.Piece(piece.Id, f =>
                {
                    var k = wanted / metres;
                    return Math.Abs(k - 1) < 1e-6 ? f : f.Resize(f.Stairs == null && (keepsShape || isOutside) ? new Vec3(f.Size.X * k, f.Size.Y * k, f.Size.Z * k) : with(f.Size, wanted));
                });
                if (hasKeyboard)
                    Entered(Digits(Field(panel, key, Texts.Show(metres))), text =>
                    {
                        if (!Core.Length.TryRead(text, Texts.Units, out var wanted) || !Fits(wanted, isOutside))
                            return false;
                        work.Do(To(wanted));
                        return true;
                    });
                else
                    Steps(key, metres, To, isOutside);
            }
        }

        /// A scan does not always know what it has found.
        void DrawWhat(Furniture piece)
        {
            if (hasKeyboard)
                Entered(Field(panel, "plan.name", piece.Name), text =>
                {
                    work.Do(work.Piece(piece.Id, f => f with { Name = text.Trim() }));
                    return true;
                });
            var isKnown = piece.Name != "" || Texts.Knows(piece.Category);
            if (!isKnown || asksWhat == piece.Id)
            {
                Help("pieces.what");
                DrawKinds(isKnown ? piece.Category : null, kind =>
                {
                    asksWhat = null;
                    work.Do(work.Piece(piece.Id, f => f with { Category = kind }));
                });
            }
            else
                Buttons(("pieces.what", () => (asksWhat, changed) = (piece.Id, true)));
        }

        void DrawKinds(string? chosen, Action<string> choose)
        {
            var row = Add(panel, "row");
            foreach (var (category, _) in Kinds.All)
                Button(row, category == "" ? "furniture.unknown" : "furniture." + category, () =>
                {
                    choose(category);
                    changed = true;
                }).EnableInClassList("chosen", category == chosen);
        }

        /// Everything that stands in the rooms of the storey in view.
        void DrawPieces()
        {
            Title(Texts.Get("pieces.title"));
            if (work.Project.Rooms.Count > 0)
                Buttons(("pieces.missing", () => work.PlaceMissing(true)));
            var rooms = Kinds.ByRoom(work.Project);
            for (var i = 0; i < rooms.Count; i++)
            {
                var (room, pieces) = rooms[i];
                if (room != null && work.Levels.Count > 1 && Storeys.At(work.Levels, room.Level) != work.Storey)
                    continue;
                VisualElement list = panel;
                if (rooms.Count > 1)
                {
                    var key = room?.Id ?? "";
                    var name = room == null ? Texts.Get("pieces.beside") : room.Name != "" ? room.Name : Texts.Get("room.number", ("number", (i + 1).ToString(Texts.Culture)));
                    var fold = new Foldout { name = "pieces " + key, text = Texts.Get("pieces.room", ("room", name), ("count", pieces.Count.ToString(Texts.Culture))), value = opened == key };
                    fold.RegisterValueChangedCallback(e => (opened, changed) = (e.newValue ? key : null, true));
                    panel.Add(fold);
                    if (opened != key)
                        continue;
                    list = fold;
                }
                foreach (var piece in pieces.OrderBy(Texts.NameOf).ThenByDescending(p => p.Size.X * p.Size.Z))
                {
                    var entry = new Button(() => work.Choose(piece)) { name = "piece " + piece.Id, text = Texts.NameOf(piece) };
                    entry.AddToClassList("piece");
                    var size = new Label($"{Texts.Show(piece.Size.X)} \u00d7 {Texts.Show(piece.Size.Z)}") { pickingMode = PickingMode.Ignore };
                    size.AddToClassList("measure");
                    entry.Add(size);
                    list.Add(entry);
                }
            }
            Add(panel, "gap");
        }

        void DrawSteps(Furniture piece, StairsShape now)
        {
            var row = Add(panel, "covers");
            foreach (var shape in (StairsShape[])Enum.GetValues(typeof(StairsShape)))
            {
                var button = Button(row, "stairs." + shape.ToString().ToLowerInvariant(), () => work.Do(work.Piece(piece.Id, f => (f.Resize(Stairs.Usual(shape, f.Size.Y)) with { Stairs = shape }).SetSizeAsOriginal())));
                button.EnableInClassList("chosen", shape == now);
            }
            var tiles = Stairs.Tiles(now, piece.Size);
            var first = tiles[0];
            panel.Add(new Label(Texts.Get("stairs.steps", ("count", tiles.Count.ToString(Texts.Culture)), ("height", Texts.Show(first.Top)), ("depth", Texts.Show(first.Front - first.Back)))));
            if (!work.Levels.Any(l => Math.Abs(l - Stairs.Top(piece)) <= 0.05))
                Add(panel, "hint").Add(new Label(Texts.Get("stairs.nowhere")));
        }

        /// Says what is shown of the scan while a piece is added.
        protected virtual void DrawLeft() { }

        /// For a piece from a photo, where a 3D model can be made of it.
        protected virtual void DrawShape(Furniture piece) { }

        /// A garden is larger than any piece of furniture.
        protected static bool Fits(double metres, bool isOutside = false) => isOutside ? metres >= 1 && metres <= 500 : metres >= 0.01 && metres <= 20;

        /// A length with a button to each side that goes on while it is held.
        void Steps(string key, double metres, Func<double, Func<Project, Edit?>> change, bool isOutside = false)
        {
            var step = (Texts.Units == Units.Imperial ? 0.0254 / 2 : 0.01) * (isOutside ? 10 : 1);
            var wanted = metres;
            var row = Add(panel, "steps");
            row.Add(new Label(Texts.Get(key)));
            var number = new Label(Texts.Show(metres));
            number.AddToClassList("length");
            Side("−", -step);
            row.Add(number);
            Side("+", step);

            void Side(string sign, double by)
            {
                var button = new RepeatButton(() =>
                {
                    // To the next full step first.
                    var next = (by > 0 ? Math.Floor(wanted / step + 1e-6) + 1 : Math.Ceiling(wanted / step - 1e-6) - 1) * step;
                    if (!Fits(next, isOutside))
                        return;
                    wanted = next;
                    number.text = Texts.Show(wanted);
                    work.Preview(change(wanted));
                }, 400, 60) { text = sign, name = key + sign };
                button.AddToClassList("unity-button");
                button.RegisterCallback<PointerUpEvent>(_ => work.Commit());
                button.RegisterCallback<PointerCaptureOutEvent>(_ => work.Commit());
                row.Add(button);
            }
        }

        void DrawLamp(Core.Light lamp)
        {
            var on = new Toggle(Texts.Get("light.on")) { value = lamp.On };
            on.RegisterValueChangedCallback(e => work.Do(work.Lamp(lamp.Id, l => l with { On = e.newValue })));
            panel.Add(on);
            Slider("light.brightness", 50, 4000, (float)lamp.Lumen, v => $"{v.ToString("0", Texts.Culture)} lm", v => work.Lamp(lamp.Id, l => l with { Lumen = Math.Round(v / 10) * 10 }));
            Slider("light.warmth", 1800, 6500, (float)lamp.Kelvin, v => $"{v.ToString("0", Texts.Culture)} K", v => work.Lamp(lamp.Id, l => l with { Kelvin = Math.Round(v / 50) * 50 }));
        }

        void DrawSurface(Room room, Selection s)
        {
            var id = s.Area switch { PaintArea.Floor => room.FloorMaterial, PaintArea.Ceiling => room.CeilingMaterial, _ => room.Walls[s.Wall].Material };
            var material = work.Project.Materials.FirstOrDefault(m => m.Id == id) ?? new Core.Material();
            var color = material.Color;
            Title(Texts.Get(s.Area switch { PaintArea.Floor => "paint.floor", PaintArea.Ceiling => "paint.ceiling", _ => "paint.wall" }));
            if (room.Name != "")
                panel.Add(new Label(room.Name));
            DrawCovers(s.Area, material);
            var swatches = Add(panel, "swatches");
            foreach (var paint in material.Pattern is { } wood && Patterns.IsWood(wood) ? Woods : Paints)
            {
                var swatch = new Button(() => work.Paint(s.Area, paint)) { tooltip = paint, name = paint };
                swatch.AddToClassList("swatch");
                swatch.EnableInClassList("chosen", paint == color);
                swatch.style.backgroundColor = ProjectView.Parse(paint);
                swatches.Add(swatch);
            }
            if (hasKeyboard)
                Entered(Field(panel, "paint.color", color), text =>
                {
                    var wanted = "#" + text.Trim().TrimStart('#').ToLowerInvariant();
                    if (wanted.Length != 7 || !wanted.Skip(1).All(Uri.IsHexDigit))
                        return false;
                    work.Paint(s.Area, wanted);
                    return true;
                });
            if (material.TextureSize != null && (material.Pattern == null || Patterns.HasPieces(material.Pattern.Value)))
            {
                var width = Patterns.PieceOf(material);
                Func<Project, Edit?> To(double wanted) => work.Cover(s.Area, m => Patterns.WithPiece(m, wanted));
                var key = material.Pattern == null ? "cover.picture.width" : "cover.width";
                if (hasKeyboard)
                    Entered(Digits(Field(panel, key, Texts.Show(width))), text =>
                    {
                        if (!Core.Length.TryRead(text, Texts.Units, out var wanted) || !Fits(wanted))
                            return false;
                        work.Do(To(wanted));
                        return true;
                    });
                else
                    Steps(key, width, To);
            }
            if (material.Pattern is { } pattern && Patterns.HasPieces(pattern))
                Buttons(("cover.turn", () => work.Do(work.Cover(s.Area, m => m with { Turned = !m.Turned }))));
            if (s.Area == PaintArea.Wall)
                Buttons(("paint.walls", () => work.Do(work.Cover(PaintArea.Walls, m => m))));
        }

        void DrawCovers(PaintArea area, Core.Material now)
        {
            var row = Add(panel, "covers");
            Cover("cover.paint", null, now.Color, now.Pattern == null && now.Texture == null,
                () => work.Do(work.Cover(area, m => new Core.Material { Color = m.Color })));
            foreach (var pattern in (Pattern[])Enum.GetValues(typeof(Pattern)))
            {
                var usual = Patterns.Cover(pattern);
                Cover("cover." + pattern.ToString().ToLowerInvariant(), Sample(pattern), now.Pattern == pattern ? now.Color : usual.Color, now.Pattern == pattern,
                    () => work.Do(work.Cover(area, _ => usual)));
            }
            if (AddPicture is { } add)
                Buttons(("cover.picture", add));

            void Cover(string key, Texture2D? sample, string color, bool isChosen, Action choose)
            {
                var button = new Button(choose) { name = key };
                button.AddToClassList("cover");
                button.EnableInClassList("chosen", isChosen);
                var look = Add(button, "sample");
                if (sample == null)
                    look.style.backgroundColor = ProjectView.Parse(color);
                else
                {
                    look.style.backgroundImage = sample;
                    look.style.unityBackgroundImageTintColor = ProjectView.Parse(color);
                }
                button.Add(new Label(Texts.Get(key)));
                row.Add(button);
            }
        }

        static Texture2D Sample(Pattern pattern)
        {
            if (Samples.TryGetValue(pattern, out var known) && known != null)
                return known;
            var (width, height, rgb) = Patterns.Draw(pattern, false, 192);
            // Not the whole repetition: a few planks or tiles say more.
            const int Wide = 108, High = 66;
            var part = new byte[Wide * High * 3];
            for (var y = 0; y < High; y++)
                Array.Copy(rgb, y % height * width * 3, part, y * Wide * 3, Wide * 3);
            var sample = new Texture2D(Wide, High, TextureFormat.RGB24, false);
            sample.SetPixelData(part, 0);
            sample.Apply(false, true);
            return Samples[pattern] = sample;
        }
        void DrawHome(string help)
        {
            DrawPieces();
            DrawProblems();
            DrawNotes();
            Subtitle("daylight.title");
            var day = work.Project.Daylight;
            var time = DateTime.ParseExact(day.Time, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
            static string Write(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
            Slider("daylight.time", 0, 1435, time.Hour * 60 + time.Minute, v => time.Date.AddMinutes(Five(v)).ToString("t", Texts.Culture),
                v => work.Day(d => d with { Time = Write(time.Date.AddMinutes(Five(v))) }));
            Slider("daylight.date", 1, 365, time.DayOfYear, v => new DateTime(time.Year, 1, 1).AddDays((int)v - 1).ToString("M", Texts.Culture),
                v => work.Day(d => d with { Time = Write(new DateTime(time.Year, 1, 1).AddDays((int)v - 1) + time.TimeOfDay) }));
            Slider("daylight.latitude", -66, 66, day.Latitude, v => $"{Mathf.Abs(Mathf.Round(v))}° {(v < 0 ? "S" : "N")}",
                v => work.Day(d => d with { Latitude = Mathf.RoundToInt(v) }));
            Slider("daylight.north", 0, 359, (float)((day.North % 360 + 360) % 360), v => v.ToString("0") + "°",
                v => work.Day(d => d with { North = Mathf.Round(v) }));
            if (AddFurniture is { } add)
                Buttons(("furniture.add", add), ("light.add", work.AddLamp));
            else
                Buttons(("light.add", work.AddLamp));
            if (work.Levels.Count > 1)
                Buttons(("stairs.add", work.AddStairs));
            DrawOutside();
            Help(help);
        }

        /// Null where it cannot be made.
        protected virtual Action? AddOutside => null;
        protected virtual Action? PlanFlight => null;
        /// A key of the texts.
        protected virtual string OutsideHelp => "outside.help";

        void DrawOutside()
        {
            var isThere = work.Outside != null;
            if (!isThere && AddOutside == null)
                return;
            Subtitle("outside.title");
            if (!isThere)
            {
                Buttons(("outside.add", AddOutside!));
                if (PlanFlight is { } plan)
                    Buttons(("flight.title", plan));
                return;
            }
            if (!work.IsInside)
            {
                var show = new Toggle(Texts.Get("outside.show")) { name = "outside.show", value = work.ShowsOutside };
                show.RegisterValueChangedCallback(e => (work.ShowsOutside, changed) = (e.newValue, true));
                panel.Add(show);
            }
            Buttons(("outside.adjust", work.ChooseOutside));
        }

        protected void Help(string key)
        {
            var label = new Label(Texts.Get(key));
            label.AddToClassList("help");
            panel.Add(label);
        }

        void DrawProblems()
        {
            Title(Texts.Get("check.title"));
            var show = new Toggle(Texts.Get("check.show")) { name = "check.show", value = work.ShowsProblems };
            show.RegisterValueChangedCallback(e => (work.ShowsProblems, changed) = (e.newValue, true));
            panel.Add(show);
            if (!work.ShowsProblems)
                return;
            foreach (var finding in work.Problems)
            {
                var entry = new Button(() => work.Choose(finding)) { text = Warnings.Describe(finding, work.Project) };
                entry.AddToClassList("problem");
                panel.Add(entry);
            }
            if (work.Problems.Count == 0)
                panel.Add(new Label(Texts.Get("check.none")));
        }

        void DrawNotes()
        {
            Subtitle("note.all");
            foreach (var note in work.Project.Notes.OrderBy(n => n.Done))
            {
                var entry = new Button(() => work.Choose(note)) { text = note.Done ? Texts.Get("note.done.entry", ("note", Pins.Short(note))) : Pins.Short(note) };
                entry.AddToClassList("note");
                entry.EnableInClassList("done", note.Done);
                panel.Add(entry);
            }
            Buttons(("note.add", () => work.PlaceNote(true)));
        }

        static int Five(float minutes) => Mathf.RoundToInt(minutes / 5) * 5;

        /// Language, units and what is drawn over the rooms.
        protected void DrawSettings(VisualElement into)
        {
            into.Add(new Label(Texts.Get("settings.language")));
            Choice(into, new[] { "English", "Deutsch" }, (int)Texts.Language, i => Texts.Set((Language)i, Texts.Units));
            into.Add(new Label(Texts.Get("settings.units")));
            Choice(into, new[] { "settings.units.metric", "settings.units.imperial" }, (int)Texts.Units, i => Texts.Set(Texts.Language, (Units)i));
            var axes = new Toggle(Texts.Get("settings.axes")) { name = "settings.axes", value = work.ShowsAxes };
            axes.RegisterValueChangedCallback(e => (work.ShowsAxes, changed) = (e.newValue, true));
            into.Add(axes);
        }

        // Pieces

        protected static VisualElement Add(VisualElement parent, string kind)
        {
            var element = new VisualElement { name = kind };
            element.AddToClassList(kind);
            parent.Add(element);
            return element;
        }

        protected static Label Heading(string text)
        {
            var label = new Label(text);
            label.AddToClassList("heading");
            return label;
        }

        protected void Title(string text) => panel.Add(Heading(text));

        protected void Subtitle(string key)
        {
            var label = new Label(Texts.Get(key));
            label.AddToClassList("subheading");
            panel.Add(label);
        }

        protected static Button Button(VisualElement parent, string key, Action action)
        {
            var button = new Button(action) { name = key, text = Texts.Get(key) };
            parent.Add(button);
            return button;
        }

        protected void Buttons(params (string Key, Action Action)[] buttons)
        {
            var row = Add(panel, "row");
            foreach (var (key, action) in buttons)
                Button(row, key, action);
        }

        protected void Choice(VisualElement parent, string[] keys, int chosen, Action<int> choose)
        {
            var row = Add(parent, "choice");
            for (var i = 0; i < keys.Length; i++)
            {
                var index = i;
                Button(row, keys[i], () =>
                {
                    choose(index);
                    changed = true;
                }).EnableInClassList("chosen", i == chosen);
            }
        }

        protected static TextField Field(VisualElement parent, string key, string value)
        {
            var field = new TextField(Texts.Get(key)) { name = key, value = value };
            parent.Add(field);
            return field;
        }

        /// The keyboard of a phone opens with the digits then. Those have no signs for feet and inches.
        static TextField Digits(TextField field)
        {
            if (Texts.Units == Units.Metric)
                field.keyboardType = TouchScreenKeyboardType.NumbersAndPunctuation;
            return field;
        }

        /// The field that is being written in.
        protected static TextField? Writing(VisualElement root) =>
            root.panel?.focusController.focusedElement is VisualElement e ? e as TextField ?? e.GetFirstAncestorOfType<TextField>() : null;

        /// Everything was drawn again, so there is a new field in the place of the one that is being written in.
        protected void WriteOn(VisualElement root, string? name)
        {
            if (!string.IsNullOrEmpty(name) && !leaves)
                root.Q<TextField>(name)?.Focus();
        }

        /// Takes the text on Enter and when the field is left. What cannot be read goes back to the last value.
        protected void Entered(TextField field, Func<string, bool> take)
        {
            field.isDelayed = true;
            field.selectAllOnFocus = true;
            field.RegisterCallback<KeyDownEvent>(e => leaves = e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter, TrickleDown.TrickleDown);
            field.RegisterCallback<FocusInEvent>(_ => leaves = false);
            field.RegisterValueChangedCallback(e =>
            {
                if (!take(e.newValue))
                    field.SetValueWithoutNotify(e.previousValue);
                changed = true;
            });
        }

        /// Shows the change while the slider moves and makes it one step when it is let go.
        void Slider(string key, float low, float high, float value, Func<float, string> show, Func<float, Func<Project, Edit?>> change)
        {
            var slider = new Slider(Texts.Get(key), low, high) { name = key, value = value };
            var number = new Label(show(value));
            number.AddToClassList("number");
            slider.Add(number);
            slider.RegisterCallback<PointerDownEvent>(_ => sliding = true, TrickleDown.TrickleDown);
            slider.RegisterCallback<PointerCaptureOutEvent>(_ => End());
            slider.RegisterCallback<PointerUpEvent>(_ => End());
            slider.RegisterValueChangedCallback(e =>
            {
                number.text = show(e.newValue);
                if (sliding)
                    work.Preview(change(e.newValue));
                else
                    work.Do(change(e.newValue));
            });
            panel.Add(slider);

            void End()
            {
                sliding = false;
                work.Commit();
            }
        }
    }
}
