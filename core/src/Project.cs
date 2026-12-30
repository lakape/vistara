using System;
using System.Collections.Generic;

namespace Vistara.Core
{
    // Metres, right-handed, Y up, as in glTF and ARKit. Rotations are quaternions.
    // Everything is immutable: a change is a new record, which is what undo and sync keep.

    public readonly struct Vec2 : IEquatable<Vec2>
    {
        public Vec2(double x, double y) => (X, Y) = (x, y);
        public double X { get; }
        public double Y { get; }
        public bool Equals(Vec2 other) => X == other.X && Y == other.Y;
        public override bool Equals(object? other) => other is Vec2 v && Equals(v);
        public override int GetHashCode() => HashCode.Combine(X, Y);
    }

    public readonly struct Vec3 : IEquatable<Vec3>
    {
        public Vec3(double x, double y, double z) => (X, Y, Z) = (x, y, z);
        public double X { get; }
        public double Y { get; }
        public double Z { get; }
        public bool Equals(Vec3 other) => X == other.X && Y == other.Y && Z == other.Z;
        public override bool Equals(object? other) => other is Vec3 v && Equals(v);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        public override string ToString() => $"{X} {Y} {Z}";
    }

    public readonly struct Rotation : IEquatable<Rotation>
    {
        public Rotation(double x, double y, double z, double w) => (X, Y, Z, W) = (x, y, z, w);
        public static readonly Rotation None = new Rotation(0, 0, 0, 1);
        public double X { get; }
        public double Y { get; }
        public double Z { get; }
        public double W { get; }
        public bool Equals(Rotation other) => X == other.X && Y == other.Y && Z == other.Z && W == other.W;
        public override bool Equals(object? other) => other is Rotation r && Equals(r);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z, W);
    }

    /// Whatever can be edited on its own. The id never changes and is unique in the project.
    public abstract record Part
    {
        public string Id { get; init; } = "";

        public static string NewId() => Guid.NewGuid().ToString("N");
    }

    public sealed record Project
    {
        /// Raise this with every change of the format. An older app refuses the file instead of losing what it does not know.
        public const int CurrentFormat = 1;

        public int Format { get; init; } = CurrentFormat;
        public string Name { get; init; } = "";
        public Daylight Daylight { get; init; } = new Daylight { Id = "daylight" };
        public IReadOnlyList<Room> Rooms { get; init; } = Array.Empty<Room>();
        public IReadOnlyList<Material> Materials { get; init; } = Array.Empty<Material>();
        public IReadOnlyList<Furniture> Furniture { get; init; } = Array.Empty<Furniture>();
        public IReadOnlyList<Light> Lights { get; init; } = Array.Empty<Light>();
        public IReadOnlyList<Plan> Plans { get; init; } = Array.Empty<Plan>();
        public IReadOnlyList<Note> Notes { get; init; } = Array.Empty<Note>();
    }

    public sealed record Room : Part
    {
        public string Name { get; init; } = "";
        /// Corners as x and z, in order around the room, without repeating the first one.
        public IReadOnlyList<Vec2> Floor { get; init; } = Array.Empty<Vec2>();
        /// Height of the floor above zero.
        public double Level { get; init; }
        public double Height { get; init; }
        public string? FloorMaterial { get; init; }
        public string? CeilingMaterial { get; init; }
        /// The inner side of each wall. 2 rooms that share a wall each have their own side.
        public IReadOnlyList<Wall> Walls { get; init; } = Array.Empty<Wall>();
    }

    public sealed record Wall
    {
        public Vec2 Start { get; init; }
        public Vec2 End { get; init; }
        public string? Material { get; init; }
        public IReadOnlyList<Opening> Openings { get; init; } = Array.Empty<Opening>();
    }

    public enum OpeningKind { Door, Window, Passage }

    public enum Hinge { None, Start, End }

    public sealed record Opening
    {
        public OpeningKind Kind { get; init; }
        /// From the start of the wall to the near edge.
        public double Offset { get; init; }
        /// From the floor to the lower edge.
        public double Sill { get; init; }
        public double Width { get; init; }
        public double Height { get; init; }
        /// The side of the door leaf that is fixed. Start is the edge at Offset. None: the door slides, or the side is not known.
        public Hinge Hinge { get; init; }
        /// The leaf swings into this room. A door between 2 rooms is an opening in both walls and opens inward in one of them.
        public bool OpensInward { get; init; }
    }

    public sealed record Material : Part
    {
        public string Name { get; init; } = "";
        /// #rrggbb, multiplied with the texture if there is one.
        public string Color { get; init; } = "#ffffff";
        public string? Texture { get; init; }
        /// In place of a texture: every app draws it itself.
        public Pattern? Pattern { get; init; }
        /// The pattern runs across.
        public bool Turned { get; init; }
        /// Real size of one repetition of the texture or the pattern.
        public Vec2? TextureSize { get; init; }
        public double Roughness { get; init; } = 0.8;
        public double Metallic { get; init; }
    }

    /// Outside: the house and its garden as they are seen from outside, as one piece around the rooms. It is no furniture to walk around.
    public enum FurnitureSource { Scanned, Added, Outside }

    public sealed record Furniture : Part
    {
        public string Name { get; init; } = "";
        /// Lower case, for example sofa, table, chair, bed, storage, lamp. Free text for what is unknown.
        public string Category { get; init; } = "";
        public FurnitureSource Source { get; init; }
        /// A model in assets/. Its bounding box is scaled to Size. Without a model it is a box.
        public string? Model { get; init; }
        /// A photo for a piece without a model.
        public string? Photo { get; init; }
        /// Set for stairs, which every app draws itself.
        public StairsShape? Stairs { get; init; }
        /// Centre of the bounding box.
        public Vec3 Position { get; init; }
        public Rotation Rotation { get; init; } = Rotation.None;
        public Vec3 Size { get; init; }
        public Vec3 OriginalSize { get; init; }

        [Newtonsoft.Json.JsonIgnore]
        public bool HasOriginalSize => !Differs(Size.X, OriginalSize.X) && !Differs(Size.Y, OriginalSize.Y) && !Differs(Size.Z, OriginalSize.Z);

        /// Back to the original size. The piece stays on the floor: its lower side does not move.
        public Furniture ResetSize() => Resize(OriginalSize);

        public Furniture SetSizeAsOriginal() => this with { OriginalSize = Size };

        /// The lower side stays where it is. Only for pieces that stand upright.
        public Furniture Resize(Vec3 size) => this with
        {
            Size = size,
            Position = new Vec3(Position.X, Position.Y + (size.Y - Size.Y) / 2, Position.Z),
        };

        /// Less than 1 mm is rounding, not a change.
        static bool Differs(double a, double b) => Math.Abs(a - b) >= 0.001;
    }

    /// The picture of a floor plan below the home, to draw rooms over it. Its right side is positive x, its lower side positive z.
    public sealed record Plan : Part
    {
        /// A png or jpg in assets/.
        public string Image { get; init; } = "";
        /// The upper left corner of the picture as x and z.
        public Vec2 Corner { get; init; }
        /// Width and height of the whole picture in the home.
        public Vec2 Size { get; init; }
        /// Of the floor it shows.
        public double Level { get; init; }
    }

    /// A thought where it belongs.
    public sealed record Note : Part
    {
        public string Text { get; init; } = "";
        public bool Done { get; init; }
        /// In the room, or from the middle of its furniture in shares of the size. So moving the piece does not change the note,
        /// and cannot replace a text that somebody else is writing.
        public Vec3 Position { get; init; }
        /// May be gone already if 2 devices worked at the same time. The note then has no place, but its text is not lost.
        public string? Furniture { get; init; }
    }

    public enum LightKind { Point, Spot, Area }

    public sealed record Light : Part
    {
        public string Name { get; init; } = "";
        public LightKind Kind { get; init; }
        public Vec3 Position { get; init; }
        /// A spot or area light shines along its negative Z axis.
        public Rotation Rotation { get; init; } = Rotation.None;
        public double Lumen { get; init; } = 800;
        public double Kelvin { get; init; } = 2700;
        public bool On { get; init; } = true;
        /// Full opening of a spot in degrees.
        public double Angle { get; init; } = 60;
        /// Width and height of an area light.
        public Vec2? Area { get; init; }
        /// The furniture this light moves with. Position and rotation stay in the room.
        public string? Furniture { get; init; }
    }

    public sealed record Daylight : Part
    {
        /// Local time as yyyy-MM-ddTHH:mm.
        public string Time { get; init; } = "2026-06-21T12:00";
        /// Whole degrees only: enough for the sun, too little to find a home.
        public int Latitude { get; init; } = 45;
        /// Positive to the east.
        public int Longitude { get; init; }
        /// Hours the local time is ahead of UTC, summer time included.
        public double UtcOffset { get; init; }
        /// Degrees from negative Z to north, clockwise seen from above.
        public double North { get; init; }
    }
}

namespace System.Runtime.CompilerServices
{
    /// Lets netstandard2.1 compile init properties.
    static class IsExternalInit { }
}
