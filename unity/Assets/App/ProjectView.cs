using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GLTFast;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Vistara.Core;
using Light = Vistara.Core.Light;
using Material = Vistara.Core.Material;
using Object = UnityEngine.Object;

namespace Vistara.App
{
    /// What an object in the view stands for.
    public sealed class PartRef : MonoBehaviour
    {
        public string Id = "";
        /// Set for a surface of a room.
        public bool IsSurface;
        public PaintArea Area;
        public int Wall;
    }

    /// Draws a project. Parts never change in place, so only what is another object than last time is built again.
    public sealed class ProjectView : MonoBehaviour
    {
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor"), BaseMap = Shader.PropertyToID("_BaseMap");
        static readonly int Smoothness = Shader.PropertyToID("_Smoothness"), Metallic = Shader.PropertyToID("_Metallic");

        sealed class Shown
        {
            public Part Part = null!;
            public GameObject Object = null!;
            /// What stairs cut out of this room.
            public Openings Holes = Openings.None;
        }

        sealed class Openings
        {
            public static readonly Openings None = new Openings { Floor = Array.Empty<Stairs.Hole>(), Ceiling = Array.Empty<Stairs.Hole>() };
            public IReadOnlyList<Stairs.Hole> Floor = null!, Ceiling = null!;

            public static Openings Of(Project project, Room room) => new Openings { Floor = Stairs.Holes(project, room, false), Ceiling = Stairs.Holes(project, room, true) };

            public bool IsLike(Openings other) => Numbers.SequenceEqual(other.Numbers);
            IEnumerable<double> Numbers => new[] { Floor, Ceiling }.SelectMany(holes => holes.SelectMany(h => h.Outline.SelectMany(c => new[] { c.X, c.Y }).Append(h.Low)).Append(holes.Count));
        }

        /// Rays meet what is on this layer, but nobody walks against it: the steps of stairs and open doors.
        public const int Passable = 1;
        /// Furniture. Feet get through it when they have to.
        public const int Movable = 4;

        AppAssets assets = null!;
        ProjectFolder? folder;
        Project? project;
        readonly Dictionary<string, Shown> shown = new Dictionary<string, Shown>();
        readonly Dictionary<string, (Material Part, UnityEngine.Material Material)> materials = new Dictionary<string, (Material, UnityEngine.Material)>();
        readonly Dictionary<string, Task<GltfImport?>> models = new Dictionary<string, Task<GltfImport?>>();
        readonly Dictionary<string, Texture2D?> textures = new Dictionary<string, Texture2D?>();
        /// Files another device is still sending, and what to do when they are there.
        readonly List<(string File, Action Then)> awaited = new List<(string, Action)>();
        /// Patterns that were needed so far. They are the same in every project.
        readonly Dictionary<(Pattern, bool), Task<Texture2D>> patterns = new Dictionary<(Pattern, bool), Task<Texture2D>>();
        float lookAgain;
        /// What the outside is drawn with. The light of the day of the photos is in its colours, so it only gets darker with the evening.
        readonly List<UnityEngine.Material> outdoors = new List<UnityEngine.Material>();
        Color dusk = Color.white;
        UnityEngine.Material plain = null!, wood = null!;
        UnityEngine.Light sun = null!;

        /// Models and patterns that are still being read or drawn.
        public int Loading { get; private set; }

        (int Done, int All) pieces;
        float since;
        /// Pieces whose model is there, of all that get one. None once all are there, or if it is a matter of a moment.
        public (int Done, int All) Pieces => pieces.All > 0 && Time.unscaledTime > since + 1 ? pieces : (0, 0);
        /// Stops what is still being read for this project.
        CancellationTokenSource open = new CancellationTokenSource();

        public static ProjectView Create(AppAssets assets)
        {
            var view = new GameObject("Project").AddComponent<ProjectView>();
            view.assets = assets;
            view.plain = view.Lit("#c9c5be");
            view.wood = view.Lit("#8d7257");
            view.sun = new GameObject("Sun").AddComponent<UnityEngine.Light>();
            view.sun.transform.SetParent(view.transform);
            view.sun.type = LightType.Directional;
            view.sun.shadows = LightShadows.Soft;
            Physics.IgnoreLayerCollision(LayerMask.NameToLayer("Ignore Raycast"), Passable);
            return view;
        }

