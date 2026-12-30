using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Vistara.App;
using Vistara.Core;

namespace Vistara.Studio
{
    /// While the user adds a piece that the scan has missed, this shows in orange what the scan saw there.
    sealed class LeftOver
    {
        readonly StudioApp app;
        readonly GameObject shown;
        ProjectFolder? from;
        Project? of;
        CancellationTokenSource? working;

        public LeftOver(StudioApp app, AppAssets assets)
        {
            this.app = app;
            shown = new GameObject("Left over", typeof(MeshFilter));
            shown.transform.SetParent(app.Signs, false);
            var renderer = shown.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = Sign.Plain(assets, new Color(1, 0.55f, 0.1f));
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            shown.SetActive(false);
        }

        /// There is something to see.
        public bool IsThere { get; private set; }

        public void Update(ProjectFolder? folder, bool isOn)
        {
            if (folder != from)
                Forget(folder);
            shown.SetActive(isOn && IsThere);
            // Added furniture changes nothing about the scan, but another scale does.
            if (isOn && folder != null && working == null && (of == null || !ReferenceEquals(of.Rooms, app.Project.Rooms)))
                Work(folder, app.Project);
        }

        public void Forget(ProjectFolder? next = null)
        {
            working?.Cancel();
            (from, of, working, IsThere) = (next, null, null, false);
        }

        async void Work(ProjectFolder folder, Project project)
        {
            of = project;
            var mine = working = new CancellationTokenSource();
            try
            {
                var left = await Task.Run(() => Import.Surfaces(folder).Select(s => Import.Left(folder, s, project, mine.Token)).ToArray());
                if (mine != working || shown == null)
                    return;
                var filter = shown.GetComponent<MeshFilter>();
                if (filter.sharedMesh != null)
                    UnityEngine.Object.Destroy(filter.sharedMesh);
                var all = left.Where(m => m.Triangles.Length > 0).Select(m => new CombineInstance { mesh = m.ToUnity(), transform = Matrix4x4.identity }).ToArray();
                var mesh = new UnityEngine.Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                mesh.CombineMeshes(all);
                foreach (var part in all)
                    UnityEngine.Object.Destroy(part.mesh);
                (filter.sharedMesh, IsThere) = (mesh, all.Length > 0);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is NewerFormatException || e is OperationCanceledException)
            {
                // The piece can still be placed without it.
            }
            finally
            {
                if (mine == working)
                    working = null;
            }
        }
    }
}