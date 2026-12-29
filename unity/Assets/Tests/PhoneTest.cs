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
using Vistara.Phone;
using Object = UnityEngine.Object;

namespace Vistara.App.Tests
{
    public sealed class PhoneTest
    {
        /// What another app shares becomes furniture on both devices, and a file that cannot be read does not stop the one after it.
        [UnityTest]
        public IEnumerator What_is_shared_arrives_in_the_Studio()
        {
            var dir = Path.Combine(Application.temporaryCachePath, Part.NewId());
            var corners = new[] { new Vec2(0, 0), new Vec2(5, 0), new Vec2(5, 5), new Vec2(0, 5) };
            var folder = ProjectFolder.Create(Path.Combine(dir, "project"), new Project
            {
                Name = "Invented",
                Rooms = new[] { new Room { Id = "room", Height = 2.5, Floor = corners, Walls = corners.Select((c, i) => new Wall { Start = c, End = corners[(i + 1) % 4] }).ToArray() } },
            });
            using var studio = new StudioServer(folder, Identity.Open(Path.Combine(dir, "studio")), 0, false);
            studio.OpenPairing();
            var home = Path.Combine(dir, "phone");
            (Follower.Home, Follower.Address) = (home, $"127.0.0.1:{studio.Port}");
            try
            {
                yield return SceneManager.LoadSceneAsync("Phone");
                var app = Object.FindAnyObjectByType<PhoneApp>();
                yield return Until(() => app.Pairing != null && studio.Pairing != null, "the code");
                Assert.AreEqual(studio.Pairing!.Code, app.Pairing!.Code);
                studio.Pairing.Answer(true);
                app.Pairing.Answer(true);
                yield return Until(() => app.IsOpen, "the project");

                var lot = Directory.CreateDirectory(Path.Combine(home, "inbox", "1-share.part")).FullName;
                File.WriteAllBytes(Path.Combine(lot, "a broken.glb"), new byte[] { 1, 2, 3 });
                using (var model = File.Create(Path.Combine(lot, "b cupboard.glb")))
                    Glb.Write(model, new Core.Mesh(new[] { 0f, 0, 0, 1, 0, 0, 0, 2, 0.5f }, new[] { 0, 1, 2 }), null);
                yield return new WaitForSecondsRealtime(1);
                Assert.IsNull(app.Busy, "A lot that is still being written must be left alone.");
                Directory.Move(lot, Path.Combine(home, "inbox", "1-share"));
                yield return Until(() => studio.Shared.Project.Furniture.Count == 1, "the piece");
                var piece = studio.Shared.Project.Furniture.Single();
                Assert.AreEqual(("b cupboard", new Vec3(1, 2, 0.5)), (piece.Name, piece.Size));
                yield return Until(() => File.Exists(folder.Asset(piece.Model!)), "the model");
                Assert.IsTrue(app.Selected?.Id == piece.Id);

                using (var photo = File.Create(Path.Combine(Directory.CreateDirectory(Path.Combine(home, "inbox", "2-share")).FullName, "chair.png")))
                    photo.Write(new Texture2D(4, 4).EncodeToPNG());
                yield return Until(() => app.Panel.IsAsking, "the question for the size");
            }
            finally
            {
                foreach (var app in Object.FindObjectsByType<PhoneApp>())
                    Object.DestroyImmediate(app.gameObject);
                (Follower.Home, Follower.Address) = (null, null);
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