        void OnDestroy() => open.Cancel();

        public void Clear()
        {
            open.Cancel();
            open = new CancellationTokenSource();
            pieces = (0, 0);
            HideReal();
            foreach (var part in shown.Values)
                Discard(part.Object);
            shown.Clear();
            foreach (var (_, material) in materials.Values)
                Destroy(material);
            materials.Clear();
            foreach (var model in models.Values.Where(m => m.Status == TaskStatus.RanToCompletion))
                model.Result?.Dispose();
            models.Clear();
            foreach (var texture in textures.Values.Where(t => t != null))
                Destroy(texture);
            textures.Clear();
            foreach (var material in outdoors)
                Destroy(material);
            outdoors.Clear();
            awaited.Clear();
            (project, folder) = (null, null);
        }

        public void Show(Project next, ProjectFolder from)
        {
            if (folder != null && folder.Path != from.Path)
                Clear();
            folder = from;
            if (ReferenceEquals(project, next))
                return;
            var materialsChanged = project == null || !ReferenceEquals(project.Materials, next.Materials);
            if (materialsChanged)
                ShowMaterials(next.Materials);

            var parts = next.Rooms.Cast<Part>().Concat(next.Furniture).Concat(next.Lights).ToArray();
            var ids = new HashSet<string>(parts.Select(p => p.Id));
            foreach (var id in shown.Keys.Where(id => !ids.Contains(id)).ToArray())
            {
                Discard(shown[id].Object);
                shown.Remove(id);
            }
            var levels = new LightLevels(next);
            var lamps = new HashSet<string?>(next.Lights.Select(l => l.Furniture));
            var hasStairs = next.Furniture.Any(f => f.Stairs != null);
            foreach (var part in parts)
            {
                shown.TryGetValue(part.Id, out var old);
                var holes = hasStairs && part is Room at ? Openings.Of(next, at) : Openings.None;
                if (old != null && ReferenceEquals(old.Part, part) && !(part is Light) && holes.IsLike(old.Holes))
                    continue;
                var now = part switch
                {
                    Room room => Build(room, old, holes),
                    Furniture furniture => Build(furniture, old, lamps.Contains(furniture.Id)),
                    Light light => Build(light, old, levels),
                    _ => throw new InvalidOperationException(),
                };
                shown[part.Id] = new Shown { Part = part, Object = now, Holes = holes };
            }
            Illuminate(levels, next.Daylight);
            project = next;
            if (ShowsReal)
                Veil(true);
        }

        void Update()
        {
            if (awaited.Count == 0 || Time.unscaledTime < lookAgain)
                return;
            lookAgain = Time.unscaledTime + 0.5f;
            foreach (var there in awaited.Where(a => File.Exists(a.File)).ToArray())
            {
                awaited.Remove(there);
                there.Then();
            }
        }

        // The scan as it really looks

        GameObject? real;
        readonly List<GltfImport> realModels = new List<GltfImport>();

