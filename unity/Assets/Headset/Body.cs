using UnityEngine;
using UnityEngine.Rendering.Universal;
using Vistara.App;
using Vistara.Core;

namespace Vistara.Headset
{
    /// Where the user is. This object is the floor of the real room, moved to a place in the project. Head and hands move in it.
    public sealed class Body : MonoBehaviour
    {
        const float WalkingSpeed = 1.3f;
        const float TurnStep = 30;

        Workbench work = null!;
        CharacterController feet = null!;
        Camera eye = null!;
        EyeHeight height;
        float lift;
        /// The eyes come after the feet on stairs. Every step at once would be a jolt.
        float behind;
        Vector3 stood;
        bool turned;

        public Camera Eye => eye;
        public Transform Left { get; private set; } = null!;
        public Transform Right { get; private set; } = null!;

        public static Body Create(Workbench work)
        {
            var body = new GameObject("Body").AddComponent<Body>();
            body.work = work;
            body.eye = new GameObject("Eye") { tag = "MainCamera" }.AddComponent<Camera>();
            body.eye.transform.SetParent(body.transform, false);
            (body.eye.nearClipPlane, body.eye.farClipPlane) = (0.05f, 100);
            body.eye.clearFlags = CameraClearFlags.SolidColor;
            body.eye.gameObject.AddComponent<AudioListener>();
            // A whole picture more for each eye is what a standalone headset has the least time for.
            body.eye.gameObject.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing = false;
            body.Left = new GameObject("Left").transform;
            body.Right = new GameObject("Right").transform;
            foreach (var hand in new[] { body.Left, body.Right })
                hand.SetParent(body.transform, false);
            body.feet = new GameObject("Feet").AddComponent<CharacterController>();
            // Rays of the hands start inside of it.
            body.feet.gameObject.layer = LayerMask.NameToLayer("Ignore Raycast");
            // Unity leaves out steps below 1 mm otherwise. At a high frame rate every step is that short.
            body.feet.minMoveDistance = 0;
            (body.feet.radius, body.feet.height, body.feet.center, body.feet.stepOffset) = (0.2f, 1.5f, Vector3.up * 0.8f, 0.1f);
            body.Height = EyeHeight.Standing;
            return body;
        }

        void OnEnable() => Application.onBeforeRender += Follow;
        void OnDisable() => Application.onBeforeRender -= Follow;

        /// Just before the picture is drawn, so that it does not lag behind the head.
        void Follow() => Place(Controls.Read());

        void Place(Controls now)
        {
            if (now.HasHead)
                eye.transform.SetLocalPositionAndRotation(now.HeadPosition, now.HeadRotation);
            if (now.Left.IsTracked)
                Left.SetLocalPositionAndRotation(now.Left.Position, now.Left.Rotation);
            if (now.Right.IsTracked)
                Right.SetLocalPositionAndRotation(now.Right.Position, now.Right.Rotation);
        }

        /// Where the user stands, on the floor.
        public Vector3 Standing => new Vector3(eye.transform.position.x, transform.position.y - lift - behind, eye.transform.position.z);

        public Room? Room => Storeys.RoomAt(work.Project, Standing.ToVistara());

        /// Whoever has their eyes below this sits. On a chair they are about this much lower than on their feet.
        const float Sits = 1.35f, Chair = 0.45f;

        /// Lifts or lowers the floor, so that the eyes are where they would be.
        /// Whoever stands keeps their real height, and whoever sits is lifted until they get up.
        public EyeHeight Height
        {
            get => height;
            set
            {
                height = value;
                var real = eye.transform.localPosition.y;
                Lift(value switch { EyeHeight.Sitting => 1.2f - real, EyeHeight.Child => 1 - real, _ => real < Sits ? Chair : 0 });
            }
        }
        void Lift(float to)
        {
            transform.position += Vector3.up * (to - lift);
            lift = to;
        }

        /// Moves the user, not the headset: the real steps already made stay.
        public void StandAt(Vector3 floor)
        {
            transform.position += floor - Standing;
        }

        /// Left stick walks, right stick turns. Teleporting is up to the hands.
        public void Move(Controls now, bool canWalk, bool canTurn, float seconds)
        {
            Place(now);
            if (height == EyeHeight.Standing && lift > 0 && eye.transform.localPosition.y > Sits)
                Lift(0);
            if (canWalk && now.Left.Stick.magnitude > 0.15f)
            {
                var ahead = Quaternion.Euler(0, eye.transform.eulerAngles.y, 0);
                var way = ahead * new Vector3(now.Left.Stick.x, 0, now.Left.Stick.y) * (WalkingSpeed * seconds);
                var from = Standing;
                feet.enabled = false;
                feet.transform.position = from;
                feet.enabled = true;
                feet.Move(way);
                var to = feet.transform.position;
                if (Stairs.Ground(work.Project, from.ToVistara(), to.ToVistara()) != null)
                    StandAt(new Vector3(to.x, from.y, to.z));
            }
            var turn = canTurn ? now.Right.Stick.x : 0;
            if (Mathf.Abs(turn) > 0.7f && !turned)
            {
                transform.RotateAround(eye.transform.position, Vector3.up, Mathf.Sign(turn) * TurnStep);
                turned = true;
            }
            else if (Mathf.Abs(turn) < 0.4f)
                turned = false;
            // Real steps go anywhere, also where there is no floor. The height stays there.
            var at = Standing;
            var climbed = Stairs.Ground(work.Project, new Vector3(stood.x, at.y, stood.z).ToVistara(), at.ToVistara()) is { } y ? (float)y - at.y : 0;
            stood = at;
            var before = behind;
            behind = Mathf.Abs(climbed) <= Stairs.Step ? (behind - climbed) * Mathf.Exp(-9 * seconds) : 0;
            if (Mathf.Abs(behind) < 0.001f)
                behind = 0;
            transform.position += Vector3.up * (climbed + behind - before);
        }

        void LateUpdate()
        {
            // Through a window it is the sky. Without a project there is nothing around, so it is calm.
            eye.backgroundColor = work.IsOpen ? Rig.Sky(work.Project) : Rig.Calm;
        }
    }
}
