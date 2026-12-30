using UnityEngine;
using Vistara.App;

namespace Vistara.Headset
{
    /// The same axes as beside the rooms of the Studio, but as a thing that floats at the hand.
    public sealed class AxesInHand
    {
        const float Reach = 0.028f, Ball = 0.0125f;

        readonly Transform root;
        readonly (Transform Letter, Vector3 Way)[] letters = new (Transform, Vector3)[Axes.All.Length];

        public AxesInHand(AppAssets assets)
        {
            root = new GameObject("Axes").transform;
            var ink = Sign.Plain(assets, new Color(0.05f, 0.05f, 0.06f));
            for (var i = 0; i < Axes.All.Length; i++)
            {
                var axis = Axes.All[i];
                var (light, dark) = (Sign.Plain(assets, axis.Color), Sign.Plain(assets, axis.Dark));
                var line = Sign.Shape(PrimitiveType.Cylinder, root, light);
                line.SetLocalPositionAndRotation(axis.Way * (Reach / 2), Quaternion.FromToRotation(Vector3.up, axis.Way));
                line.localScale = new Vector3(0.0025f, Reach / 2, 0.0025f);
                var (front, back) = (Sign.Shape(PrimitiveType.Sphere, root, light), Sign.Shape(PrimitiveType.Sphere, root, dark));
                (front.localPosition, front.localScale) = (axis.Way * Reach, Vector3.one * Ball);
                (back.localPosition, back.localScale) = (-axis.Way * Reach, Vector3.one * (Ball * 0.85f));
                var letter = new GameObject(axis.Letter.ToString()).transform;
                letter.SetParent(root, false);
                foreach (var stroke in Axes.Strokes(axis.Letter))
                    for (var p = 1; p < stroke.Length; p++)
                    {
                        var (from, to) = (new Vector2(stroke[p - 1].x, -stroke[p - 1].y), new Vector2(stroke[p].x, -stroke[p].y));
                        var part = Sign.Shape(PrimitiveType.Cube, letter, ink);
                        part.localPosition = (from + to) / 2;
                        part.localRotation = Quaternion.FromToRotation(Vector3.up, to - from);
                        part.localScale = new Vector3(0.4f, Vector2.Distance(from, to) + 0.4f, 0.05f);
                    }
                letter.localScale = Vector3.one * (Ball * 0.24f);
                letters[i] = (letter, axis.Way);
            }
        }

        public void Show(bool on, Vector3 at, Camera eye)
        {
            root.gameObject.SetActive(on);
            if (!on)
                return;
            // It never turns with the hand. It shows how the home lies.
            root.position = at;
            foreach (var (letter, way) in letters)
            {
                var ball = at + way * Reach;
                var toEye = (eye.transform.position - ball).normalized;
                letter.SetPositionAndRotation(ball + toEye * (Ball * 0.52f), Quaternion.LookRotation(-toEye, Vector3.up));
            }
        }
    }
}