        /// Shows these models instead of the rooms and of what was scanned. They only cannot be seen any more: feet still find the floor.
        /// Scale and lift are what has happened to the home since the scan. False if nothing can be shown.
        public async Task<bool> ShowReal(IReadOnlyList<(string File, float Scale, float Lift)> models)
        {
            HideReal();
            var (root, stop) = (new GameObject("Real"), open.Token);
            real = root;
            root.transform.SetParent(transform, false);
            root.SetActive(false);
            Loading++;
            try
            {
                foreach (var (file, scale, lift) in models)
                {
                    var gltf = await Read(file, stop);
                    if (gltf == null)
                        continue;
                    if (root == null || real != root)
                    {
                        gltf.Dispose();
                        return false;
                    }
                    realModels.Add(gltf);
                    var holder = new GameObject("Part");
                    holder.transform.SetParent(root.transform, false);
                    (holder.transform.localPosition, holder.transform.localScale) = (Vector3.up * lift, Vector3.one * scale);
                    await Place(gltf, holder.transform);
                    if (root == null || real != root)
                        return false;
                    foreach (var renderer in holder.GetComponentsInChildren<MeshRenderer>())
                    {
                        // The light of that day is in the photos.
                        var material = new UnityEngine.Material(assets.line);
                        material.SetTexture(BaseMap, renderer.sharedMaterial.GetTexture(BaseMap));
                        material.SetColor(BaseColor, Color.white);
                        (renderer.sharedMaterial, renderer.shadowCastingMode) = (material, ShadowCastingMode.Off);
                    }
                }
                if (realModels.Count == 0)
                {
                    HideReal();
                    return false;
                }
                root.SetActive(true);
                Veil(true);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            finally
            {
                Loading--;
            }
        }

        public void HideReal()
        {
            if (real == null)
                return;
            foreach (var renderer in real.GetComponentsInChildren<MeshRenderer>(true))
                Destroy(renderer.sharedMaterial);
            Discard(real);
            real = null;
            foreach (var model in realModels)
                model.Dispose();
            realModels.Clear();
            Veil(false);
        }

        void Veil(bool isOn)
        {
            foreach (var part in shown.Values)
                if (part.Part is Room || part.Part is Light || part.Part is Furniture { Source: FurnitureSource.Scanned })
                    foreach (var renderer in part.Object.GetComponentsInChildren<Renderer>(true))
                        renderer.forceRenderingOff = isOn;
        }

        /// The rooms as they can be changed, while a picture is drawn for somebody else.
        public void PauseReal(bool isPaused)
        {
            if (real == null || realModels.Count == 0)
                return;
            real.SetActive(!isPaused);
            Veil(!isPaused);
        }

        bool ShowsReal => real != null && real.activeSelf;

        /// Only parts for which this is true can be seen, touched and lit.
        public void Reveal(Func<Part, bool> isSeen)
        {
            foreach (var part in shown.Values)
                part.Object.SetActive(isSeen(part.Part));
        }

        public GameObject? Find(string id) => shown.TryGetValue(id, out var part) ? part.Object : null;

        /// The surface of a room, to highlight it.
        public GameObject? Find(string room, PaintArea area, int wall) =>
            Find(room)?.GetComponentsInChildren<PartRef>().FirstOrDefault(p => p.IsSurface && p.Area == area && (area != PaintArea.Wall || p.Wall == wall))?.gameObject;

        // Rooms

        GameObject Build(Room room, Shown? old, Openings holes)
        {
            if (old != null)
                Discard(old.Object);
            var root = new GameObject("Room");
            root.transform.SetParent(transform);
            Extra(Surface(root, room, PaintArea.Floor, 0, RoomMesh.Floor(room, holes.Floor), room.FloorMaterial), "Well", RoomMesh.Well(room, holes.Floor), plain);
            Extra(Surface(root, room, PaintArea.Ceiling, 0, RoomMesh.Ceiling(room, holes.Ceiling), room.CeilingMaterial), "Shade", RoomMesh.Lid(room, holes.Ceiling), plain);
            for (var i = 0; i < room.Walls.Count; i++)
            {
                var wall = Surface(root, room, PaintArea.Wall, i, RoomMesh.Wall(room, room.Walls[i]), room.Walls[i].Material);
                Extra(wall, "Windows", RoomMesh.Glass(room, room.Walls[i]), assets.glass);
                Extra(wall, "Doors", RoomMesh.Doors(room, room.Walls[i]), wood);
                Extra(wall, "Shade", RoomMesh.Shade(room, room.Walls[i]), plain);
            }
            return root;
        }

        GameObject Surface(GameObject root, Room room, PaintArea area, int wall, UnityEngine.Mesh mesh, string? material)
        {
            var surface = Drawn(root, area.ToString(), mesh, MaterialOf(material));
            // The back is not drawn, but it keeps the sun out.
            surface.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.TwoSided;
            surface.AddComponent<MeshCollider>().sharedMesh = mesh;
            var part = surface.AddComponent<PartRef>();
            (part.Id, part.IsSurface, part.Area, part.Wall) = (room.Id, true, area, wall);
            return surface;
        }

        static void Extra(GameObject surface, string name, UnityEngine.Mesh? mesh, UnityEngine.Material material)
        {
            if (mesh == null)
                return;
            var extra = Drawn(surface, name, mesh, material);
            extra.GetComponent<MeshRenderer>().shadowCastingMode = name switch { "Windows" => ShadowCastingMode.Off, "Shade" => ShadowCastingMode.ShadowsOnly, _ => ShadowCastingMode.On };
            if (name == "Doors")
                Touchable(extra);
        }

        static void Touchable(GameObject drawn)
        {
            drawn.layer = Passable;
            drawn.AddComponent<MeshCollider>().sharedMesh = drawn.GetComponent<MeshFilter>().sharedMesh;
        }

        static GameObject Drawn(GameObject parent, string name, UnityEngine.Mesh mesh, UnityEngine.Material material)
        {
            var drawn = new GameObject(name);
            drawn.transform.SetParent(parent.transform, false);
            drawn.AddComponent<MeshFilter>().sharedMesh = mesh;
            drawn.AddComponent<MeshRenderer>().sharedMaterial = material;
            return drawn;
        }

        // Furniture

        GameObject Build(Furniture furniture, Shown? old, bool isLamp)
        {
            var before = old?.Part as Furniture;
            var root = old?.Object;
            if (furniture.Stairs is { } shape)
                return BuildStairs(furniture, shape, before != null && before.Stairs == shape && before.Size.Equals(furniture.Size) ? root : null, root);
            if (root == null || before!.Model != furniture.Model || before.Stairs != null)
            {
                if (root != null)
                    Discard(root);
                root = new GameObject("Furniture") { layer = Movable };
                root.transform.SetParent(transform);
                root.AddComponent<PartRef>().Id = furniture.Id;
                root.AddComponent<BoxCollider>();
                // A box until the model is there, and for good if there is none.
                var stand = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Destroy(stand.GetComponent<Collider>());
                stand.name = "Model";
                stand.transform.SetParent(root.transform, false);
                stand.GetComponent<MeshRenderer>().sharedMaterial = plain;
                // The whole home would be in this box.
                stand.GetComponent<MeshRenderer>().enabled = furniture.Source != FurnitureSource.Outside;
                if (furniture.Model != null)
                    _ = Load(root, furniture.Model, furniture.Source == FurnitureSource.Outside);
            }
            root.transform.SetPositionAndRotation(furniture.Position.ToUnity(), furniture.Rotation.ToUnity());
            var box = root.GetComponent<BoxCollider>();
            box.size = furniture.Size.SizeToUnity();
            // All rooms are in this box, and nobody could touch what is in them.
            var isOutside = furniture.Source == FurnitureSource.Outside;
            box.enabled = !isOutside;
            Fit(root, furniture.Size.SizeToUnity());
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>())
                // The light of a lamp is inside of it. The outside has its shadows in its colours, and must not keep the sun from the windows.
                renderer.shadowCastingMode = isLamp || isOutside ? ShadowCastingMode.Off : ShadowCastingMode.On;
            return root;
        }

