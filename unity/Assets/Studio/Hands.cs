using System;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using Vistara.App;
using Vistara.Core;

namespace Vistara.Studio
{
    /// Mouse and keyboard.
    public sealed class Hands : MonoBehaviour
    {
        const float DragPixels = 4;

        StudioApp app = null!;
        Interface ui = null!;
        Marker marker = null!;

        Vector2 pressedAt;
        bool pressed, moved;
        string? piece;
        Plane plane;
        Vector3 grabbed, from;

        public void Begin(StudioApp app, Interface ui, AppAssets assets)
        {
            (this.app, this.ui, marker) = (app, ui, new Marker(app, assets));
        }

        void Update()
        {
            if (app.IsOpen)
            {
                if (Mouse.current is { } mouse && app.Table.IsOn)
                    app.Table.Point(mouse, ui.Covers(mouse.position.ReadValue()), Keyboard.current?.shiftKey.isPressed == true);
                else if (Mouse.current != null)
                    Point(Mouse.current);
                if (Keyboard.current is { } keys && !ui.IsTyping)
                    Press(keys);
            }
            marker.Update();
        }

        void Point(Mouse mouse)
        {
            var at = mouse.position.ReadValue();
            var delta = mouse.delta.ReadValue();
            var overInterface = ui.Covers(at);
            if (mouse.leftButton.wasPressedThisFrame && !overInterface)
            {
                ui.Leave();
                (pressed, moved, pressedAt, piece) = (true, false, at, null);
                if (!app.Tape.IsOn && !app.Places && app.SelectedFurniture is { Source: FurnitureSource.Outside } outside)
                    // Nobody can touch it, so it moves wherever the mouse is. The right button still turns the view.
                    GrabGround(outside, at);
                else if (!app.Tape.IsOn && !app.Places && !app.ShowsReal && Hit(at, out var hit) is { IsSurface: false } part && app.Project.Furniture.Any(f => f.Id == part.Id))
                    Grab(part.Id, hit.point);
            }
            if (pressed && mouse.leftButton.isPressed)
            {
                moved |= Vector2.Distance(at, pressedAt) > DragPixels;
                if (moved && piece != null)
                    Move(at);
                else if (moved)
                    app.Rig.Turn(delta);
            }
            if (pressed && mouse.leftButton.wasReleasedThisFrame)
            {
                pressed = false;
                if (moved && piece != null)
                    app.Commit();
                else if (!moved)
                    Click(at);
            }
            if (overInterface)
                return;
            if (app.Tape.IsOn && Hit(at, out var end) != null)
                app.Tape.Aim(end, this);
            if (mouse.rightButton.isPressed)
                app.Rig.Turn(delta);
            if (mouse.middleButton.isPressed)
                app.Rig.Pan(delta);
            app.Rig.Zoom(Mathf.Clamp(mouse.scroll.ReadValue().y, -3, 3));
        }

        PartRef? Hit(Vector2 at, out RaycastHit hit) =>
            Physics.Raycast(app.Rig.Camera.ScreenPointToRay(at), out hit, 200) ? hit.collider.GetComponentInParent<PartRef>() : null;

        void Click(Vector2 at)
        {
            var hits = Hit(at, out var hit) != null;
            if (!app.Tape.IsOn && app.ShowsReal)
                // Whoever wants to touch something first goes back to what can be changed.
                return;
            if (!app.Tape.IsOn)
                app.Choose(app.Rig.Camera.ScreenPointToRay(at), hits ? hit : (RaycastHit?)null);
            else if (hits)
                app.Tape.Press(hit, this);
        }

        void Grab(string id, Vector3 point)
        {
            piece = id;
            grabbed = point;
            from = app.Project.Furniture.First(f => f.Id == id).Position.ToUnity();
            plane = new Plane(Vector3.up, point);
        }

        void GrabGround(Furniture outside, Vector2 at)
        {
            var ray = app.Rig.Camera.ScreenPointToRay(at);
            if (new Plane(Vector3.up, Vector3.zero).Raycast(ray, out var far) && far <= 60)
                Grab(outside.Id, ray.GetPoint(far));
        }

        void Move(Vector2 at)
        {
            var ray = app.Rig.Camera.ScreenPointToRay(at);
            // Near the horizon a pixel would be many metres.
            if (!plane.Raycast(ray, out var far) || far > 60)
                return;
            if (app.Selected?.Id != piece)
                app.Select(new Selection(piece!));
            var to = (from + ray.GetPoint(far) - grabbed).ToVistara();
            app.Preview(app.Piece(piece!, f => f with { Position = new Vec3(to.X, f.Position.Y, to.Z) }));
        }

        void Press(Keyboard keys)
        {
            var control = keys.ctrlKey.isPressed || keys.leftCommandKey.isPressed || keys.rightCommandKey.isPressed;
            if (control)
            {
                if (Pressed(keys, "z") && !keys.shiftKey.isPressed)
                    app.Undo();
                else if (Pressed(keys, "y") || Pressed(keys, "z"))
                    app.Redo();
                else if (Pressed(keys, "d"))
                    app.Duplicate();
                return;
            }
            if (app.Table.IsOn && keys.enterKey.wasPressedThisFrame && app.Table.Corners > 2)
                app.Table.CloseRoom();
            if (keys.backspaceKey.wasPressedThisFrame && app.Table.StepBack())
                return;
            if (keys.deleteKey.wasPressedThisFrame || keys.backspaceKey.wasPressedThisFrame)
                app.Delete();
            if (keys.escapeKey.wasPressedThisFrame)
            {
                if (app.Table.IsOn)
                    app.Table.Escape();
                else if (app.HasPreview)
                {
                    app.Cancel();
                    (pressed, piece) = (false, null);
                }
                else if (app.Tape.IsOn || app.Places)
                    app.Measure(false);
                else
                    app.Select(null);
            }
            if (Pressed(keys, "m"))
                app.Measure(!app.Tape.IsOn);
            if (Pressed(keys, "n") && !app.Table.IsOn)
                app.PlaceNote(!app.PlacesNote);
            if (Pressed(keys, "f"))
                app.Show(app.Rig.Walks ? StudioView.Overview : StudioView.Walk);
            if (keys.qKey.wasPressedThisFrame)
                Rotate(-15);
            if (keys.eKey.wasPressedThisFrame)
                Rotate(15);

            var way = new Vector2(
                (keys.dKey.isPressed || keys.rightArrowKey.isPressed ? 1 : 0) - (keys.aKey.isPressed || keys.leftArrowKey.isPressed ? 1 : 0),
                (keys.wKey.isPressed || keys.upArrowKey.isPressed ? 1 : 0) - (keys.sKey.isPressed || keys.downArrowKey.isPressed ? 1 : 0));
            if (way != Vector2.zero)
                app.Rig.Step(way.normalized, keys.shiftKey.isPressed, Time.deltaTime);
        }

        /// The key with this letter on it. The keys of the input system are places, and Z and Y change theirs on a German keyboard.
        static bool Pressed(Keyboard keys, string letter) => keys.FindKeyOnCurrentKeyboardLayout(letter)?.wasPressedThisFrame == true;

        void Rotate(float degrees)
        {
            if (app.SelectedFurniture is { } furniture)
                app.Do(app.Piece(furniture.Id, f => f with { Rotation = Workbench.Turned(f.Rotation, degrees) }));
        }
    }
}
