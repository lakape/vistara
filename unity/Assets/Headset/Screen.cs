using UnityEngine;
using UnityEngine.UIElements;
using Vistara.App;

namespace Vistara.Headset
{
    /// A panel of the interface that hangs in the room and is used with a ray.
    public sealed class Screen : MonoBehaviour
    {
        public const float Width = 0.36f, Height = 0.45f;
        const int Pixels = 960;
        /// So many pixels are one of the style sheet.
        const float Scale = 2.4f;

        RenderTexture picture = null!;
        PanelSettings settings = null!;
        Material material = null!;
        bool pressed;
        Vector2 last;

        public VisualElement Root { get; private set; } = null!;

        public static Screen Create(PanelSettings like, StyleSheet style, AppAssets assets)
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "Screen";
            Destroy(quad.GetComponent<Collider>());
            quad.transform.localScale = new Vector3(Width, Height, 1);
            var screen = quad.AddComponent<Screen>();
            screen.picture = new RenderTexture(Pixels, Mathf.RoundToInt(Pixels * Height / Width), 24, RenderTextureFormat.ARGB32) { useMipMap = true, autoGenerateMips = true, anisoLevel = 4 };
            screen.settings = Instantiate(like);
            screen.settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            screen.settings.scale = Scale;
            screen.settings.targetTexture = screen.picture;
            (screen.settings.clearColor, screen.settings.colorClearValue) = (true, new Color(0.11f, 0.118f, 0.137f));
            var document = quad.AddComponent<UIDocument>();
            document.panelSettings = screen.settings;
            screen.Root = document.rootVisualElement;
            screen.Root.styleSheets.Add(style);
            screen.Root.AddToClassList("root");
            screen.Root.AddToClassList("headset");
            screen.material = new Material(assets.line) { mainTexture = screen.picture };
            screen.material.SetColor("_BaseColor", Color.white);
            screen.material.SetTexture("_BaseMap", screen.picture);
            var renderer = quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = screen.material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return screen;
        }

        void OnDestroy()
        {
            Destroy(picture);
            Destroy(settings);
            Destroy(material);
        }

        /// Where the ray meets the panel, in the units of the style sheet. While something is pressed the panel has no edge.
        public bool Hit(Ray ray, out float distance, out Vector2 at)
        {
            at = default;
            if (!new Plane(-transform.forward, transform.position).Raycast(ray, out distance) || Vector3.Dot(ray.direction, transform.forward) <= 0)
                return false;
            var local = transform.InverseTransformPoint(ray.GetPoint(distance));
            at = new Vector2(local.x + 0.5f, 0.5f - local.y) * new Vector2(picture.width, picture.height) / Scale;
            return pressed || (Mathf.Abs(local.x) <= 0.5f && Mathf.Abs(local.y) <= 0.5f);
        }

        public void Point(Vector2 at, bool press)
        {
            var kind = press == pressed ? EventType.MouseMove : press ? EventType.MouseDown : EventType.MouseUp;
            if (kind == EventType.MouseMove && at == last)
                return;
            var input = new Event { type = kind == EventType.MouseMove && press ? EventType.MouseDrag : kind, mousePosition = at, delta = at - last, button = 0, clickCount = kind == EventType.MouseMove ? 0 : 1 };
            (pressed, last) = (press, at);
            using EventBase made = kind switch
            {
                EventType.MouseDown => PointerDownEvent.GetPooled(input),
                EventType.MouseUp => PointerUpEvent.GetPooled(input),
                _ => PointerMoveEvent.GetPooled(input),
            };
            Root.panel.visualTree.SendEvent(made);
        }

        /// The ray has left the panel.
        public void Leave()
        {
            if (last.x < 0)
                return;
            Point(new Vector2(-1000, -1000), false);
        }
    }
}
