using System;
using System.Collections.Generic;

namespace Vistara.Core
{
    /// What a device recorded, kept unchanged. The import turns it into rooms and furniture.
    public sealed record Scan
    {
        public const int CurrentFormat = 1;
        public const string Mesh = "mesh.ply";

        public int Format { get; init; } = CurrentFormat;
        public string Id { get; init; } = "";
        /// Without materials. Empty if the device cannot recognise rooms.
        public IReadOnlyList<Room> Rooms { get; init; } = Array.Empty<Room>();
        public IReadOnlyList<FoundFurniture> Furniture { get; init; } = Array.Empty<FoundFurniture>();
        /// mesh.ply lies beside this file.
        public bool HasMesh { get; init; }
        public IReadOnlyList<Frame> Frames { get; init; } = Array.Empty<Frame>();
        /// Ordinary photos of rooms, photos/<name>.jpg, and nobody knows yet where they were taken. The photo program makes another scan from them. They keep what the camera wrote into them, as it helps with that.
        public IReadOnlyList<string>? Loose { get; init; }
    }

    public sealed record FoundFurniture : Part
    {
        public string Category { get; init; } = "";
        public Vec3 Position { get; init; }
        public Rotation Rotation { get; init; } = Rotation.None;
        public Vec3 Size { get; init; }
        public double Confidence { get; init; } = 1;
    }

    /// A photo and where it was taken. The camera looks along its negative Z axis, Y is up in the photo.
    public sealed record Frame
    {
        /// photos/<name>.jpg, without metadata.
        public string Photo { get; init; } = "";
        /// depth/<name>.png: 16 bit grey, millimetres along the view axis, 0 is unknown. Same view as the photo in any resolution.
        public string? Depth { get; init; }
        public Vec3 Position { get; init; }
        public Rotation Rotation { get; init; } = Rotation.None;
        public int Width { get; init; }
        public int Height { get; init; }
        /// Focal length and optical centre in pixels of the photo, from its upper left corner.
        public Vec2 Focal { get; init; }
        public Vec2 Center { get; init; }
        /// Exposure time in seconds and sensor sensitivity, to compare brightness between photos.
        public double? Exposure { get; init; }
        public double? Iso { get; init; }
        /// Estimated colour temperature of the light in the room.
        public double? Kelvin { get; init; }
    }
}
