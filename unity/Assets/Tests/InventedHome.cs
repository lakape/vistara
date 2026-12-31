using System.Collections.Generic;
using System.Linq;
using Vistara.Core;

namespace Vistara.App.Tests
{
    /// A home of any size, two rooms deep. Every room has a door, a window, a lamp, its own paint, and furniture on a grid.
    static class InventedHome
    {
        const double Wide = 5, Deep = 4, High = 2.5;

        public static Project Make(int rooms, int pieces, IReadOnlyList<string>? models = null)
        {
            var project = new Project { Name = "Invented" };
            var (all, paint, furniture, lamps) = (new List<Room>(), new List<Material>(), new List<Furniture>(), new List<Light>());
            for (var r = 0; r < rooms; r++)
            {
                var (x, z) = (r / 2 * Wide, r % 2 * Deep);
                var corners = new[] { new Vec2(x, z), new Vec2(x + Wide, z), new Vec2(x + Wide, z + Deep), new Vec2(x, z + Deep) };
                paint.Add(new Material { Id = "paint" + r, Color = "#d8d2c8" });
                all.Add(new Room
                {
                    Id = "room" + r,
                    Height = High,
                    Floor = corners,
                    FloorMaterial = "paint" + r,
                    Walls = corners.Select((c, i) => new Wall
                    {
                        Start = c,
                        End = corners[(i + 1) % 4],
                        Material = "paint" + r,
                        Openings = i == (r % 2 == 0 ? 2 : 0) ? new[] { new Opening { Kind = OpeningKind.Door, Offset = 2, Width = 0.9, Height = 2, Hinge = Hinge.Start, OpensInward = r % 2 == 0 } }
                            : i == (r % 2 == 0 ? 0 : 2) ? new[] { new Opening { Kind = OpeningKind.Window, Offset = 1.5, Sill = 0.9, Width = 2, Height = 1.2 } } : new Opening[0],
                    }).ToArray(),
                });
                lamps.Add(new Light { Id = "lamp" + r, Position = new Vec3(x + Wide / 2, 2.2, z + Deep / 2), Lumen = 1000 });
            }
            var each = (pieces + rooms - 1) / rooms;
            for (var i = 0; i < pieces; i++)
            {
                var (r, at) = (i % rooms, i / rooms);
                var across = System.Math.Max(1, (int)System.Math.Ceiling(System.Math.Sqrt(each * Wide / Deep)));
                var size = new Vec3(0.6, 0.5 + at % 4 * 0.2, 0.5);
                furniture.Add(new Furniture
                {
                    Id = "piece" + i,
                    Category = "storage",
                    Model = models?[i % models.Count],
                    Position = new Vec3(r / 2 * Wide + (at % across + 0.5) * Wide / across, size.Y / 2, r % 2 * Deep + (at / across + 0.5) * Deep / System.Math.Ceiling((double)each / across)),
                    Size = size,
                    OriginalSize = size,
                });
            }
            return project with { Rooms = all, Materials = paint, Furniture = furniture, Lights = lamps };
        }
    }
}