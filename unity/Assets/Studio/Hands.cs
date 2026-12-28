using System;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using Vistara.App;
using Vistara.Core;

namespace Vistara.Studio
{
    /// Mouse and keyboard, and the frame around what is selected.
    public sealed class Hands : MonoBehaviour
    {
        const float DragPixels = 4;

        StudioApp app = null!;
        Interface ui = null!;
        AppAssets assets = null!;
        GameObject frame = null!;
        MeshRenderer? marked;

        Vector2 pressedAt;
        bool pressed, moved;
        string? piece;
        Plane plane;
        Vector3 grabbed, from;

        public void Begin(StudioApp app, Interface ui, AppAssets assets)
        {
            (this.app, this.ui, this.assets) = (app, ui, assets);
            frame = new GameObject("Selection");
            var corners = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) - 0.5f, (i >> 1 & 1) - 0.5f, (i >> 2 & 1) - 0.5f)).ToArray();
            var mesh = new UnityEngine.Mesh { vertices = corners };
            mesh.SetIndices(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7 }, MeshTopology.Lines, 0);
            frame.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = frame.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = assets.line;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            frame.SetActive(false);
        }

        void Update()
        {
            if (app.IsOpen)
            {
                if (Mouse.current is { } mouse)
                    Point(mouse);
                if (Keyboard.current is { } keys && !ui.IsTyping)
                    Press(keys);
            }
            Mark();
        }

        void Point(Mouse mouse)
        {
            var at = mouse.position.ReadValue();
            var delta = mouse.delta.ReadValue();
            var overInterface = ui.Covers(at);
            if (mouse.leftButton.wasPressedThisFrame && !overInterface)
            {
                (pressed, moved, pressedAt, piece) = (true, false, at, null);
                if (Hit(at, out var hit) is { IsSurface: false } part && app.Project.Furniture.Any(f => f.Id == part.Id))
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
                    Choose(at);
            }
            if (overInterface)
                return;
            if (mouse.rightButton.isPressed)
                app.Rig.Turn(delta);
            if (mouse.middleButton.isPressed)
                app.Rig.Pan(delta);
            app.Rig.Zoom(Mathf.Clamp(mouse.scroll.ReadValue().y, -3, 3));
        }

        PartRef? Hit(Vector2 at, out RaycastHit hit) =>
            Physics.Raycast(app.Rig.Camera.ScreenPointToRay(at), out hit, 200) ? hit.collider.GetComponentInParent<PartRef>() : null;

        void Choose(Vector2 at)
        {
            var part = Hit(at, out _);
            app.Select(part == null ? null : new Selection(part.Id, part.IsSurface, part.Area, part.Wall));
        }

        void Grab(string id, Vector3 point)
        {
            piece = id;
            grabbed = point;
            from = app.Project.Furniture.First(f => f.Id == id).Position.ToUnity();
            plane = new Plane(Vector3.up, point);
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
                if (keys.zKey.wasPressedThisFrame && !keys.shiftKey.isPressed)
                    app.Undo();
                else if (keys.yKey.wasPressedThisFrame || keys.zKey.wasPressedThisFrame)
                    app.Redo();
                else if (keys.dKey.wasPressedThisFrame)
                    app.Duplicate();
                return;
            }
            if (keys.deleteKey.wasPressedThisFrame || keys.backspaceKey.wasPressedThisFrame)
                app.Delete();
            if (keys.escapeKey.wasPressedThisFrame)
            {
                if (app.HasPreview)
                {
                    app.Cancel();
                    (pressed, piece) = (false, null);
                }
                else
                    app.Select(null);
            }
            if (keys.fKey.wasPressedThisFrame)
                app.Rig.Walk(!app.Rig.Walks);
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

        void Rotate(float degrees)
        {
            if (app.SelectedFurniture is { } furniture)
                app.Do(app.Piece(furniture.Id, f => f with { Rotation = Turned(f.Rotation, degrees) }));
        }

        /// Clockwise seen from above.
        public static Rotation Turned(Rotation rotation, float degrees) =>
            (Quaternion.AngleAxis(degrees, Vector3.up) * rotation.ToUnity()).normalized.ToVistara();

        void Mark()
        {
            var selected = app.SelectedObject;
            var furniture = app.SelectedFurniture;
            frame.SetActive(selected != null && !app.Selected!.IsSurface);
            if (frame.activeSelf)
            {
                frame.transform.SetPositionAndRotation(selected!.transform.position, selected.transform.rotation);
                frame.transform.localScale = furniture != null ? furniture.Size.SizeToUnity() + Vector3.one * 0.01f : Vector3.one * 0.2f;
            }
            var surface = selected != null && app.Selected!.IsSurface ? selected.GetComponent<MeshRenderer>() : null;
            if (surface == marked)
                return;
            if (marked != null)
                marked.sharedMaterials = new[] { marked.sharedMaterials[0] };
            marked = surface;
            if (marked != null)
                marked.sharedMaterials = new[] { marked.sharedMaterial, assets.highlight };
        }
    }
}
