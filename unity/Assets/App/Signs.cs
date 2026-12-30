using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Vistara.Core;

namespace Vistara.App
{
    /// A short text in the room that turns to the user and stays readable from far away.
    public sealed class Sign
    {
        /// Of the height of the picture.
        const float Share = 0.042f;

        readonly Transform root, back;
        readonly TextMesh text;
        readonly MeshRenderer words;
        string shown = "";

        public Sign(string name, Transform parent, AppAssets assets, UnityEngine.Material ground)
        {
            root = new GameObject(name).transform;
            root.SetParent(parent, false);
            back = Shape(PrimitiveType.Quad, root, ground);
            var front = new GameObject("Text");
            front.transform.SetParent(root, false);
            front.transform.localPosition = Vector3.back * 0.02f;
            text = front.AddComponent<TextMesh>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            (text.fontSize, text.anchor, text.alignment, text.color) = (64, TextAnchor.MiddleCenter, TextAlignment.Center, Color.white);
            words = front.GetComponent<MeshRenderer>();
            words.sharedMaterial = new UnityEngine.Material(assets.letters) { mainTexture = text.font.material.mainTexture };
            words.shadowCastingMode = ShadowCastingMode.Off;
        }

        /// By makes it larger or smaller than usual.
        public void Show(Vector3 at, string what, Camera eye, float by = 1)
        {
            root.gameObject.SetActive(true);
            var from = eye.transform.position;
            // On a flat picture it is straight everywhere. In a headset it must not roll with the head.
            root.SetPositionAndRotation(at, eye.stereoEnabled ? Quaternion.LookRotation(at - from, Vector3.up) : eye.transform.rotation);
            if (what != shown)
            {
                (text.text, shown, text.characterSize) = (what, what, 1);
                var size = words.localBounds.size;
                var scale = size.y > 0 ? 0.6f / size.y : 0.1f;
                text.characterSize = scale;
                back.localScale = new Vector3(size.x * scale + 0.5f, 1, 1);
            }
            root.localScale = Vector3.one * Mathf.Max(0.04f, Vector3.Distance(at, from) * 2 * Mathf.Tan(eye.fieldOfView * Mathf.Deg2Rad / 2) * Share) * by;
        }

        public void Hide() => root.gameObject.SetActive(false);

        /// What it covers of the picture, from 0 to 1. Empty behind the user.
        public Rect Area(Camera eye)
        {
            var middle = eye.WorldToViewportPoint(root.position);
            if (middle.z <= 0)
                return default;
            var height = root.localScale.y / (middle.z * 2 * Mathf.Tan(eye.fieldOfView * Mathf.Deg2Rad / 2));
            var size = new Vector2(height * back.localScale.x / eye.aspect, height);
            return new Rect((Vector2)middle - size / 2, size);
        }

        public float Height => root.localScale.y;

        /// Where the ray meets it, or null.
        public float? Hit(Ray ray)
        {
            if (!root.gameObject.activeInHierarchy || !new Plane(root.forward, root.position).Raycast(ray, out var far))
                return null;
            var at = root.InverseTransformPoint(ray.GetPoint(far));
            return Mathf.Abs(at.x) < back.localScale.x / 2 && Mathf.Abs(at.y) < 0.5f ? far : (float?)null;
        }

        /// Without a collider and a shadow.
        public static Transform Shape(PrimitiveType type, Transform parent, UnityEngine.Material material)
        {
            var shape = GameObject.CreatePrimitive(type);
            UnityEngine.Object.Destroy(shape.GetComponent<Collider>());
            shape.transform.SetParent(parent, false);
            var renderer = shape.GetComponent<MeshRenderer>();
            (renderer.sharedMaterial, renderer.shadowCastingMode) = (material, ShadowCastingMode.Off);
            return shape.transform;
        }

        public static UnityEngine.Material Plain(AppAssets assets, Color color)
        {
            var material = new UnityEngine.Material(assets.line);
            material.SetColor("_BaseColor", color);
            return material;
        }
    }

    /// Marks what does not fit where it is, with the number that matters.
    sealed class Warnings
    {
        readonly Workbench work;
        readonly AppAssets assets;
        readonly Transform root;
        readonly UnityEngine.Material color;
        readonly List<(Transform Foot, Transform Pole, Sign Sign)> marks = new List<(Transform, Transform, Sign)>();

        public Warnings(Workbench work, AppAssets assets)
        {
            (this.work, this.assets) = (work, assets);
            root = new GameObject("Warnings").transform;
            root.SetParent(work.Signs, false);
            color = Sign.Plain(assets, new Color(0.72f, 0.3f, 0.05f));
        }

