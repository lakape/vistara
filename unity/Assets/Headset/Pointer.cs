using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using Vistara.App;
using Vistara.Core;

namespace Vistara.Headset
{
    /// One hand: a ray that chooses and uses the panel, a grip that carries furniture, and the arc to jump to another place.
    public sealed class Pointer
    {
        const float Reach = 12;
        /// Nearer than this, a piece follows the hand. Farther away it slides over the floor to where the hand points.
        const float Near = 1.2f;
        /// A piece leaves the floor only when it is really lifted.
        const float LiftFree = 0.15f;

        readonly Workbench work;
        readonly Body body;
        readonly Transform hand;
        readonly LineRenderer line;
        readonly Transform spot;
        readonly AppAssets assets;

        bool trigger, grip, aims, canJump;
        Vector3 target;

        string? piece;
        bool isNear;
        float distance, turned, handTurn;
        Vector3 grabbed, offset;

        public bool Carries => piece != null;
        public bool Aims => aims;

        public Pointer(Workbench work, Body body, Transform hand, AppAssets assets)
        {
            (this.work, this.body, this.hand, this.assets) = (work, body, hand, assets);
            line = new GameObject("Ray").AddComponent<LineRenderer>();
            line.transform.SetParent(hand, false);
            (line.useWorldSpace, line.startWidth, line.endWidth, line.numCapVertices) = (true, 0.004f, 0.002f, 2);
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.sharedMaterial = assets.line;
            spot = GameObject.CreatePrimitive(PrimitiveType.Cylinder).transform;
            spot.name = "Spot";
            Object.Destroy(spot.GetComponent<Collider>());
            spot.localScale = new Vector3(0.4f, 0.004f, 0.4f);
            var renderer = spot.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = assets.line;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            spot.gameObject.SetActive(false);
        }

        public Ray Ray => new Ray(hand.position, hand.forward);

        /// Screen is null while there is none, or while it hangs at this hand. A hand waits while the other one carries something.
        public void Update(Hand now, Screen? screen, bool canTeleport, bool waits, float seconds)
        {
            var (pulled, held) = (now.Trigger > (trigger ? 0.4f : 0.6f), now.Grip > (grip ? 0.4f : 0.6f));
            var (pulls, grips) = (pulled && !trigger, held && !grip);
            (trigger, grip) = (pulled, held);
            line.enabled = now.IsTracked;
            if (!now.IsTracked)
            {
                Drop();
                screen?.Leave();
                spot.gameObject.SetActive(aims = false);
                return;
            }

            if (piece != null)
            {
                if (held)
                    Carry(now.Stick, seconds);
                else
                    Drop();
                Straight(piece != null ? Vector3.Distance(hand.position, grabbed) : 1);
                return;
            }

            if (screen != null && !aims && !waits && screen.Hit(Ray, out var far, out var at))
            {
                screen.Point(at, pulled);
                if (Mathf.Abs(now.Stick.y) > 0.2f && screen.Root.Q<ScrollView>() is { } list)
                    list.scrollOffset -= Vector2.up * (now.Stick.y * 700 * seconds);
                Straight(far);
                return;
            }
            screen?.Leave();

            if (canTeleport && Jump(now.Stick))
                return;

            var hits = Physics.Raycast(Ray, out var hit, Reach);
            Straight(hits ? hit.distance : Reach);
            if (waits)
                return;
            var part = hits ? hit.collider.GetComponentInParent<PartRef>() : null;
            if (work.Tape.IsOn && hits)
            {
                work.Tape.Aim(hit, this);
                if (pulls)
                    work.Tape.Press(hit, this);
            }
            else if (pulls && !work.Tape.IsOn)
                work.Choose(Ray, hits ? hit : (RaycastHit?)null);
            if (grips && part is { IsSurface: false } && work.Project.Furniture.FirstOrDefault(f => f.Id == part.Id) is { } furniture)
                Grab(furniture, hit);
        }

