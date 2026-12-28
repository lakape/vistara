using System.Linq;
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
            (body.feet.radius, body.feet.height, body.feet.center, body.feet.stepOffset) = (0.2f, 1.5f, Vector3.up * 0.8f, 0.1f);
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
        public Vector3 Standing => new Vector3(eye.transform.position.x, transform.position.y - lift, eye.transform.position.z);

        public Room? Room => work.Project.Rooms.FirstOrDefault(r => RoomMesh.Inside(r, Standing));

        /// Standing is the real height of the user. The others lift or lower the floor, so that the eyes are where they would be.
        public EyeHeight Height
        {
            get => height;
            set
            {
                height = value;
                var wanted = value switch { EyeHeight.Sitting => 1.2f, EyeHeight.Child => 1.1f, _ => eye.transform.localPosition.y };
                Lift(wanted - eye.transform.localPosition.y);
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
            if (Room is { } room)
                transform.position = new Vector3(transform.position.x, (float)room.Level + lift, transform.position.z);
        }

        void LateUpdate()
        {
            // Through a window it is the sky. Without a project there is nothing around, so it is calm.
            var day = work.IsOpen ? Mathf.Clamp01((float)new LightLevels(work.Project).Sun.SkyLux / 8000) : 0;
            eye.backgroundColor = work.IsOpen
                ? Color.Lerp(new Color(0.02f, 0.03f, 0.07f), new Color(0.62f, 0.78f, 0.95f), Mathf.Sqrt(day))
                : new Color(0.16f, 0.175f, 0.2f);
        }
    }
}
