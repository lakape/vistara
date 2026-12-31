using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Vistara.App
{
    /// Which way the home lies in the picture: x to the right on the plan, y up on the plan, z to the ceiling, like in Blender.
    public sealed class Axes : VisualElement
    {
        public readonly struct Axis
        {
            public readonly char Letter;
            public readonly Vector3 Way;
            public readonly Color Color;

            public Axis(char letter, Vector3 way, Color color) => (Letter, Way, Color) = (letter, way, color);

            /// The other end.
            public Color Dark => Color.Lerp(Color, new Color(0.11f, 0.118f, 0.137f), 0.55f);
        }

        public static readonly Axis[] All =
        {
            new Axis('X', Vector3.left, new Color(0.94f, 0.27f, 0.33f)),
            new Axis('Y', Vector3.back, new Color(0.52f, 0.78f, 0.1f)),
            new Axis('Z', Vector3.up, new Color(0.24f, 0.56f, 0.96f)),
        };

        /// The strokes of a letter in a square from -1 to 1, y down. The pen is lifted between them.
        public static Vector2[][] Strokes(char letter) => letter switch
        {
            'X' => new[] { new[] { new Vector2(-0.8f, -1), new Vector2(0.8f, 1) }, new[] { new Vector2(0.8f, -1), new Vector2(-0.8f, 1) } },
            'Y' => new[] { new[] { new Vector2(-0.8f, -1), Vector2.zero, new Vector2(0.8f, -1) }, new[] { Vector2.zero, Vector2.up } },
            _ => new[] { new[] { new Vector2(-0.75f, -1), new Vector2(0.75f, -1), new Vector2(-0.75f, 1), new Vector2(0.75f, 1) } },
        };

        const float Size = 88, Ball = 9.5f, Reach = Size / 2 - Ball - 1;
        /// A press that moves less is a click.
        const float Click = 4;
        /// How far the view turns for a point of the drag, next to a drag in the rooms.
        const float Speed = 1.3f;

        readonly Func<Quaternion> eye;
        Quaternion drawn;
        Vector2 pressedAt, last;
        bool isOver, isHeld, moved;

        /// Look gets the side from which the home is to be seen, turn how far the pointer went, y up.
        public Axes(Func<Quaternion> eye, Action<Vector3> look, Action<Vector2> turn)
        {
            (this.eye, name) = (eye, "axes");
            AddToClassList("axes");
            (style.width, style.height) = (Size, Size);
            generateVisualContent += Draw;
            RegisterCallback<PointerDownEvent>(e =>
            {
                e.StopPropagation();
                if (e.button != 0 || isHeld)
                    return;
                (pressedAt, last, moved, isHeld) = (e.localPosition, e.localPosition, false, true);
                // The drag goes on outside of the circle.
                this.CapturePointer(e.pointerId);
                MarkDirtyRepaint();
            });
            RegisterCallback<PointerMoveEvent>(e =>
            {
                Vector2 at = e.localPosition;
                if (!this.HasPointerCapture(e.pointerId) || !(moved |= Vector2.Distance(at, pressedAt) > Click))
                    return;
                turn(new Vector2(at.x - last.x, last.y - at.y) * Speed);
                last = at;
            });
            RegisterCallback<PointerUpEvent>(e =>
            {
                if (!this.HasPointerCapture(e.pointerId))
                    return;
                this.ReleasePointer(e.pointerId);
                if (!moved && Under(pressedAt) is { } way)
                    look(way);
            });
            RegisterCallback<PointerCaptureOutEvent>(_ => Light(isOver, false));
            RegisterCallback<PointerEnterEvent>(_ => Light(true, isHeld));
            RegisterCallback<PointerLeaveEvent>(_ => Light(false, isHeld));
        }

        void Light(bool over, bool held)
        {
            (isOver, isHeld) = (over, held);
            MarkDirtyRepaint();
        }

        public void Update()
        {
            if (eye() == drawn)
                return;
            drawn = eye();
            MarkDirtyRepaint();
        }

        /// The ends of the axes in the picture, the farthest first.
        (Axis Axis, bool IsFront, Vector2 At, float Far)[] Ends() => All
            .SelectMany(a => new[] { (Axis: a, IsFront: true), (Axis: a, IsFront: false) })
            .Select(e =>
            {
                var at = Quaternion.Inverse(eye()) * (e.IsFront ? e.Axis.Way : -e.Axis.Way);
                return (e.Axis, e.IsFront, new Vector2(at.x, -at.y) * Reach + Vector2.one * (Size / 2), at.z);
            })
            .OrderByDescending(e => e.Item4).ToArray();

        Vector3? Under(Vector2 at)
        {
            var ends = Ends().Where(e => Vector2.Distance(e.At, at) <= Ball + 3).ToArray();
            return ends.Length == 0 ? (Vector3?)null : ends[^1].IsFront ? ends[^1].Axis.Way : -ends[^1].Axis.Way;
        }

        /// The corners beside the circle belong to the rooms.
        public override bool ContainsPoint(Vector2 at) => Vector2.Distance(at, Vector2.one * (Size / 2)) <= Size / 2;

        void Draw(MeshGenerationContext context)
        {
            var pen = context.painter2D;
            (pen.lineCap, pen.lineJoin) = (LineCap.Round, LineJoin.Round);
            if (isOver || isHeld)
            {
                pen.fillColor = new Color(1, 1, 1, 0.16f);
                pen.BeginPath();
                pen.Arc(Vector2.one * (Size / 2), Size / 2, 0, 360);
                pen.Fill();
            }
            foreach (var (axis, isFront, at, _) in Ends())
            {
                if (isFront)
                {
                    (pen.strokeColor, pen.lineWidth) = (axis.Color, 2.5f);
                    Line(Vector2.one * (Size / 2), at);
                }
                pen.fillColor = isFront ? axis.Color : axis.Dark;
                pen.BeginPath();
                pen.Arc(at, isFront ? Ball : Ball - 1.5f, 0, 360);
                pen.Fill();
                if (!isFront)
                    continue;
                (pen.strokeColor, pen.lineWidth) = (new Color(0.05f, 0.05f, 0.06f), 1.8f);
                foreach (var stroke in Strokes(axis.Letter))
                    Line(stroke.Select(p => at + p * 4).ToArray());
            }

            void Line(params Vector2[] points)
            {
                pen.BeginPath();
                pen.MoveTo(points[0]);
                foreach (var point in points.Skip(1))
                    pen.LineTo(point);
                pen.Stroke();
            }
        }
    }
}
