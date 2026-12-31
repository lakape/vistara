using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Vistara.Core;

namespace Vistara.App
{
    /// The camera: around the home from outside, or through it on foot.
    public sealed class Rig : MonoBehaviour
    {
        /// The right side is positive x of the home, the lower side positive z.
        public static readonly Quaternion Down = Quaternion.Euler(90, 180, 0);
        static readonly float HalfHeight = Mathf.Tan(20 * Mathf.Deg2Rad);

        Camera eye = null!;
        CharacterController body = null!;
        Feet feet = null!;
        Workbench app = null!;
        Vector3 target;
        float distance = 10, yaw = 35, pitch = 50;
        Quaternion look = Quaternion.identity;
        /// Fills the picture until the user moves it.
        Plan? fit;
        Bounds? whole;
        /// The eyes come after the feet on stairs, so that each step is no jump.
        float behind;

        public Camera Camera => eye;
        public bool Walks { get; private set; }
        /// Straight from above and without perspective, the way a floor plan is drawn.
        public bool IsFlat { get; private set; }
        public EyeHeight Height { get; set; }
        /// What the scan did not see is a hole, and the sky in it would dazzle.
        public bool ShowsScan { get; set; }

        float EyeLevel => Height switch { EyeHeight.Sitting => 1.2f, EyeHeight.Child => 1, _ => 1.65f };

        public static Rig Create(Workbench app)
        {
            var rig = new GameObject("Rig").AddComponent<Rig>();
            rig.app = app;
            // Rays of the tape measure go through the user.
            rig.gameObject.layer = LayerMask.NameToLayer("Ignore Raycast");
            rig.body = rig.gameObject.AddComponent<CharacterController>();
            (rig.body.height, rig.body.enabled) = (1.5f, false);
            rig.feet = new Feet(rig.body);
            rig.eye = new GameObject("Eye") { tag = "MainCamera" }.AddComponent<Camera>();
            rig.eye.nearClipPlane = 0.05f;
            rig.eye.farClipPlane = 200;
            rig.eye.clearFlags = CameraClearFlags.SolidColor;
            rig.eye.gameObject.AddComponent<AudioListener>();
            var data = rig.eye.gameObject.AddComponent<UniversalAdditionalCameraData>();
            (data.renderPostProcessing, data.antialiasing) = (true, AntialiasingMode.None);
            rig.Place();
            // Bright light is rolled off, not cut off.
            var curve = ScriptableObject.CreateInstance<VolumeProfile>();
            curve.Add<Tonemapping>(true).mode.value = TonemappingMode.Neutral;
            var volume = new GameObject("Look").AddComponent<Volume>();
            (volume.isGlobal, volume.sharedProfile) = (true, curve);
            return rig;
        }

        /// Shows the whole home.
        public void Frame(Project project)
        {
            (Walks, IsFlat, fit) = (false, false, null);
            body.enabled = false;
            var corners = project.Rooms.SelectMany(r => r.Floor.Select(c => c.ToUnity(r.Level))).ToArray();
            if (corners.Length == 0)
                corners = project.Furniture.Select(f => f.Position.ToUnity()).DefaultIfEmpty(Vector3.zero).ToArray();
            var bounds = new Bounds(corners[0], Vector3.zero);
            foreach (var corner in corners)
                bounds.Encapsulate(corner);
            target = bounds.center + Vector3.up * 0.8f;
            (whole, distance) = (bounds, FarFrom(bounds, eye.aspect));
            (yaw, pitch) = (35, 50);
            Place();
        }

        /// The ball around the home fits into the narrower side of the picture.
        public static float FarFrom(Bounds bounds, float aspect) =>
            Mathf.Max(4, (bounds.size.magnitude / 2 + 0.6f) / Mathf.Sin(Mathf.Atan(HalfHeight * Mathf.Min(1, aspect))));

        /// What is seen through a window.
        public static Color Sky(Project project) =>
            Color.Lerp(new Color(0.02f, 0.03f, 0.07f), new Color(0.62f, 0.78f, 0.95f), new LightLevels(project).Sky);

