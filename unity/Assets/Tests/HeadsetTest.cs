using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Vistara.Core;
using Vistara.Core.Sync;
using Vistara.Headset;
using Object = UnityEngine.Object;

namespace Vistara.App.Tests
{
    public sealed class HeadsetTest
    {
        /// The way of every change made in VR, with a real connection and pretended controllers.
        [UnityTest]
        public IEnumerator What_a_hand_moves_arrives_in_the_Studio()
        {
            var dir = Path.Combine(Application.temporaryCachePath, Part.NewId());
            var corners = new[] { new Vec2(0, 0), new Vec2(5, 0), new Vec2(5, 5), new Vec2(0, 5) };
            var folder = ProjectFolder.Create(Path.Combine(dir, "project"), new Project
            {
                Name = "Invented",
                Rooms = new[] { new Room { Id = "room", Height = 2.5, Floor = corners, Walls = corners.Select((c, i) => new Wall { Start = c, End = corners[(i + 1) % 4] }).ToArray() } },
                Furniture = new[] { new Furniture { Id = "table", Category = "table", Position = new Vec3(1, 0.4, 1), Size = new Vec3(1, 0.8, 0.8), OriginalSize = new Vec3(1, 0.8, 0.8) } },
            });
            using var studio = new StudioServer(folder, Identity.Open(Path.Combine(dir, "studio")), 0, false);
            studio.OpenPairing();
            (HeadsetApp.Home, HeadsetApp.Address) = (Path.Combine(dir, "headset"), $"127.0.0.1:{studio.Port}");
            var now = Controls.Pretended = new Controls { HasHead = true, HeadPosition = new Vector3(0, 1.7f, 0) };
            now.Right = new Hand { IsTracked = true, Rotation = Quaternion.identity };
            try
            {
                yield return SceneManager.LoadSceneAsync("Headset");
                var app = Object.FindAnyObjectByType<HeadsetApp>();
                Transform room = app.Body.transform;
                void Aim(Vector3 from, Vector3 at) => (now.Right.Position, now.Right.Rotation) = (room.InverseTransformPoint(from), Quaternion.Inverse(room.rotation) * Quaternion.LookRotation(at - from));

                yield return Until(() => app.Pairing != null && studio.Pairing != null && app.Screen.Root.Q("studio.connect.yes") != null, "the code");
                Assert.AreEqual(studio.Pairing!.Code, app.Pairing!.Code);
                studio.Pairing.Answer(true);
                yield return null;
                var button = app.Screen.Root.Q("studio.connect.yes").worldBound.center;
                var all = app.Screen.Root.worldBound.size;
                Aim(app.Body.Eye.transform.position, app.Screen.transform.TransformPoint(button.x / all.x - 0.5f, 0.5f - button.y / all.y, 0));
                yield return null;
                now.Right.Trigger = 1;
                yield return null;
                yield return null;
                now.Right.Trigger = 0;
                yield return Until(() => app.IsOpen, "the project");
                yield return new WaitForFixedUpdate();

                var hand = new Vector3(-1, 1.5f, 2.6f);
                Aim(hand, new Vector3(-1, 0.8f, 1));
                yield return null;
                now.Right.Grip = 1;
                yield return null;
                yield return null;
                Aim(hand, new Vector3(-2.5f, 0.8f, 1.2f));
                // A piece counts as moving as soon as it is held, so the hand could let go before it was there.
                yield return null;
                yield return Until(() => studio.Shared.Moving.Count == 1, "the movement");
                Assert.AreEqual(1, studio.Shared.Project.Furniture.Single().Position.X);
                now.Right.Grip = 0;
                yield return Until(() => studio.Shared.Project.Furniture.Single().Position.X > 1, "the change");
                var place = studio.Shared.Project.Furniture.Single().Position;
                Assert.AreEqual(2.5, place.X, 0.01);
                Assert.AreEqual(0.4, place.Y, 1e-6);
                Assert.AreEqual(1.2, place.Z, 0.01);

                now.Right.Upper = true;
                yield return Until(() => studio.Shared.Project.Furniture.Single().Position.Equals(new Vec3(1, 0.4, 1)), "the way back");

                // A storey that appears above the user does not lift them, but they can go there.
                studio.Shared.Edit(Edit.Of(Change.Add(studio.Shared.Project.Rooms[0] with { Id = "above", Level = 2.8 })));
                app.Select(null);
                yield return Until(() => app.Screen.Root.Q("storey1") != null, "the storey");
                Assert.AreEqual(0, app.Body.Standing.y, 1e-4);
                app.Storey = 1;
                yield return null;
                yield return null;
                Assert.AreEqual((2.8f, "above"), (Mathf.Round(app.Body.Standing.y * 1000) / 1000, app.Body.Room!.Id));

                // Up the stairs with the stick, and never through the side of them.
                var size = Stairs.Usual(StairsShape.Straight, 2.8);
                studio.Shared.Edit(Edit.Of(Change.Add(new Furniture { Id = "stairs", Category = "stairs", Stairs = StairsShape.Straight, Position = new Vec3(4, 1.4, 2.1), Size = size, OriginalSize = size })));
                yield return Until(() => app.Project.Furniture.Count == 2, "the stairs");
                yield return new WaitForFixedUpdate();
                app.Storey = 0;
                app.Body.StandAt(new Vector3(-4, 0, 4.6f));
                app.Body.transform.RotateAround(app.Body.Eye.transform.position, Vector3.up, 180 - app.Body.Eye.transform.eulerAngles.y);
                now.Left = new Hand { IsTracked = true, Rotation = Quaternion.identity, Stick = new Vector2(0, 1) };
                yield return Until(() => app.Body.Standing.y > 2.79f, "the way up");
                now.Left.Stick = Vector2.zero;
                yield return null;
                Assert.AreEqual("above", app.Body.Room!.Id);
            }
            finally
            {
                foreach (var app in Object.FindObjectsByType<HeadsetApp>())
                    Object.DestroyImmediate(app.gameObject);
                Controls.Pretended = null;
                (HeadsetApp.Home, HeadsetApp.Address) = (null, null);
            }
            studio.Dispose();
            Directory.Delete(dir, true);
        }

        static IEnumerator Until(Func<bool> done, string what)
        {
            for (var end = Time.realtimeSinceStartup + 15; !done(); )
            {
                if (Time.realtimeSinceStartup > end)
                    Assert.Fail("Waited too long for " + what);
                yield return null;
            }
        }
    }
}