        void Straight(float length)
        {
            line.positionCount = 2;
            line.SetPosition(0, hand.position);
            line.SetPosition(1, Ray.GetPoint(length));
        }

        // Carrying

        void Grab(Furniture furniture, RaycastHit hit)
        {
            work.Select(new Selection(furniture.Id));
            (piece, distance, isNear, grabbed) = (furniture.Id, hit.distance, hit.distance < Near, hit.point);
            offset = furniture.Position.ToUnity() - hit.point;
            (turned, handTurn) = (0, hand.eulerAngles.y);
            first = (furniture.Position.ToUnity(), furniture.Rotation, hit.point.y);
        }

        (Vector3 Position, Rotation Rotation, float Height) first;

        void Carry(Vector2 stick, float seconds)
        {
            if (Mathf.Abs(stick.x) > 0.3f)
                turned += stick.x * 90 * seconds;
            var turn = turned;
            Vector3 to;
            if (isNear)
            {
                if (Mathf.Abs(stick.y) > 0.3f)
                    distance = Mathf.Clamp(distance + stick.y * seconds, 0.1f, Near * 2);
                turn += Mathf.DeltaAngle(handTurn, hand.eulerAngles.y);
                to = Ray.GetPoint(distance);
            }
            else if (new Plane(Vector3.up, Vector3.up * first.Height).Raycast(Ray, out var far) && far < Reach)
                to = Ray.GetPoint(far);
            else
                // Above the horizon there is no such place.
                to = grabbed;
            grabbed = to;
            var place = to + Quaternion.AngleAxis(turn, Vector3.up) * offset;
            var lifted = place.y - first.Position.y;
            place.y = first.Position.y + (isNear ? Mathf.Sign(lifted) * Mathf.Max(0, Mathf.Abs(lifted) - LiftFree) : 0);
            work.Preview(work.Piece(piece!, f => f with { Position = place.ToVistara(), Rotation = Workbench.Turned(first.Rotation, turn) }));
        }

        void Drop()
        {
            if (piece == null)
                return;
            piece = null;
            work.Commit();
        }

        // Jumping

        /// Push the stick forward to aim, let go to jump.
        bool Jump(Vector2 stick)
        {
            if (!aims && (stick.y < 0.7f || Mathf.Abs(stick.x) > 0.5f))
                return false;
            if (stick.magnitude < 0.4f)
            {
                if (canJump)
                    body.StandAt(target);
                spot.gameObject.SetActive(aims = false);
                return false;
            }
            aims = true;
            Arc();
            return true;
        }

        void Arc()
        {
            const int Most = 40;
            const float Step = 0.04f;
            var (at, speed) = (hand.position, hand.forward * 6);
            canJump = false;
            line.positionCount = Most + 1;
            line.SetPosition(0, at);
            var count = 1;
            while (count <= Most)
            {
                var next = at + speed * Step;
                speed += Physics.gravity * Step;
                if (Physics.Linecast(at, next, out var hit))
                {
                    line.SetPosition(count++, hit.point);
                    // Only on a floor or a step, and where a person fits. The next step is no obstacle.
                    var part = hit.collider.GetComponentInParent<PartRef>();
                    var isStep = part != null && hit.normal.y > 0.9f && work.Project.Furniture.Any(f => f.Id == part.Id && f.Stairs != null);
                    canJump = (isStep || part is { IsSurface: true, Area: PaintArea.Floor })
                        && !Physics.CheckCapsule(hit.point + Vector3.up * 0.3f, hit.point + Vector3.up * 1.5f, Feet.Radius, isStep ? Physics.DefaultRaycastLayers & ~(1 << ProjectView.Passable) : Physics.DefaultRaycastLayers);
                    target = hit.point;
                    break;
                }
                line.SetPosition(count++, at = next);
            }
            line.positionCount = count;
            spot.gameObject.SetActive(canJump);
            spot.position = target + Vector3.up * 0.005f;
        }
    }
}