        GameObject BuildStairs(Furniture stairs, StairsShape shape, GameObject? same, GameObject? old)
        {
            var root = same;
            if (root == null)
            {
                if (old != null)
                    Discard(old);
                root = new GameObject("Stairs");
                root.transform.SetParent(transform);
                root.AddComponent<PartRef>().Id = stairs.Id;
                var (boards, body) = RoomMesh.Steps(shape, stairs.Size);
                Touchable(Drawn(root, "Boards", boards, wood));
                Touchable(Drawn(root, "Body", body, plain));
                // Otherwise the sun shines through the seams between the steps.
                foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>())
                    renderer.shadowCastingMode = ShadowCastingMode.TwoSided;
            }
            root.transform.SetPositionAndRotation(stairs.Position.ToUnity(), stairs.Rotation.ToUnity());
            return root;
        }

        async Task Load(GameObject root, string model, bool isOutside)
        {
            // The box stays until then.
            if (!File.Exists(folder!.Asset(model)))
            {
                awaited.Add((folder.Asset(model), () =>
                {
                    if (root != null)
                        _ = Load(root, model, isOutside);
                }));
                return;
            }
            var stop = open.Token;
            Loading++;
            if (pieces.All++ == 0)
                since = Time.unscaledTime;
            try
            {
                if (!models.TryGetValue(model, out var task))
                    models[model] = task = Read(folder.Asset(model), stop);
                var gltf = await task;
                if (gltf == null || root == null)
                    return;
                var holder = new GameObject("Model");
                holder.transform.SetParent(root.transform, false);
                await Place(gltf, holder.transform);
                if (root == null)
                    return;
                var box = root.transform.Find("Model").gameObject;
                box.transform.SetParent(null);
                Discard(box);
                var shadows = box.GetComponent<MeshRenderer>().shadowCastingMode;
                foreach (var renderer in holder.GetComponentsInChildren<MeshRenderer>())
                {
                    renderer.shadowCastingMode = shadows;
                    if (isOutside)
                        renderer.sharedMaterial = Outdoors(renderer.sharedMaterial);
                }
                Fit(root, root.GetComponent<BoxCollider>().size);
                if (ShowsReal)
                    Veil(true);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Loading--;
                if (!stop.IsCancellationRequested && ++pieces.Done == pieces.All)
                {
                    pieces = (0, 0);
                    Spare.Clear();
                }
            }
        }