        /// Outside of a home there is nothing to see, so it is calm.
        public static readonly Color Calm = new Color(0.16f, 0.175f, 0.2f);

        public void Lay(Plan plan)
        {
            (Walks, IsFlat, fit, whole) = (false, true, plan, null);
            body.enabled = false;
            Fit();
        }

        /// The same place on another storey.
        public void Raise(Plan plan)
        {
            target.y = (float)plan.Level;
            fit = fit != null ? plan : null;
            Place();
        }

        void Fit()
        {
            var plan = fit!;
            target = new Vec2(plan.Corner.X + plan.Size.X / 2, plan.Corner.Y + plan.Size.Y / 2).ToUnity(plan.Level);
            distance = Mathf.Max((float)plan.Size.Y, (float)plan.Size.X / eye.aspect) * 0.53f / HalfHeight;
            Place();
        }

        /// The home got another scale, seen from the same place in it.
        public void Scale(float by)
        {
            (target, distance, fit, whole) = (target * by, distance * by, null, null);
            if (Walks)
            {
                body.enabled = false;
                transform.position *= by;
                body.enabled = true;
            }
            Place();
        }

        /// Near enough to see one piece and what is around it.
        public void LookAt(Vector3 place)
        {
            whole = null;
            if (Walks)
                look = Quaternion.LookRotation(place + Vector3.up * 0.5f - eye.transform.position);
            else
                (target, distance) = (place, Mathf.Min(distance, 6));
            Place();
        }

        /// Where the user stands, or what is in the middle of the picture.
        public Vector3 Spot => Walks ? transform.position : target;

        public Room? RoomInView() => Walks && Storeys.RoomAt(app.Project, transform.position.ToVistara()) is { } room ? room : app.RoomOn(app.Storey, Spot) ?? app.Project.Rooms.FirstOrDefault();

        public void StandIn(Room room)
        {
            (body.enabled, behind) = (false, 0);
            transform.position = RoomMesh.FreeSpot(room);
            body.enabled = true;
            Place();
        }

        /// Starts at a free place in the room the camera looks at.
        public void Walk(bool on)
        {
            if (on == Walks)
                return;
            whole = null;
            if (!on)
            {
                (target, yaw) = (transform.position + Vector3.up * 0.8f, look.eulerAngles.y);
                Walks = body.enabled = false;
                Place();
                return;
            }
            if (!(RoomInView() is { } room))
                return;
            transform.position = RoomMesh.FreeSpot(room);
            look = Quaternion.Euler(0, FreeView(), 0);
            Walks = body.enabled = true;
            Place();
        }

        /// Where most of the room can be seen, not the wall in front of the nose.
        float FreeView()
        {
            var from = transform.position + Vector3.up * EyeLevel;
            float Far(float turn) => Physics.Raycast(from, Quaternion.Euler(0, turn, 0) * Vector3.forward, out var hit, 30) ? hit.distance : 30;
            return Enumerable.Range(0, 24).Select(i => i * 15f).OrderByDescending(t => Mathf.Min(Far(t - 15), Far(t), Far(t + 15))).First();
        }

        /// Outside every direction can be reached, also from below, but the home never stands on its head.
        public void Turn(Vector2 pixels)
        {
            if (IsFlat)
                return;
            var speed = Walks ? 0.15f : 0.3f;
            yaw += pixels.x * speed * (Walks ? -1 : 1);
            pitch -= pixels.y * speed * (Walks ? -1 : 1);
            if (!Walks)
                pitch = Mathf.Clamp(pitch, -90, 90);
            else
            {
                var angles = look.eulerAngles;
                var up = Mathf.Clamp(Mathf.DeltaAngle(0, angles.x) + pixels.y * speed, -80, 80);
                look = Quaternion.Euler(up, angles.y - pixels.x * speed, 0);
            }
            Place();
        }