        public void Update(Camera eye, bool isOn)
        {
            var found = isOn ? work.Problems.Where(f => work.IsSeen(f.Place)).ToArray() : Array.Empty<Finding>();
            while (marks.Count < found.Length)
                marks.Add((Sign.Shape(PrimitiveType.Cylinder, root, color), Sign.Shape(PrimitiveType.Cylinder, root, color), new Sign("Sign", root, assets, color)));
            var taken = new List<Rect>();
            var up = eye.stereoEnabled ? Vector3.up : eye.transform.up;
            for (var i = 0; i < marks.Count; i++)
            {
                var (foot, pole, sign) = marks[i];
                foot.gameObject.SetActive(i < found.Length);
                pole.gameObject.SetActive(i < found.Length);
                if (i >= found.Length)
                {
                    sign.Hide();
                    continue;
                }
                // On the floor in the passage, and higher than the leaf of a door. What stands in something else has its sign above it, as the place itself is inside of both.
                var (place, height) = (found[i].Place.ToUnity(), found[i].Kind == FindingKind.DoorHitsFurniture ? 2.15f : 0.9f);
                if (found[i].Kind == FindingKind.Overlap && work.Project.Furniture.FirstOrDefault(f => f.Id == found[i].Furniture) is { } piece)
                    (place, height) = (piece.Position.ToUnity() + Vector3.up * ((float)piece.Size.Y / 2), 0.25f);
                (foot.position, foot.localScale) = (place + Vector3.up * 0.006f, new Vector3(0.2f, 0.004f, 0.2f));
                var at = place + Vector3.up * height;
                var what = found[i].Kind == FindingKind.DoorHitsFurniture ? $"{found[i].Degrees:0}°" : Texts.Show(found[i].Metres);
                sign.Show(at, what, eye);
                // Above those it would hide.
                for (var tries = 0; tries < 12 && taken.Any(t => t.Overlaps(sign.Area(eye))); tries++)
                    sign.Show(at += up * (sign.Height * 0.55f), what, eye);
                taken.Add(sign.Area(eye));
                (pole.position, pole.localScale) = ((place + at) / 2, new Vector3(0.012f, Vector3.Distance(place, at) / 2, 0.012f));
                pole.up = at - place;
            }
        }

        /// The whole sentence.
        public static string Describe(Finding finding, Project project)
        {
            string Name(string id) => project.Furniture.FirstOrDefault(f => f.Id == id) is { } piece ? Texts.NameOf(piece) : Texts.Get("furniture.unknown");
            return finding.Kind switch
            {
                FindingKind.NarrowPassage when finding.Metres < 0.01 => Texts.Get("check.closed", ("furniture", Name(finding.Furniture))),
                FindingKind.NarrowPassage => Texts.Get("check.passage", ("width", Texts.Show(finding.Metres))),
                FindingKind.DoorHitsFurniture => Texts.Get("check.door", ("furniture", Name(finding.Furniture)), ("angle", $"{finding.Degrees:0}")),
                _ when finding.Other == null => Texts.Get("check.wall", ("furniture", Name(finding.Furniture)), ("depth", Texts.Show(finding.Metres))),
                _ => Texts.Get("check.overlap", ("first", Name(finding.Furniture)), ("second", Name(finding.Other)), ("depth", Texts.Show(finding.Metres))),
            };
        }
    }

    /// The open notes where they are. What is done is only in the list.
    sealed class Pins
    {
        /// Of the text in the room. The panel shows all of it.
        const int Longest = 28;

        readonly Workbench work;
        readonly AppAssets assets;
        readonly Transform root;
        readonly UnityEngine.Material color;
        readonly List<(Transform Pin, Sign Sign)> marks = new List<(Transform, Sign)>();
        Note[] open = Array.Empty<Note>();

        public Pins(Workbench work, AppAssets assets)
        {
            (this.work, this.assets) = (work, assets);
            root = new GameObject("Notes").transform;
            root.SetParent(work.Signs, false);
            color = Sign.Plain(assets, new Color(0.36f, 0.24f, 0.62f));
        }