        UnityEngine.Material Outdoors(UnityEngine.Material from)
        {
            var material = new UnityEngine.Material(assets.line);
            material.SetTexture(BaseMap, from.GetTexture(BaseMap));
            material.SetColor(BaseColor, dusk);
            outdoors.Add(material);
            return material;
        }

        /// One after the other: all at once would stop the picture for as long as all of them take.
        readonly SemaphoreSlim reader = new SemaphoreSlim(1);

        async Task<GltfImport?> Read(string file, CancellationToken stop)
        {
            var cache = folder!.Cache;
            await reader.WaitAsync(stop);
            try
            {
                using var bytes = await Aside.Run(() => Bytes(file), stop);
                var model = await Read((gltf, settings) => gltf.Load(bytes.AsReadOnly(), null, settings), LightModels.IsOn ? new LightModels.Pictures(cache, stop) : null);
                await Task.Yield();
                if (stop.IsCancellationRequested)
                {
                    model?.Dispose();
                    return null;
                }
                if (LightModels.IsOn && model != null)
                    _ = LightModels.AddLevels(model, file, cache, stop);
                return model;
            }
            finally
            {
                reader.Release();
            }
        }

        /// Not in the memory of C#, which would stop the picture to make room for it.
        static NativeArray<byte> Bytes(string file)
        {
            using var stream = File.OpenRead(file);
            var bytes = new NativeArray<byte>((int)stream.Length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            for (var at = 0; at < bytes.Length;)
            {
                var read = stream.Read(bytes.AsSpan()[at..]);
                if (read == 0)
                {
                    bytes.Dispose();
                    throw new EndOfStreamException();
                }
                at += read;
            }
            return bytes;
        }

        /// Without pictures of its own it shows them as they are in the file.
        async Task<GltfImport?> Read(Func<GltfImport, ImportSettings, Task<bool>> load, LightModels.Pictures? pictures = null)
        {
            var gltf = new GltfImport(new NoDownloads(), materialGenerator: new ModelMaterials(assets));
            pictures?.Inject(gltf);
            try
            {
                if (await load(gltf, new ImportSettings { GenerateMipMaps = true, AnisotropicFilterLevel = 4 }))
                    return gltf;
            }
            catch (Exception e)
            {
                // A damaged file can fail in any way.
                Debug.LogWarning(e);
            }
            gltf.Dispose();
            return null;
        }

        /// Only what can be seen: a file can also bring cameras and lights.
        static Task<bool> Place(GltfImport model, Transform parent) =>
            model.InstantiateMainSceneAsync(new GameObjectInstantiator(model, parent, settings: new InstantiationSettings { Mask = ComponentType.Mesh }));

        /// Reads a model that is not in the project yet and has it stored if there is something to see in it.
        /// Gives the size in the unit of the file, or null.
        public async Task<(string Asset, Vector3 Size)?> Keep(byte[] bytes, Func<string> store)
        {
            var into = folder;
            var model = await Read((gltf, settings) => gltf.Load(bytes, null, settings));
            if (model == null)
                return null;
            var holder = new GameObject("New");
            holder.SetActive(false);
            var placed = new GameObject("Model");
            placed.transform.SetParent(holder.transform, false);
            Bounds? bounds;
            try
            {
                bounds = await Place(model, placed.transform) ? Measure(holder) : null;
            }
            finally
            {
                Destroy(holder);
            }
            var asset = bounds == null ? null : await Task.Run(store);
            if (asset == null || into != folder || models.ContainsKey(asset))
                model.Dispose();
            else
                models[asset] = Task.FromResult<GltfImport?>(model);
            return asset == null ? null : (asset, bounds!.Value.size);
        }

        /// Scales the model so that its bounding box has the size of the piece.
        static void Fit(GameObject root, Vector3 size)
        {
            var model = root.transform.Find("Model");
            (model.localPosition, model.localScale) = (Vector3.zero, Vector3.one);
            if (!(Measure(root) is { } bounds))
                return;
            static float Ratio(float wanted, float real) => real > 1e-4f ? wanted / real : 1;
            model.localScale = new Vector3(Ratio(size.x, bounds.size.x), Ratio(size.y, bounds.size.y), Ratio(size.z, bounds.size.z));
            model.localPosition = -Vector3.Scale(bounds.center, model.localScale);
        }

        static Bounds? Measure(GameObject root)
        {
            var bounds = new Bounds();
            var any = false;
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                var place = root.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                var b = filter.sharedMesh.bounds;
                for (var i = 0; i < 8; i++)
                {
                    var corner = place.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)));
                    if (any)
                        bounds.Encapsulate(corner);
                    else
                        (bounds, any) = (new Bounds(corner, Vector3.zero), true);
                }
            }
            return any ? bounds : (Bounds?)null;
        }

        // Light

        GameObject Build(Light light, Shown? old, LightLevels levels)
        {
            var root = old?.Object;
            if (root == null)
            {
                root = new GameObject("Light");
                root.transform.SetParent(transform);
                root.AddComponent<UnityEngine.Light>();
            }
            var lamp = root.GetComponent<UnityEngine.Light>();
            var isPoint = light.Kind == LightKind.Point;
            lamp.type = isPoint ? LightType.Point : LightType.Spot;
            // Only light that is calculated in advance can come from an area. A wide spot is close to it.
            lamp.spotAngle = light.Kind == LightKind.Area ? 160 : (float)light.Angle;
            lamp.innerSpotAngle = lamp.spotAngle * 0.6f;
            lamp.range = 12;
            lamp.color = LightLevels.Tint(light.Kelvin);
            lamp.intensity = levels.Point(light.Lumen) * (isPoint ? 1 : 2 / (1 - Mathf.Cos(lamp.spotAngle * Mathf.Deg2Rad / 2)));
            lamp.shadows = LightShadows.Soft;
            lamp.enabled = light.On;
            root.transform.SetPositionAndRotation(light.Position.ToUnity(), light.Rotation.ToUnity() * Quaternion.LookRotation(Vector3.back));

            var sphere = root.transform.Find("Bulb");
            if (light.Furniture == null && sphere == null)
            {
                sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere).transform;
                sphere.name = "Bulb";
                sphere.SetParent(root.transform, false);
                sphere.localScale = Vector3.one * 0.14f;
                sphere.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
                sphere.gameObject.AddComponent<PartRef>().Id = light.Id;
            }
            else if (light.Furniture != null && sphere != null)
                Discard(sphere.gameObject);
            if (light.Furniture == null)
                sphere!.GetComponent<MeshRenderer>().sharedMaterial = light.On ? assets.bulb : plain;
            return root;
        }

        void Illuminate(LightLevels levels, Daylight day)
        {
            var direction = levels.Sun.Direction.ToUnity();
            sun.transform.rotation = Quaternion.LookRotation(-direction);
            sun.intensity = levels.SunIntensity;
            sun.enabled = sun.intensity > 0.001f;
            sun.color = LightLevels.Tint(levels.Sun.Kelvin);

            var sky = LightLevels.Tint(levels.Sun.SkyKelvin) * ((float)levels.Ambient * levels.Exposure);
            var lamps = LightLevels.Tint(2900) * ((float)levels.Reflected * levels.Exposure);
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = sky * 1.05f + lamps;
            RenderSettings.ambientEquatorColor = sky + lamps;
            RenderSettings.ambientGroundColor = sky * 0.65f + lamps;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.reflectionIntensity = 0;

            dusk = Color.Lerp(new Color(0.05f, 0.06f, 0.1f), Color.white, levels.Sky);
            foreach (var material in outdoors)
                material.SetColor(BaseColor, dusk);
        }

        // Materials

        void ShowMaterials(IReadOnlyList<Material> next)
        {
            foreach (var part in next)
            {
                if (materials.TryGetValue(part.Id, out var old) && ReferenceEquals(old.Part, part))
                    continue;
                var material = old.Material != null ? old.Material : new UnityEngine.Material(assets.surface);
                material.SetColor(BaseColor, Parse(part.Color));
                material.SetFloat(Smoothness, (1 - (float)part.Roughness) * 0.7f);
                material.SetFloat(Metallic, (float)part.Metallic);
                if (part.Pattern is { } pattern)
                    _ = Cover(material, part.Id, pattern, part.Turned);
                else
                    material.SetTexture(BaseMap, part.Texture == null ? null : TextureOf(part.Texture, material));
                var size = part.TextureSize ?? new Vec2(1, 1);
                if (part.Turned)
                    size = new Vec2(size.Y, size.X);
                material.SetTextureScale(BaseMap, new Vector2(1 / (float)size.X, 1 / (float)size.Y));
                materials[part.Id] = (part, material);
            }
            // Rooms that used a deleted material change in the same step, so nothing shows it any more.
            var ids = new HashSet<string>(next.Select(m => m.Id));
            foreach (var id in materials.Keys.Where(id => !ids.Contains(id)).ToArray())
            {
                Destroy(materials[id].Material);
                materials.Remove(id);
            }
        }

        /// Shows the pattern as soon as it is drawn, unless something else was chosen until then.
        async Task Cover(UnityEngine.Material user, string id, Pattern pattern, bool turned)
        {
            if (!patterns.TryGetValue((pattern, turned), out var task))
                patterns[(pattern, turned)] = task = Draw(pattern, turned, Application.isMobilePlatform ? 512 : 1024);
            Loading++;
            var texture = await task;
            Loading--;
            if (user != null && (!materials.TryGetValue(id, out var now) || (now.Part.Pattern == pattern && now.Part.Turned == turned)))
                user.SetTexture(BaseMap, texture);
        }

        public static async Task<Texture2D> Draw(Pattern pattern, bool turned, int size)
        {
            var (width, height, rgb) = await Task.Run(() => Patterns.Draw(pattern, turned, size));
            var texture = new Texture2D(width, height, TextureFormat.RGB24, true) { wrapMode = TextureWrapMode.Repeat, anisoLevel = 8 };
            texture.SetPixelData(rgb, 0);
            texture.Apply(true, true);
            return texture;
        }

        UnityEngine.Material MaterialOf(string? id) => id != null && materials.TryGetValue(id, out var m) ? m.Material : plain;

        Texture2D? TextureOf(string asset, UnityEngine.Material user)
        {
            if (textures.TryGetValue(asset, out var known))
                return known;
            var file = folder!.Asset(asset);
            if (!File.Exists(file))
            {
                awaited.Add((file, () =>
                {
                    if (user != null)
                        user.SetTexture(BaseMap, TextureOf(asset, user));
                }));
                return null;
            }
            var texture = new Texture2D(2, 2) { wrapMode = TextureWrapMode.Repeat, anisoLevel = 8 };
            return textures[asset] = texture.LoadImage(File.ReadAllBytes(file), true) ? texture : null;
        }

        UnityEngine.Material Lit(string color)
        {
            var material = new UnityEngine.Material(assets.surface);
            material.SetColor(BaseColor, Parse(color));
            return material;
        }

        public static Color Parse(string color) => ColorUtility.TryParseHtmlString(color, out var c) ? c : Color.magenta;

        /// The meshes of rooms belong to nobody else. Models and their meshes are shared.
        static void Discard(GameObject part)
        {
            foreach (var surface in part.GetComponentsInChildren<MeshCollider>())
                foreach (var filter in surface.GetComponentsInChildren<MeshFilter>())
                    Destroy(filter.sharedMesh);
            part.SetActive(false);
            Object.Destroy(part);
        }
    }
}
