using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using Vistara.App;

namespace Vistara.Headset
{
    /// Hangs low in the picture and says whether the headset gets its pictures in time.
    public sealed class FrameRate
    {
        /// How long a late picture counts, in seconds.
        const float Memory = 10;

        readonly Sign sign;
        readonly Queue<(float Seconds, bool IsLate)> pictures = new Queue<(float, bool)>();
        float remembered, measured;
        int late, frames;
        string text = "";

        /// It is part of the head, or it would tremble when the head moves.
        public FrameRate(Camera eye, AppAssets assets) => sign = new Sign("Frame rate", eye.transform, assets, Sign.Plain(assets, new Color(0.11f, 0.118f, 0.137f)));

        /// Call it once for each picture.
        public void Update(Camera eye, bool isOn)
        {
            var seconds = Time.unscaledDeltaTime;
            // The headset was put down, or it has just been switched on.
            if (!isOn || seconds > 1)
            {
                pictures.Clear();
                (remembered, measured, late, frames, text) = (0, 0, 0, 0, "");
                sign.Hide();
                return;
            }
            Add(seconds, seconds > 1.5f / Wanted());
            (measured, frames) = (measured + seconds, frames + 1);
            if (measured >= 1)
            {
                var (rate, share, time) = (frames / measured, 100f * late / pictures.Count, measured / frames * 1000);
                text = Texts.Get("headset.speed.value", ("frames", rate.ToString("0", Texts.Culture)), ("late", share.ToString("0.0", Texts.Culture)), ("time", time.ToString("0.0", Texts.Culture)));
                Debug.Log(FormattableString.Invariant($"Speed: {rate:0.0} of {Wanted():0} frames per second, {share:0.0} % late, {time:0.0} ms"));
                (measured, frames) = (0, 0);
            }
            if (text != "")
                sign.Show(eye.transform.TransformPoint(0, -0.36f, 0.9f), text, eye, 3);
        }

        void Add(float seconds, bool isLate)
        {
            pictures.Enqueue((seconds, isLate));
            (remembered, late) = (remembered + seconds, late + (isLate ? 1 : 0));
            while (remembered > Memory)
            {
                var old = pictures.Dequeue();
                (remembered, late) = (remembered - old.Seconds, late - (old.IsLate ? 1 : 0));
            }
        }

        /// How many pictures the headset shows in a second.
        static float Wanted()
        {
            SubsystemManager.GetSubsystems(displays);
            foreach (var display in displays)
                if (display.running && display.TryGetDisplayRefreshRate(out var rate) && rate > 1)
                    return rate;
            return 72;
        }

        static readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();
    }
}