        public void Update(Camera eye, bool isOn)
        {
            open = isOn ? work.Project.Notes.Where(n => !n.Done && Arranging.PlaceOf(work.Project, n) is { } at && work.IsSeen(at)).ToArray() : Array.Empty<Note>();
            while (marks.Count < open.Length)
                marks.Add((Sign.Shape(PrimitiveType.Sphere, root, color), new Sign("Note", root, assets, color)));
            var seen = eye.transform.position;
            for (var i = 0; i < marks.Count; i++)
            {
                var (pin, sign) = marks[i];
                var place = i < open.Length ? Arranging.PlaceOf(work.Project, open[i])?.ToUnity() : null;
                pin.gameObject.SetActive(place != null);
                sign.Hide();
                if (!(place is { } at))
                    continue;
                var far = Vector3.Distance(at, seen);
                (pin.position, pin.localScale) = (at, Vector3.one * Mathf.Clamp(far * 0.02f, 0.02f, 0.2f));
                // Not through a wall or a cupboard.
                if (Physics.Linecast(seen, at, out var hit) && Vector3.Distance(hit.point, at) > 0.1f)
                    continue;
                // Nearer to the eyes, or the wall behind it would cut through the text.
                var up = eye.stereoEnabled ? Vector3.up : eye.transform.up;
                sign.Show(Vector3.Lerp(at + up * (far * 0.045f), seen, 0.3f), Short(open[i]), eye);
            }
        }

        /// The note under a ray and how far away it is.
        public (string Id, float Far)? Find(Ray ray)
        {
            (string, float)? found = null;
            var nearest = float.MaxValue;
            for (var i = 0; i < Mathf.Min(marks.Count, open.Length); i++)
                if (marks[i].Sign.Hit(ray) is { } far && far < nearest)
                    (found, nearest) = ((open[i].Id, far), far);
            return found;
        }

        public static string Short(Note note)
        {
            var text = string.Join(" ", note.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return text == "" ? Texts.Get("note.title") : text.Length <= Longest ? text : text.Substring(0, Longest - 1).TrimEnd() + "…";
        }
    }

    /// Two points and the distance between them.
    public sealed class Tape
    {
        /// So nearly at a right angle to the first surface means exactly at a right angle, as from wall to wall.
        const float Straight = 8;

        readonly LineRenderer line;
        readonly Transform[] ends;
        readonly Sign sign;
        Vector3 from, to, away;
        object? hand;
        int points;
        bool isOn;

        internal Tape(AppAssets assets, Transform parent)
        {
            var root = new GameObject("Tape").transform;
            root.SetParent(parent, false);
            var color = Sign.Plain(assets, new Color(0.1f, 0.38f, 0.7f));
            line = root.gameObject.AddComponent<LineRenderer>();
            (line.useWorldSpace, line.sharedMaterial, line.shadowCastingMode) = (true, color, ShadowCastingMode.Off);
            ends = new[] { Sign.Shape(PrimitiveType.Sphere, root, color), Sign.Shape(PrimitiveType.Sphere, root, color) };
            sign = new Sign("Length", root, assets, color);
        }

        public bool IsOn
        {
            get => isOn;
            set => (isOn, points) = (value, 0);
        }

        /// What was measured may not be there any more.
        public void Restart() => points = 0;

        /// Both points are chosen.
        public bool IsDone => isOn && points == 2;

        /// The home around it got another scale.
        internal void Scale(float by) => (from, to) = (from * by, to * by);

        /// Null while there is nothing to measure.
        public double? Metres => isOn && points > 0 ? Vector3.Distance(from, to) : (double?)null;

        /// Where the user points right now. Only the hand that set the first point moves the other end.
        public void Aim(RaycastHit hit, object by)
        {
            if (points != 1 || by != hand)
                return;
            to = hit.point;
            if (Vector3.Angle(to - from, away) < Straight && Physics.Raycast(from + away * 0.01f, away, out var across))
                to = across.point;
        }

        /// The first point, then the second one, then a new first one.
        public void Press(RaycastHit hit, object by)
        {
            if (points == 1 && by == hand)
            {
                Aim(hit, by);
                points = 2;
            }
            else
                (from, to, away, hand, points) = (hit.point, hit.point, hit.normal, by, 1);
        }

        internal void Update(Camera eye)
        {
            line.enabled = isOn && points > 0;
            foreach (var end in ends)
                end.gameObject.SetActive(line.enabled);
            sign.Hide();
            if (!line.enabled)
                return;
            var seen = eye.transform.position;
            float Size(Vector3 at) => Mathf.Max(0.004f, Vector3.Distance(at, seen) * 0.004f);
            line.SetPosition(0, from);
            line.SetPosition(1, to);
            (line.startWidth, line.endWidth) = (Size(from), Size(to));
            (ends[0].position, ends[0].localScale) = (from, Vector3.one * (Size(from) * 3));
            (ends[1].position, ends[1].localScale) = (to, Vector3.one * (Size(to) * 3));
            if (Vector3.Distance(from, to) > 0.005f)
                sign.Show(Vector3.MoveTowards((from + to) / 2, seen, 0.05f), Texts.Show(Vector3.Distance(from, to)), eye);
        }
    }
}