        /// Shows the home from one side, or looks the same way inside of it.
        public void LookFrom(Vector3 side)
        {
            if (IsFlat)
                return;
            var up = Mathf.Asin(side.y) * Mathf.Rad2Deg;
            // From above it lies the way it does on a plan, and from below x stays on the right.
            var turn = side.y == 0 ? Quaternion.LookRotation(-side).eulerAngles.y : Walks && side.y < 0 ? look.eulerAngles.y : 180;
            if (Walks)
                look = Quaternion.Euler(Mathf.Clamp(up, -80, 80), turn, 0);
            else
                (yaw, pitch) = (turn, up);
            Place();
        }

        public void Pan(Vector2 pixels)
        {
            if (Walks)
                return;
            (fit, whole) = pixels == Vector2.zero ? (fit, whole) : (null, null);
            if (IsFlat)
            {
                target -= Down * pixels * (eye.orthographicSize * 2 / eye.pixelHeight);
                Place();
                return;
            }
            var forward = Quaternion.Euler(0, yaw, 0);
            target -= forward * new Vector3(pixels.x, 0, pixels.y) * (distance * 0.0012f);
            Place();
        }

        /// What is below the pointer stays there on a plan.
        public void Zoom(float steps, Vector2? pointer = null)
        {
            if (Walks || steps == 0)
                return;
            var before = distance;
            distance = Mathf.Clamp(distance * Mathf.Pow(0.88f, steps), 1, IsFlat ? 180 : 80);
            if (IsFlat && pointer is { } at)
                target += (target - Vector3.Scale(eye.ScreenPointToRay(at).origin, new Vector3(1, 0, 1)) - Vector3.up * target.y) * (distance / before - 1);
            (fit, whole) = (null, null);
            Place();
        }

        /// X to the right, Y forwards, at most 1.
        public void Step(Vector2 direction, bool fast, float seconds)
        {
            if (!Walks)
            {
                Pan(-direction * (900 * seconds));
                return;
            }
            // 1.3 m/s is a normal walk.
            var move = Quaternion.Euler(0, look.eulerAngles.y, 0) * new Vector3(direction.x, 0, direction.y) * ((fast ? 3f : 1.3f) * seconds);
            // Along the side of the stairs, if not into it.
            if (!Go(move, seconds) && !Go(Vector3.right * move.x, seconds))
                Go(Vector3.forward * move.z, seconds);
            Place();
        }

        bool Go(Vector3 move, float seconds)
        {
            var from = transform.position;
            feet.Move(move, seconds);
            var to = transform.position;
            var ground = Stairs.Ground(app.Project, from.ToVistara(), to.ToVistara());
            body.enabled = false;
            transform.position = ground is { } y ? new Vector3(to.x, (float)y, to.z) : from;
            body.enabled = true;
            behind = Mathf.Clamp(behind + from.y - transform.position.y, -(float)Stairs.Step, (float)Stairs.Step);
            return ground != null;
        }

        public void Place()
        {
            if (Walks)
            {
                eye.orthographic = false;
                (body.height, body.center) = (EyeLevel, Vector3.up * (EyeLevel / 2 + 0.05f));
                eye.transform.SetPositionAndRotation(transform.position + Vector3.up * (EyeLevel + behind), look);
                eye.fieldOfView = 70;
                return;
            }
            (eye.orthographic, eye.orthographicSize) = (IsFlat, distance * HalfHeight);
            eye.GetComponent<UniversalAdditionalCameraData>().renderPostProcessing = !IsFlat;
            var turn = IsFlat ? Down : Quaternion.Euler(pitch, yaw, 0);
            eye.transform.SetPositionAndRotation(target - turn * Vector3.forward * distance, turn);
            eye.fieldOfView = 40;
        }

        void LateUpdate()
        {
            if (fit != null)
                Fit();
            if (behind != 0)
            {
                behind = Mathf.Abs(behind) < 0.001f ? 0 : behind * Mathf.Exp(-9 * Time.deltaTime);
                Place();
            }
            if (whole is { } home && !Mathf.Approximately(distance, FarFrom(home, eye.aspect)))
            {
                distance = FarFrom(home, eye.aspect);
                Place();
            }
            eye.backgroundColor = Walks && !ShowsScan ? Sky(app.Project) : Calm;
        }
    }
}
