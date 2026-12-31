using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Vistara.Core;
using Vistara.Core.Sync;
using Vistara.Headset;
using Vistara.Studio;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Vistara.App.Tests
{
    /// How long a change takes from the hand or the mouse of one app until the other one has it in its picture. Both apps are the real ones.
    /// With VISTARA_SYNC_REPORT=<file> it measures more often, also a small home and other delays, and writes a table.
    public sealed class SyncTimeTest
    {
        const int PicturesPerSecond = 72;

        static string? Report => Environment.GetEnvironmentVariable("VISTARA_SYNC_REPORT");

        [UnityTest]
        [Timeout(900_000)]
        public IEnumerator A_change_shows_on_the_other_side_within_a_fifth_of_a_second()
        {
            var all = new List<Series>();
            if (Report == null)
                yield return Measure(10, 200, 10, 8, all);
            else
                foreach (var (rooms, pieces, delay) in new[] { (1, 5, 0), (10, 200, 0), (10, 200, 50) })
                    yield return Measure(rooms, pieces, delay, 30, all);
            if (Report != null)
                File.WriteAllText(Report, Series.Head + string.Concat(all.Select(s => s.Line)));
            foreach (var series in all)
                // A computer that does something else for a moment must not fail the test, so it is not the worst one that counts.
                Assert.Less(series.Middle(s => s.All), 200, series.Name);
        }

        IEnumerator Measure(int rooms, int pieces, int delay, int times, List<Series> all)
        {
            var before = (QualitySettings.vSyncCount, Application.targetFrameRate);
            var dir = Path.Combine(Application.temporaryCachePath, Part.NewId());
            ProjectFolder.Create(Path.Combine(dir, "project"), InventedHome.Make(rooms, pieces));
            StudioApp.IsPrivate = true;
            yield return SceneManager.LoadSceneAsync("Studio");
            var studio = Object.FindAnyObjectByType<StudioApp>();
            Assert.IsTrue(studio.Open(Path.Combine(dir, "project")));
            studio.Server!.PairHere(Identity.Open(Path.Combine(dir, "headset", "identity")));
            using var line = new SlowLine(studio.Server.Port, delay);
            (HeadsetApp.Home, HeadsetApp.Address) = (Path.Combine(dir, "headset"), $"127.0.0.1:{line.Port}");
            var now = Controls.Pretended = new Controls { HasHead = true, HeadPosition = new Vector3(0, 1.7f, 0) };
            now.Right = new Hand { IsTracked = true, Rotation = Quaternion.identity };
            Watch? watch = null;
            try
            {
                yield return SceneManager.LoadSceneAsync("Headset", LoadSceneMode.Additive);
                var headset = Object.FindAnyObjectByType<HeadsetApp>();
                (QualitySettings.vSyncCount, Application.targetFrameRate) = (0, PicturesPerSecond);
                yield return Until(() => headset.IsOpen && headset.Project.Furniture.Count == pieces, "the project");
                watch = new GameObject("Watch").AddComponent<Watch>();
                yield return new WaitForSecondsRealtime(1);
                var home = $"{rooms} rooms, {pieces} pieces, {delay} ms";

                // The hand stands beside the first piece and turns to and fro. What it holds follows it in every picture.
                var piece = new Selection("piece0");
                var place = studio.Project.Furniture[0].Position.ToUnity();
                void Aim(Vector3 at)
                {
                    var (body, from) = (headset.Body.transform, place + new Vector3(-0.6f, 1.2f, 1.8f));
                    (now.Right.Position, now.Right.Rotation) = (body.InverseTransformPoint(from), Quaternion.Inverse(body.rotation) * Quaternion.LookRotation(at - from));
                }
                studio.Select(piece);
                headset.Select(piece);
                Aim(place);
                yield return new WaitForFixedUpdate();
                yield return null;
                now.Right.Grip = 1;
                yield return null;
                yield return null;
                Assert.AreEqual(piece, headset.Selected);
                static float X(Workbench app) => app.SelectedObject!.transform.position.x;
                Series drag = new Series(home, "headset, drags");
                yield return watch.Follow(drag, times, i => Aim(place + Vector3.left * (0.05f + 0.03f * Mathf.PingPong(i * 0.37f, 20))), () => X(headset), () => X(studio), () => MovingTo(studio.Server.Shared));
                all.Add(drag);
                now.Right.Grip = 0;
                yield return new WaitForSecondsRealtime(0.5f);
                Assert.AreEqual(X(headset), X(studio), 1e-4);

                var link = LinkOf(headset);
                drag = new Series(home, "Studio, drags");
                yield return watch.Follow(drag, times, i => studio.Preview(studio.Piece("piece0", f => f with { Position = new Vec3(1 + 0.03 * Mathf.PingPong(i * 0.37f, 20), f.Position.Y, f.Position.Z) })), () => X(studio), () => X(headset), () => MovingTo(link()));
                all.Add(drag);
                studio.Commit();
                yield return new WaitForSecondsRealtime(0.5f);

                foreach (var (name, from, to, arrives) in new (string, Workbench, Workbench, Func<object>)[] { ("headset", headset, studio, () => studio.Server.Shared.Project), ("Studio", studio, headset, () => link().Project) })
                {
                    var moves = new Series(home, name + ", moves");
                    yield return watch.Steps(moves, times, i => from.Do(from.Piece("piece0", f => f with { Position = new Vec3(1 + i % 2, f.Position.Y, f.Position.Z) })), () => X(from), () => X(to), arrives);
                    var wall = new Selection("room0", true, PaintArea.Wall, 1);
                    studio.Select(wall);
                    headset.Select(wall);
                    var paints = new Series(home, name + ", paints");
                    static float Red(Workbench app) => app.SelectedObject!.GetComponent<MeshRenderer>().sharedMaterial.GetColor("_BaseColor").r;
                    yield return watch.Steps(paints, times, i => from.Paint(PaintArea.Wall, i % 2 == 0 ? "#204060" : "#906040"), () => Red(from), () => Red(to), arrives);
                    var lamp = new Selection("lamp0");
                    studio.Select(lamp);
                    headset.Select(lamp);
                    var lights = new Series(home, name + ", lamp");
                    static float Bright(Workbench app) => app.SelectedObject!.GetComponent<UnityEngine.Light>().enabled ? 1 : 0;
                    yield return watch.Steps(lights, times, i => from.Do(from.Lamp("lamp0", l => l with { On = i % 2 == 1 })), () => Bright(from), () => Bright(to), arrives);
                    studio.Select(piece);
                    headset.Select(piece);
                    all.AddRange(new[] { moves, paints, lights });
                }
            }
            finally
            {
                (QualitySettings.vSyncCount, Application.targetFrameRate) = before;
                if (watch != null)
                    Object.DestroyImmediate(watch.gameObject);
                foreach (var app in Object.FindObjectsByType<HeadsetApp>())
                    Object.DestroyImmediate(app.gameObject);
                Controls.Pretended = null;
                (HeadsetApp.Home, HeadsetApp.Address) = (null, null);
                studio.Close();
            }
            Directory.Delete(dir, true);
        }

        /// The place in the other direction, as Unity counts it.
        static object MovingTo(SharedProject shared) => shared.Moving.TryGetValue("piece0", out var drag) ? (float)-drag.Position.X : 0f;

        static Func<SharedProject> LinkOf(HeadsetApp app)
        {
            var shared = typeof(Workbench).GetProperty("Shared", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            return () => (SharedProject)shared.GetValue(app);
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

        /// In milliseconds: until it was there, until the next picture began, and until that had been worked out.
        readonly struct Sample
        {
            public readonly double Way, Wait, Work;
            public readonly int Pictures;
            public Sample(double way, double wait, double work, int pictures) => (Way, Wait, Work, Pictures) = (way, wait, work, pictures);
            public double All => Way + Wait + Work;
        }

        sealed class Series : List<Sample>
        {
            public const string Head = "| Home, delay | Change | Median | Worst | Way | Wait | Work | Pictures |\n| --- | --- | --- | --- | --- | --- | --- | --- |\n";
            readonly string home, what;
            public Series(string home, string what) => (this.home, this.what) = (home, what);
            public string Name => home + ", " + what;
            public double Middle(Func<Sample, double> of) => this.Select(of).OrderBy(v => v).ElementAt(Count / 2);
            public string Line => FormattableString.Invariant($"| {home} | {what} | {Middle(s => s.All):0.0} | {this.Max(s => s.All):0.0} | {Middle(s => s.Way):0.0} | {Middle(s => s.Wait):0.0} | {Middle(s => s.Work):0.0} (worst {this.Max(s => s.Work):0.0}) | {Middle(s => s.Pictures):0} |\n");
        }

        /// Acts before everything else in a picture and looks after everything else. A thread of its own notes when something arrives.
        [DefaultExecutionOrder(-30000)]
        sealed class Watch : MonoBehaviour
        {
            static double Now => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

            Action? act;
            double began;
            volatile bool looks;
            readonly ConcurrentQueue<(double At, object What)> arrived = new ConcurrentQueue<(double, object)>();

            void Update()
            {
                began = Now;
                act?.Invoke();
            }

            void Look(Func<object> what)
            {
                arrived.Clear();
                looks = true;
                var last = what();
                new Thread(() =>
                {
                    while (looks)
                    {
                        var next = what();
                        if (!(next is float ? next.Equals(last) : ReferenceEquals(next, last)))
                            arrived.Enqueue((Now, next));
                        last = next;
                        Thread.Sleep(0);
                    }
                }) { IsBackground = true }.Start();
            }

            void OnDestroy() => looks = false;

            /// Where is the place that a drag has brought. What arrives in the picture itself has not waited.
            Sample Seen(double start, int pictures, float? where = null)
            {
                var times = arrived.Where(a => a.At > start && (where == null || (a.What is float at && Mathf.Abs(at - where.Value) < 1e-5f))).Select(a => a.At).ToArray();
                var there = times.Length == 0 ? began : times[0];
                return new Sample(there - start, Math.Max(0, began - there), Now - Math.Max(began, there), pictures);
            }

            /// Something new in every picture, as when somebody drags.
            public IEnumerator Follow(Series into, int times, Action<int> move, Func<float> own, Func<float> other, Func<object> arrives)
            {
                var sent = new List<(float Value, double At, int Picture)>();
                var (step, last) = (0, other());
                act = () => move(step++);
                Look(arrives);
                for (var end = Now + 30_000; into.Count < times && Now < end;)
                {
                    // Every Update has run by now, and the pictures have not begun.
                    yield return null;
                    sent.Add((own(), began, Time.frameCount));
                    var seen = other();
                    if (seen == last)
                        continue;
                    last = seen;
                    var from = sent.FindLastIndex(s => Mathf.Abs(s.Value - seen) < 1e-5f);
                    if (from >= 0)
                    {
                        var (_, at, picture) = sent[from];
                        into.Add(Seen(at, Time.frameCount - picture, seen));
                        sent.RemoveRange(0, from);
                    }
                }
                (act, looks) = (null, false);
                Assert.AreEqual(times, into.Count, into.Name);
            }

            /// One change after the other, each when the last one has settled.
            public IEnumerator Steps(Series into, int times, Action<int> change, Func<float> own, Func<float> other, Func<object> arrives)
            {
                for (var i = 0; i < times; i++)
                {
                    var (step, start, picture, before) = (i, 0.0, 0, other());
                    act = () => (start, picture, act) = (Do(change, step), Time.frameCount, null);
                    Look(arrives);
                    for (var end = Now + 5000; other() == before || start == 0;)
                    {
                        Assert.Less(Now, end, into.Name + ": it never came");
                        yield return null;
                    }
                    into.Add(Seen(start, Time.frameCount - picture));
                    looks = false;
                    yield return new WaitForSecondsRealtime(0.04f + 0.01f * (i % 7));
                    Assert.AreEqual(own(), other(), 1e-4, into.Name);
                }
            }

            double Do(Action<int> change, int step)
            {
                var start = began;
                change(step);
                return start;
            }
        }

        /// A line to a port of this computer on which everything takes a while, in both directions.
        sealed class SlowLine : IDisposable
        {
            readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            readonly int port, delay;
            readonly ConcurrentBag<TcpClient> open = new ConcurrentBag<TcpClient>();

            public SlowLine(int port, int delay)
            {
                (this.port, this.delay) = (port, delay);
                listener.Start();
                Start(() =>
                {
                    while (true)
                    {
                        var (near, far) = (listener.AcceptTcpClient(), new TcpClient("127.0.0.1", this.port));
                        foreach (var client in new[] { near, far })
                        {
                            client.NoDelay = true;
                            open.Add(client);
                        }
                        Carry(near.GetStream(), far.GetStream());
                        Carry(far.GetStream(), near.GetStream());
                    }
                });
            }

            public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

            void Carry(Stream from, Stream to)
            {
                var way = new BlockingCollection<(long Due, byte[] Bytes)>();
                Start(() =>
                {
                    var buffer = new byte[1 << 16];
                    for (int count; (count = from.Read(buffer, 0, buffer.Length)) > 0;)
                        way.Add((Stopwatch.GetTimestamp() + delay * Stopwatch.Frequency / 1000, buffer.AsSpan(0, count).ToArray()));
                    way.CompleteAdding();
                });
                Start(() =>
                {
                    foreach (var (due, bytes) in way.GetConsumingEnumerable())
                    {
                        while (Stopwatch.GetTimestamp() < due)
                            Thread.Sleep(due - Stopwatch.GetTimestamp() > Stopwatch.Frequency / 500 ? 1 : 0);
                        to.Write(bytes, 0, bytes.Length);
                    }
                    to.Dispose();
                });
            }

            static void Start(Action run) => new Thread(() =>
            {
                try
                {
                    run();
                }
                // The line is cut at the end of the test.
                catch (Exception)
                {
                }
            }) { IsBackground = true }.Start();

            public void Dispose()
            {
                listener.Stop();
                foreach (var client in open)
                    client.Dispose();
            }
        }
    }
}