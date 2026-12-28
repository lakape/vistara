using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Vistara.Core;
using Vistara.Core.Sync;
using Light = Vistara.Core.Light;
using Material = Vistara.Core.Material;
using Mesh = Vistara.Core.Mesh;

namespace Vistara.App.Tests
{
    /// core/test covers the behaviour. This is what can only break in Unity: reflection, stripping, the libraries and the border.
    public sealed class CoreInUnityTest
    {
        string dir = "";

        [SetUp]
        public void Open() => dir = Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath, Part.NewId())).FullName;

        [TearDown]
        public void Close() => Directory.Delete(dir, true);

        static readonly Room Room = new Room
        {
            Id = "room",
            Name = "Room",
            Height = 2.5,
            Floor = new[] { new Vec2(0, 0), new Vec2(4, 0), new Vec2(4, 3), new Vec2(0, 3) },
            Walls = new[]
            {
                new Wall { Start = new Vec2(0, 0), End = new Vec2(4, 0), Material = "paint",
                    Openings = new[] { new Opening { Kind = OpeningKind.Door, Offset = 1, Width = 0.9, Height = 2, Hinge = Hinge.End, OpensInward = true } } },
                new Wall { Start = new Vec2(4, 0), End = new Vec2(4, 3) },
                new Wall { Start = new Vec2(4, 3), End = new Vec2(0, 3) },
                new Wall { Start = new Vec2(0, 3), End = new Vec2(0, 0) },
            },
        };

        [Test]
        public void A_project_survives_writing_and_reading()
        {
            var project = new Project
            {
                Name = "Invented",
                Rooms = new[] { Room },
                Materials = new[] { new Material { Id = "paint", Color = "#336699", TextureSize = new Vec2(1, 2) } },
                Furniture = new[] { new Furniture { Id = "table", Category = "table", Position = new Vec3(2, 0.4, 1.5), Size = new Vec3(1.2, 0.8, 0.8), OriginalSize = new Vec3(1, 0.8, 0.8) } },
                Lights = new[] { new Light { Id = "lamp", Kind = LightKind.Area, Position = new Vec3(2, 2.4, 1.5), Area = new Vec2(0.3, 0.3), Furniture = "table" } },
            };
            var folder = ProjectFolder.Create(dir, project);
            folder.Save(project);
            Assert.AreEqual(Json.Write(project), Json.Write(folder.Load()));
        }

        [Test]
        public void A_scan_becomes_furniture()
        {
            var folder = ProjectFolder.Create(dir, new Project { Name = "Invented" });
            var scan = new Scan
            {
                Id = "scan",
                HasMesh = true,
                Rooms = new[] { Room },
                Furniture = new[] { new FoundFurniture { Id = "found", Category = "table", Position = new Vec3(2, 0.4, 1.5), Size = new Vec3(1, 0.8, 0.8) } },
            };
            Directory.CreateDirectory(folder.ScanFolder("scan"));
            using (var file = File.Create(Path.Combine(folder.ScanFolder("scan"), Scan.Mesh)))
                Ply.Write(file, RoomWithBlock());
            ProjectFolder.WriteScan(folder.ScanFolder("scan"), scan);

            var project = folder.Load().Apply(Import.Run(folder, "scan"));
            folder.Save(project);

            Assert.AreEqual(1, project.Rooms.Count);
            var table = project.Furniture.Single();
            Assert.AreEqual("table", table.Category);
            Assert.AreEqual(1, table.Size.X, 0.05);
            Assert.AreEqual(0.8, table.Size.Y, 0.05);
            Assert.IsTrue(File.Exists(folder.Asset(table.Model!)));
        }

        [Test]
        public void Two_devices_talk_encrypted()
        {
            var prologue = Frames.Prologue(true);
            var studio = Identity.Open(Path.Combine(dir, "studio"));
            var device = Identity.Open(Path.Combine(dir, "device"));
            var (a, b) = (new Handshake(true, prologue, device.Secret), new Handshake(false, prologue, studio.Secret));
            b.Read(a.Write());
            a.Read(b.Write());
            b.Read(a.Write());
            Assert.AreEqual(a.Hash, b.Hash);
            Assert.AreEqual(studio.Key, Bytes.Hex(a.Remote));

            var stream = new MemoryStream();
            var (sender, receiver) = (new Frames(stream), new Frames(stream));
            sender.Secure(a.Split().Item1, a.Split().Item2);
            receiver.Secure(b.Split().Item1, b.Split().Item2);
            var secret = Bytes.Ascii("a room");
            sender.Write(secret);
            Assert.AreEqual(-1, BitConverter.ToString(stream.ToArray()).IndexOf(BitConverter.ToString(secret), StringComparison.Ordinal));
            stream.Position = 0;
            Assert.AreEqual(secret, receiver.Read());
        }

        [Test]
        public void The_border_keeps_turns_and_front_sides()
        {
            var half = Math.Sqrt(0.5);
            var turn = new Rotation(0, half, 0, half);
            // A quarter turn around Y takes X to negative Z in a right-handed room.
            var turned = (turn.ToUnity() * new Vec3(1, 0, 0).ToUnity()).ToVistara();
            Assert.AreEqual(0, turned.X, 1e-6);
            Assert.AreEqual(-1, turned.Z, 1e-6);
            Assert.AreEqual(turn, turn.ToUnity().ToVistara().Rounded());

            // Counter-clockwise from above, so it looks up on both sides of the border.
            var floor = new Mesh(new float[] { 0, 0, 0, 0, 0, 1, 1, 0, 0 }, new[] { 0, 1, 2 }, new float[] { 0, 0, 0, 1, 1, 0 }).ToUnity();
            Assert.AreEqual(1, floor.normals[0].y, 1e-6);
            Assert.AreEqual(new Vector2(0, 1), floor.uv[0]);
        }

        /// Floor, walls and ceiling of the room with a block on the floor, in squares of 10 cm.
        static Mesh RoomWithBlock()
        {
            var points = new List<float>();
            var triangles = new List<int>();
            var classes = new List<byte>();

            // The front is where right x up points to.
            void Side(Vector3 corner, Vector3 right, Vector3 up, byte kind, Func<Vector3, bool>? skip = null)
            {
                var (n, m) = (Mathf.RoundToInt(right.magnitude * 10), Mathf.RoundToInt(up.magnitude * 10));
                for (var i = 0; i < n; i++)
                    for (var j = 0; j < m; j++)
                    {
                        if (skip != null && skip(corner + right * ((i + 0.5f) / n) + up * ((j + 0.5f) / m)))
                            continue;
                        var first = points.Count / 3;
                        foreach (var (x, y) in new[] { (i, j), (i + 1, j), (i + 1, j + 1), (i, j + 1) })
                        {
                            var p = corner + right * ((float)x / n) + up * ((float)y / m);
                            points.AddRange(new[] { p.x, p.y, p.z });
                        }
                        triangles.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
                        classes.AddRange(new[] { kind, kind });
                    }
            }

            var (x4, y25, z3) = (new Vector3(4, 0, 0), new Vector3(0, 2.5f, 0), new Vector3(0, 0, 3));
            Side(Vector3.zero, z3, x4, 2, p => p.x > 1.5f && p.x < 2.5f && p.z > 1.1f && p.z < 1.9f);
            Side(y25, x4, z3, 3);
            Side(Vector3.zero, x4, y25, 1);
            Side(z3, -z3, y25, 1);
            Side(x4 + z3, -x4, y25, 1);
            Side(x4, z3, y25, 1);

            var (low, w, h, d) = (new Vector3(1.5f, 0, 1.1f), new Vector3(1, 0, 0), new Vector3(0, 0.8f, 0), new Vector3(0, 0, 0.8f));
            Side(low + h, d, w, 4);
            Side(low + d, w, h, 4);
            Side(low + w, -w, h, 4);
            Side(low + w + d, -d, h, 4);
            Side(low, d, h, 4);
            return new Mesh(points.ToArray(), triangles.ToArray(), null, classes.ToArray());
        }
    }

    static class RotationExtensions
    {
        /// Without the error of going through float.
        public static Rotation Rounded(this Rotation r)
        {
            static double Near(double v) => Math.Abs(v - Math.Sqrt(0.5)) < 1e-6 ? Math.Sqrt(0.5) : Math.Round(v, 6) + 0.0;
            return new Rotation(Near(r.X), Near(r.Y), Near(r.Z), Near(r.W));
        }
    }
}
