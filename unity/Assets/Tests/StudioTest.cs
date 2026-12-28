using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Vistara.Core;
using Vistara.Studio;

namespace Vistara.App.Tests
{
    public sealed class StudioTest
    {
        /// Nothing the user did may be missing after the Studio was closed, and undo still finds the way back before that.
        [UnityTest]
        public IEnumerator What_was_changed_is_there_after_opening_again()
        {
            StudioApp.IsPrivate = true;
            var dir = Path.Combine(Application.temporaryCachePath, Part.NewId());
            ProjectFolder.Create(dir, new Project
            {
                Name = "Invented",
                Furniture = new[] { new Furniture { Id = "table", Category = "table", Position = new Vec3(1, 0.4, 1), Size = new Vec3(1, 0.8, 0.8), OriginalSize = new Vec3(1, 0.8, 0.8) } },
            });
            yield return SceneManager.LoadSceneAsync("Studio");
            var studio = Object.FindAnyObjectByType<StudioApp>();
            Assert.IsTrue(studio.Open(dir));
            yield return null;

            studio.Select(new Selection("table"));
            studio.Preview(studio.Piece("table", f => f with { Position = new Vec3(2, 0.4, 1) }));
            studio.Preview(studio.Piece("table", f => f with { Position = new Vec3(3, 0.4, 1) }));
            yield return null;
            Assert.AreEqual(-3, studio.SelectedObject!.transform.position.x, 1e-4);
            studio.Commit();
            studio.Do(studio.Piece("table", f => f.Resize(new Vec3(2, 1, 1))));
            studio.Duplicate();
            studio.Undo();
            studio.Close();

            var table = new ProjectFolder(dir).Load().Furniture.Single();
            Assert.AreEqual(new Vec3(3, 0.5, 1), table.Position);
            Assert.AreEqual(new Vec3(2, 1, 1), table.Size);
            Assert.IsTrue(studio.Open(dir));
            studio.Undo();
            Assert.AreEqual(3, studio.Server!.Shared.Project.Furniture.Single().Position.X);
            studio.Close();
            Directory.Delete(dir, true);
        }
    }
}
