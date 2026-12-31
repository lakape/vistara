using System;
using System.Linq;
using UnityEngine.UIElements;
using Vistara.Core.Sync;

namespace Vistara.App
{
    /// The way to the Studio, for an app that follows it.
    public abstract class FollowerForms : Forms
    {
        readonly Follower app;
        /// The address of the Studio while it is being typed.
        string? typing;
        protected string? Typing => typing;

        protected FollowerForms(Follower app, bool hasKeyboard) : base(app, hasKeyboard) => this.app = app;

        /// What has to be done before there is a project. False if one is open.
        protected bool DrawWay()
        {
            if (typing != null && app.Pairing == null)
                DrawAddress(typing);
            else if (app.NeedsPairing)
                DrawPairing();
            else if (!app.IsOpen)
            {
                Title(Texts.Get("headset.looking"));
                panel.Add(new Label(Texts.Get("headset.looking.open")));
                AddAddress();
            }
            else
                return false;
            return true;
        }

        protected void AddPreparing(VisualElement to)
        {
            var (done, all) = app.Preparing;
            if (all > 0)
                to.Add(new Label(Texts.Get("headset.preparing", ("done", done.ToString(Texts.Culture)), ("count", all.ToString(Texts.Culture)))) { name = "preparing" });
        }

        protected Label DrawLink() => new Label(app.Link switch
        {
            LinkState.Connected => Texts.Get("headset.connected"),
            LinkState.NotPaired => Texts.Get("headset.removed"),
            LinkState.OtherVersion => Texts.Get("headset.other_version"),
            _ => Texts.Get("headset.alone", ("count", app.Waiting.ToString(Texts.Culture))),
        });

        void DrawPairing()
        {
            Title(Texts.Get("studio.connect"));
            var pairing = app.Pairing;
            if (pairing == null)
            {
                panel.Add(new Label(Texts.Get("headset.looking")));
                panel.Add(new Label(Texts.Get("headset.looking.pair")));
                AddAddress();
            }
            else
            {
                panel.Add(new Label(Texts.Get("studio.connect.compare")));
                var code = new Label(pairing.Code) { name = "code" };
                code.AddToClassList("code");
                panel.Add(code);
                if (pairing.State == PairingState.Comparing)
                {
                    Button(panel, "studio.connect.yes", () => pairing.Answer(true)).AddToClassList("main");
                    Button(panel, "studio.connect.no", () => pairing.Answer(false));
                }
                else
                    panel.Add(new Label(Texts.Get("headset.waiting")));
            }
            if (app.IsOpen)
                Button(panel, "scan.close", app.StopPairing);
        }

        protected void TypeAddress() => typing = app.Typed ?? "";

        void AddAddress()
        {
            if (app.Typed != null)
                panel.Add(new Label(Texts.Get("headset.looking.address", ("address", app.Typed))));
            Buttons(("headset.address", TypeAddress));
        }

        /// A number pad, as a headset has no keyboard.
        void DrawAddress(string address)
        {
            Title(Texts.Get("headset.address"));
            panel.Add(new Label(Texts.Get("headset.address.hint")));
            var shown = new Label(address == "" ? "…" : address) { name = "address" };
            shown.AddToClassList("address");
            panel.Add(shown);
            foreach (var line in new[] { "123", "456", "789", ".0:" })
            {
                var row = Add(panel, "keys");
                foreach (var key in line)
                    row.Add(new Button(() => typing = address.Length < 21 ? address + key : address) { name = "key" + key, text = key.ToString() });
            }
            Buttons(("headset.address.back", () => typing = address.Length > 0 ? address[..^1] : ""), ("scan.close", () => typing = null));
            var use = Button(panel, address == "" ? "headset.address.none" : "headset.address.use", () => (app.Typed, typing) = (address == "" ? null : address, null));
            use.AddToClassList("main");
            use.SetEnabled(address == "" ? app.Typed != null : IsAddress(address));
        }

        /// Four numbers, and a port if it is another one than usual.
        static bool IsAddress(string text)
        {
            try
            {
                var host = StudioLink.Split(text).Host.Split('.');
                return host.Length == 4 && host.All(n => byte.TryParse(n, out _));
            }
            catch (FormatException)
            {
                return false;
            }
        }
    }
}
