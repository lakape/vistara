using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem.EnhancedTouch;
using Vistara.App;
using Vistara.Core;
using Touch = UnityEngine.InputSystem.EnhancedTouch.Touch;

namespace Vistara.Phone
{
    /// One finger chooses, moves the chosen piece or looks around. Two move the picture and zoom.
    public sealed class Fingers : MonoBehaviour
    {
        /// A finger that moves less than this is a tap.
        const float Tap = 10;

        PhoneApp app = null!;
        PhonePanel ui = null!;
        /// Pixels for one unit of the interface.
        float scale;

        /// Fingers that came down on a button or a panel.
        readonly HashSet<int> covered = new HashSet<int>();
        bool moved, several;
        string? piece;
        Plane plane;
        Vector3 grabbed, from;

        public void Begin(PhoneApp app, PhonePanel ui, float scale) => (this.app, this.ui, this.scale) = (app, ui, scale);

        void OnEnable() => EnhancedTouchSupport.Enable();
        void OnDisable() => EnhancedTouchSupport.Disable();

        void Update()
        {
            foreach (var touch in Touch.activeTouches.Where(t => t.began && (!app.IsOpen || ui.Covers(t.screenPosition))))
                covered.Add(touch.touchId);
            var free = Touch.activeTouches.Where(t => !covered.Contains(t.touchId)).ToArray();
            foreach (var touch in Touch.activeTouches.Where(t => t.ended))
                covered.Remove(touch.touchId);
            if (free.Length == 0)
            {
                Drop();
                (moved, several) = (false, false);
            }
            else if (!app.IsOpen)
                return;
            else if (free.Length > 1)
            {
                Drop();
                several = true;
                Pinch(free[0], free[1]);
            }
            else if (!several)
                Point(free[0]);
        }

        void Point(Touch touch)
        {
            var at = touch.screenPosition;
            if (touch.began)
            {
                moved = false;
                // Only the chosen piece: a finger that looks around lies on furniture all the time.
                if (!app.Tape.IsOn && !app.PlacesNote && app.SelectedFurniture is { } chosen && Hit(at, out var hit) is { IsSurface: false } part && part.Id == chosen.Id)
                    (piece, grabbed, from, plane) = (chosen.Id, hit.point, chosen.Position.ToUnity(), new Plane(Vector3.up, hit.point));
            }
            if (!moved && Vector2.Distance(at, touch.startScreenPosition) > Tap * scale)
                moved = true;
            else if (moved && piece != null)
                Move(at);
            else if (moved)
                app.Rig.Turn(touch.delta / scale * 1.3f);
            if (!touch.ended)
                return;
            if (!moved)
                Choose(at);
            Drop();
        }

        void Drop()
        {
            if (piece != null)
                app.Commit();
            piece = null;
        }

        void Pinch(Touch a, Touch b)
        {
            app.Rig.Pan((a.delta + b.delta) / 2 / scale);
            var (before, now) = (Vector2.Distance(a.screenPosition - a.delta, b.screenPosition - b.delta), Vector2.Distance(a.screenPosition, b.screenPosition));
            if (before > 1 && now > 1)
                app.Rig.Zoom(Mathf.Log(now / before) / 0.128f);
        }

        PartRef? Hit(Vector2 at, out RaycastHit hit) =>
            Physics.Raycast(app.Rig.Camera.ScreenPointToRay(at), out hit, 200) ? hit.collider.GetComponentInParent<PartRef>() : null;

        void Choose(Vector2 at)
        {
            var hits = Hit(at, out var hit) != null;
            if (!app.Tape.IsOn)
                app.Choose(app.Rig.Camera.ScreenPointToRay(at), hits ? hit : (RaycastHit?)null);
            else if (hits)
                app.Tape.Press(hit, this);
        }

        void Move(Vector2 at)
        {
            var ray = app.Rig.Camera.ScreenPointToRay(at);
            // Near the horizon a pixel would be many metres.
            if (!plane.Raycast(ray, out var far) || far > 60)
                return;
            var to = (from + ray.GetPoint(far) - grabbed).ToVistara();
            app.Preview(app.Piece(piece!, f => f with { Position = new Vec3(to.X, f.Position.Y, to.Z) }));
        }
    }
}
