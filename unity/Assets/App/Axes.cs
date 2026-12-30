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

        readonly Func<Quaternion> eye;
        readonly Action<Vector3> look;
        Quaternion drawn;

        /// Look gets the side from which the home is to be seen.
        public Axes(Func<Quaternion> eye, Action<Vector3> look)
        {
            (this.eye, this.look, name) = (eye, look, "axes");
            AddToClassList("axes");
            (style.width, style.height) = (Size, Size);
            generateVisualContent += Draw;
            RegisterCallback<PointerDownEvent>(e => e.StopPropagation());
            RegisterCallback<ClickEvent>(e =>
            {
                if (Under(e.localPosition) is { } way)
                    this.look(way);
            });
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

        /// Between the balls the pointer reaches what is behind them.
        public override bool ContainsPoint(Vector2 at) => Under(at) != null;

        void Draw(MeshGenerationContext context)
        {
            var pen = context.painter2D;
            (pen.lineCap, pen.lineJoin) = (LineCap.Round, LineJoin.Round);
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
