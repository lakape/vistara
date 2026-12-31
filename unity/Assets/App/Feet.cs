using UnityEngine;

namespace Vistara.App
{
    /// How somebody on foot gets past things. Walls always stop them. Furniture stops them for a moment, so that a gap that is
    /// too narrow shows, but whoever keeps walking gets through: a scanned piece is a box, and often wider than the real one.
    public sealed class Feet
    {
        /// Half of a person who turns sideways.
        public const float Radius = 0.1f;
        const float Patience = 0.4f, Skin = 0.01f;

        readonly CharacterController body;
        float held;

        public Feet(CharacterController body)
        {
            this.body = body;
            // Unity leaves out steps below 1 mm otherwise. At a high frame rate every step is that short.
            (body.radius, body.skinWidth, body.stepOffset, body.minMoveDistance) = (Radius, Skin, 0.1f, 0);
        }

        /// Goes through furniture at the moment.
        public bool IsThrough { get; private set; }

        public void Move(Vector3 way, float seconds)
        {
            // Real steps end inside of a piece, too.
            if (IsIn(-Skin))
                IsThrough = true;
            else if (IsThrough && !IsIn(3 * Skin))
                IsThrough = false;
            var from = body.transform.position;
            Go(way);
            var gone = Vector3.Dot(body.transform.position - from, way.normalized);
            held = gone < way.magnitude * 0.3f ? held + seconds : 0;
            if (held < Patience || IsThrough)
                return;
            (held, IsThrough) = (0, true);
            Go(way);
        }

        void Go(Vector3 way)
        {
            body.excludeLayers = IsThrough ? 1 << ProjectView.Movable : 0;
            body.Move(way);
        }

        bool IsIn(float more)
        {
            var middle = body.transform.TransformPoint(body.center);
            var half = Vector3.up * (body.height / 2 - Radius);
            return Physics.CheckCapsule(middle - half, middle + half, Radius + more, 1 << ProjectView.Movable);
        }
    }
}
