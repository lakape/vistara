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

        /// Whoever made a model must not learn who opens it, and a file must not pull other files of the user into a project.
        [UnityTest]
        public IEnumerator A_model_brings_only_what_is_in_its_own_file()
        {
            StudioApp.IsPrivate = true;
            var dir = Path.Combine(Application.temporaryCachePath, Part.NewId());
            var folder = ProjectFolder.Create(dir, new Project { Name = "Invented" });
            var beside = Path.Combine(dir, "beside.png");
            File.WriteAllBytes(beside, new Texture2D(4, 4).EncodeToPNG());
            // 80 x 45 x 60 cm, written in centimetres.
            var model = Path.Combine(dir, "Small_table.glb");
            File.WriteAllBytes(model, Table(new System.Uri(beside).AbsoluteUri));
            yield return SceneManager.LoadSceneAsync("Studio");
            var studio = Object.FindAnyObjectByType<StudioApp>();
            Assert.IsTrue(studio.Open(dir));

            var adding = studio.Add(model);
            while (!adding.IsCompleted)
                yield return null;
            Assert.IsTrue(adding.Result);
            var piece = studio.SelectedFurniture!;
            Assert.AreEqual("Small table", piece.Name);
            Assert.AreEqual(new[] { 0.8, 0.45, 0.6 }, new[] { piece.Size.X, piece.Size.Y, piece.Size.Z }.Select(v => System.Math.Round(v, 4)));
            Assert.AreEqual(piece.Size, piece.OriginalSize);
            while (studio.IsLoading)
                yield return null;
            var look = studio.SelectedObject!.GetComponentInChildren<MeshRenderer>().sharedMaterial;
            Assert.IsTrue(look.mainTexture == null);
            Assert.IsTrue(File.Exists(folder.Asset(piece.Model!)));

            File.WriteAllText(model, "not a model");
            adding = studio.Add(model);
            while (!adding.IsCompleted)
                yield return null;
            Assert.IsFalse(adding.Result);
            studio.Close();
            Assert.AreEqual(piece, new ProjectFolder(dir).Load().Furniture.Single());
            Directory.Delete(dir, true);
        }

        /// It says nothing of a main scene, as it may, and its mesh is packed.
        [UnityTest]
        public IEnumerator A_packed_model_is_kept_unpacked()
        {
            StudioApp.IsPrivate = true;
            var dir = Path.Combine(Application.temporaryCachePath, Part.NewId());
            var folder = ProjectFolder.Create(dir, new Project { Name = "Invented" });
            yield return SceneManager.LoadSceneAsync("Studio");
            var studio = Object.FindAnyObjectByType<StudioApp>();
            Assert.IsTrue(studio.Open(dir));
            studio.Drop(new[] { Path.Combine(Application.dataPath, "../../fixtures/invented/models/chair-draco.glb") });
            while (studio.Busy != null)
                yield return null;
            var piece = studio.SelectedFurniture!;
            Assert.AreEqual(1.08, piece.Size.X, 0.01);
            Assert.AreEqual(0.93, piece.Size.Y, 0.01);
            Assert.IsFalse(new ModelFile(File.ReadAllBytes(folder.Asset(piece.Model!))).IsPacked);
            studio.Close();
            Directory.Delete(dir, true);
        }

        /// A box whose picture is another file.
        static byte[] Table(string picture)
        {
            var points = new System.Collections.Generic.List<byte>();
            var corners = Enumerable.Range(0, 8).Select(i => new[] { (i & 1) * 80f, (i >> 1 & 1) * 45f, (i >> 2 & 1) * 60f });
            foreach (var number in corners.SelectMany(c => c).Concat(new float[16]))
                points.AddRange(System.BitConverter.GetBytes(number));
            foreach (var corner in new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 })
                points.AddRange(System.BitConverter.GetBytes((ushort)corner));
            var json = @"{'asset':{'version':'2.0'},'scene':0,'scenes':[{'nodes':[0]}],'nodes':[{'mesh':0}],
                'meshes':[{'primitives':[{'attributes':{'POSITION':0,'TEXCOORD_0':1},'indices':2,'material':0}]}],
                'materials':[{'pbrMetallicRoughness':{'baseColorTexture':{'index':0}}}],'textures':[{'source':0}],'images':[{'uri':'PICTURE'}],
                'accessors':[{'bufferView':0,'componentType':5126,'count':8,'type':'VEC3','min':[0,0,0],'max':[80,45,60]},
                {'bufferView':1,'componentType':5126,'count':8,'type':'VEC2'},{'bufferView':2,'componentType':5123,'count':36,'type':'SCALAR'}],
                'bufferViews':[{'buffer':0,'byteLength':96},{'buffer':0,'byteOffset':96,'byteLength':64},{'buffer':0,'byteOffset':160,'byteLength':72}],
                'buffers':[{'byteLength':232}]}".Replace('\'', '"').Replace("PICTURE", picture);
            var text = System.Text.Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) / 4 * 4));
            using var file = new MemoryStream();
            using var write = new BinaryWriter(file);
            foreach (var number in new[] { 0x46546C67, 2, 28 + text.Length + points.Count, text.Length, 0x4E4F534A })
                write.Write(number);
            write.Write(text);
            write.Write(points.Count);
            write.Write(0x004E4942);
            write.Write(points.ToArray());
            return file.ToArray();
        }
    }
}
