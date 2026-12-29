using Vistara.Core;

/// An invented flat. The same content lies in fixtures/invented for the other apps.
static class Sample
{
    public static readonly Room Living = new()
    {
        Id = "living",
        Name = "Living room",
        Floor = [new(0, 0), new(5, 0), new(5, 4), new(0, 4)],
        Height = 2.5,
        FloorMaterial = "oak",
        CeilingMaterial = "white",
        Walls =
        [
            new() { Start = new(0, 0), End = new(5, 0), Material = "white", Openings = [new() { Kind = OpeningKind.Window, Offset = 1.5, Sill = 0.9, Width = 1.8, Height = 1.3 }] },
            new() { Start = new(5, 0), End = new(5, 4), Material = "white", Openings = [new() { Kind = OpeningKind.Door, Offset = 2.8, Width = 0.9, Height = 2.05, Hinge = Hinge.Start, OpensInward = true }] },
            new() { Start = new(5, 4), End = new(0, 4), Material = "sage" },
            new() { Start = new(0, 4), End = new(0, 0), Material = "white" },
        ],
    };

    static readonly Room Bedroom = new()
    {
        Id = "bedroom",
        Name = "Bedroom",
        Floor = [new(5.1, 0), new(8.6, 0), new(8.6, 4), new(5.1, 4)],
        Height = 2.5,
        FloorMaterial = "oak",
        CeilingMaterial = "white",
        Walls =
        [
            new() { Start = new(5.1, 0), End = new(8.6, 0), Material = "white", Openings = [new() { Kind = OpeningKind.Window, Offset = 1, Sill = 0.9, Width = 1.4, Height = 1.3 }] },
            new() { Start = new(8.6, 0), End = new(8.6, 4), Material = "white" },
            new() { Start = new(8.6, 4), End = new(5.1, 4), Material = "white" },
            new() { Start = new(5.1, 4), End = new(5.1, 0), Material = "white", Openings = [new() { Kind = OpeningKind.Door, Offset = 0.3, Width = 0.9, Height = 2.05, Hinge = Hinge.End }] },
        ],
    };

    public static readonly Furniture Sofa = new()
    {
        Id = "sofa",
        Name = "Sofa",
        Category = "sofa",
        Position = new(2.5, 0.4, 3.45),
        Rotation = new(0, 1, 0, 0),
        Size = new(2.2, 0.8, 0.95),
        OriginalSize = new(2.2, 0.8, 0.95),
    };

    static readonly Furniture Lamp = new()
    {
        Id = "lamp",
        Name = "Floor lamp",
        Category = "lamp",
        Source = FurnitureSource.Added,
        Position = new(0.5, 0.8, 3.5),
        Size = new(0.4, 1.6, 0.4),
        OriginalSize = new(0.4, 1.5, 0.4),
    };

    public static readonly Project Flat = new()
    {
        Name = "Invented flat",
        Rooms = [Living, Bedroom],
        Materials =
        [
            new() { Id = "white", Name = "White paint", Color = "#f4f2ee" },
            new() { Id = "sage", Name = "Sage green paint", Color = "#a9b8a0" },
            new() { Id = "oak", Name = "Oak floor", Color = "#b98f63", Roughness = 0.5 },
        ],
        Furniture =
        [
            Sofa,
            new() { Id = "table", Name = "Coffee table", Category = "table", Position = new(2.5, 0.21, 2.1), Size = new(1.1, 0.42, 0.6), OriginalSize = new(1.1, 0.42, 0.6) },
            new() { Id = "bed", Name = "Bed", Category = "bed", Position = new(7.5, 0.25, 2), Size = new(2.1, 0.5, 1.6), OriginalSize = new(2.1, 0.5, 1.6) },
            Lamp,
        ],
        Lights = [new() { Id = "lamp-light", Name = "Floor lamp", Position = new(0.5, 1.5, 3.5), Furniture = "lamp" }],
        Notes = [new() { Id = "note", Text = "Blue would be nice here", Position = new(2, 1.5, 4) }],
    };

    public static readonly Scan Scan = new()
    {
        Id = "flat",
        Rooms = [Living with { FloorMaterial = null, CeilingMaterial = null, Walls = [.. Living.Walls.Select(w => w with { Material = null })] }],
        Furniture = [new() { Id = "sofa", Category = "sofa", Position = Sofa.Position, Rotation = Sofa.Rotation, Size = Sofa.Size, Confidence = 0.9 }],
        HasMesh = true,
        Frames =
        [
            new()
            {
                Photo = "photos/0001.jpg",
                Depth = "depth/0001.png",
                Position = new(2.5, 1.5, 0.5),
                Rotation = new(0, 1, 0, 0),
                Width = 1920,
                Height = 1440,
                Focal = new(1450, 1450),
                Center = new(960, 720),
                Exposure = 0.01,
                Iso = 200,
                Kelvin = 4100,
            },
        ],
    };
}
