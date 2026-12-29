using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Vistara.App;
using Vistara.Core;
using Vistara.Core.Agent;

namespace Vistara.Studio
{
    /// Lets an AI assistant on this computer work in the Studio. What it does goes the same way as what the user does.
    public sealed class AgentDoor : IAgentStudio, IDisposable
    {
        const int Width = 1400, Height = 1050;
        /// So long without a call, and the user is told again that somebody works here.
        const float Quiet = 120;

        readonly StudioApp app;
        readonly AppAssets assets;
        readonly AgentTools tools;
        readonly McpServer server;
        readonly SynchronizationContext main;
        readonly string key;
        PlanTable? table;
        Camera? eye;
        float last = float.MinValue;

        public AgentDoor(StudioApp app, AppAssets assets, SynchronizationContext main, string keys, int port)
        {
            this.main = main;
            (this.app, this.assets, tools, key) = (app, assets, new AgentTools(this), McpServer.KeyIn(keys));
            server = new McpServer(key, Run, port);
        }

        public string Address => server.Address;
        public string Key => key;
        public string ForClaude => $"claude mcp add --scope user --transport http vistara {Address} --header \"Authorization: Bearer {key}\"";
        public string ForOthers => new JObject { ["mcpServers"] = new JObject { ["vistara"] = new JObject { ["type"] = "http", ["url"] = Address, ["headers"] = new JObject { ["Authorization"] = "Bearer " + key } } } }.ToString();

        public void Dispose()
        {
            server.Dispose();
            table?.Hide();
            if (eye != null)
                UnityEngine.Object.Destroy(eye.gameObject);
        }

        /// From the thread of the server to where the Studio does its work.
        Task<Answer> Run(string name, JObject given)
        {
            var done = new TaskCompletionSource<Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
            main.Post(async _ =>
            {
                try
                {
                    if (Time.unscaledTime > last + Quiet)
                        app.Tell("assistant.works");
                    last = Time.unscaledTime;
                    done.SetResult(await tools.Run(name, given));
                }
                catch (Exception e)
                {
                    done.SetException(e);
                }
            }, null);
            return done.Task;
        }

        // What the tools need

        public Project? Open => app.Server?.Shared.Project;
        public bool Do(Edit edit) => app.Assist(s => s.Edit(edit));
        public bool Undo() => app.Assist(s => s.Undo());
        public bool Redo() => app.Assist(s => s.Redo());
        public IReadOnlyList<string> Projects => System.IO.Directory.Exists(StudioApp.Projects)
            ? System.IO.Directory.GetDirectories(StudioApp.Projects).Where(StudioApp.IsProject).Select(System.IO.Path.GetFileName).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray() : Array.Empty<string>();

        void NotBusy()
        {
            if (app.Busy != null)
                throw new FormatException("The Studio is busy: " + Texts.Get(app.Busy) + " Try again later.");
            app.Said = null;
        }

        void Check(bool worked)
        {
            if (!worked)
                throw new FormatException(app.Said is { } key ? Texts.Get(key) : "That did not work.");
        }

        public Task OpenProject(string name)
        {
            NotBusy();
            // Only names from the list, so no path leads anywhere else.
            var known = Projects.FirstOrDefault(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase)) ?? throw new FormatException($"There is no project {name}. Projects: {string.Join(", ", Projects)}");
            Check(app.Open(System.IO.Path.Combine(StudioApp.Projects, known)));
            return Task.CompletedTask;
        }

        public Task CreateProject(string name)
        {
            NotBusy();
            Check(app.Create(name));
            return Task.CompletedTask;
        }

        public async Task Import(string file, int page, bool asStorey, bool below)
        {
            NotBusy();
            var before = asStorey ? null : app.Path;
            if (!asStorey)
                app.Close();
            var worked = await app.FromPlan(file, page, below);
            // The page was asked for already.
            if (worked && app.Shown != null)
                worked = app.UseSheet();
            if (!worked && !string.IsNullOrEmpty(before) && !app.IsOpen)
            {
                var why = app.Said;
                app.Open(before!);
                app.Said = why;
            }
            Check(worked);
        }

        public Task<(string Asset, Vec3 Size)> KeepModel(byte[] glb) => app.KeepModel(glb);

        public Task<(string Asset, string Photo)> KeepPhoto(string file, Vec3 size) => app.KeepPhoto(file, size);

        public bool CanShape => Shapes.IsReady;

        public void Shape(string id) => _ = app.Shape(id);

        public async Task<byte[]> Look(Sight sight, int storey, Vec3 from, Vec3 to)
        {
            // The last change has to be drawn first, with its models.
            var until = Time.realtimeSinceStartup + 20;
            for (var i = 0; i < 2 || (app.IsLoading && Time.realtimeSinceStartup < until); i++)
                await Awaitable.NextFrameAsync();
            if (!app.IsOpen || storey >= app.Levels.Count)
                throw new FormatException("This is not there any more.");
            if (eye == null)
                eye = MakeEye();
            var canvas = RenderTexture.GetTemporary(Width, Height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            try
            {
                eye.targetTexture = canvas;
                eye.GetUniversalAdditionalCameraData().renderPostProcessing = sight != Sight.Plan;
                switch (sight)
                {
                    case Sight.Plan:
                        table ??= new PlanTable(app, assets);
                        table.Picture(eye, storey);
                        eye.backgroundColor = new Color(0.93f, 0.94f, 0.95f);
                        app.Glimpse(null, Draw);
                        table.Hide();
                        break;
                    case Sight.Overview:
                        Bounds? all = null;
                        foreach (var room in app.Project.Rooms.Where(r => Storeys.At(app.Levels, r.Level) <= storey))
                            foreach (var corner in room.Floor)
                            {
                                var bounds = all ?? new Bounds(corner.ToUnity(room.Level), Vector3.zero);
                                bounds.Encapsulate(corner.ToUnity(room.Level));
                                all = bounds;
                            }
                        if (!(all is { } home))
                            throw new FormatException("There is no room yet.");
                        (eye.orthographic, eye.fieldOfView, eye.backgroundColor) = (false, 40, Rig.Calm);
                        var turn = Quaternion.Euler(55, 180, 0);
                        eye.transform.SetPositionAndRotation(home.center + Vector3.up * 0.8f - turn * Vector3.forward * Rig.FarFrom(home, eye.aspect), turn);
                        app.Glimpse(p => app.IsUpTo(p, storey), Draw);
                        break;
                    default:
                        (eye.orthographic, eye.fieldOfView, eye.backgroundColor) = (false, 75, Rig.Sky(app.Project));
                        var way = to.ToUnity() - from.ToUnity();
                        if (way.magnitude < 0.05f)
                            throw new FormatException("from and to are the same place.");
                        eye.transform.SetPositionAndRotation(from.ToUnity(), Quaternion.LookRotation(way));
                        app.Glimpse(_ => true, Draw);
                        break;
                }
                var picture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                var active = RenderTexture.active;
                RenderTexture.active = canvas;
                picture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                RenderTexture.active = active;
                var bytes = picture.EncodeToJPG(88);
                UnityEngine.Object.Destroy(picture);
                return bytes;
            }
            finally
            {
                eye.targetTexture = null;
                RenderTexture.ReleaseTemporary(canvas);
            }

            void Draw() => RenderPipeline.SubmitRenderRequest(eye, new UniversalRenderPipeline.SingleCameraRequest { destination = canvas });
        }

        static Camera MakeEye()
        {
            var made = new GameObject("Eye of the assistant").AddComponent<Camera>();
            (made.enabled, made.nearClipPlane, made.farClipPlane, made.clearFlags) = (false, 0.05f, 1000, CameraClearFlags.SolidColor);
            made.gameObject.AddComponent<UniversalAdditionalCameraData>().antialiasing = AntialiasingMode.FastApproximateAntialiasing;
            return made;
        }
    }
}
