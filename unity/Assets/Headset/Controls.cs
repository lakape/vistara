using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Utilities;
using UnityEngine.InputSystem.XR;

namespace Vistara.Headset
{
    /// One controller. Position and rotation are where it points from, in the space the headset measures in.
    public struct Hand
    {
        public bool IsTracked;
        public Vector3 Position;
        public Quaternion Rotation;
        public float Trigger, Grip;
        public Vector2 Stick;
        /// The lower button, A or X, and the upper one, B or Y.
        public bool Lower, Upper;
    }

    /// What the headset and its controllers do right now. All names come from OpenXR, none from a vendor.
    public sealed class Controls
    {
        public bool HasHead;
        public Vector3 HeadPosition;
        public Quaternion HeadRotation = Quaternion.identity;
        public Hand Left, Right;

        /// Takes the place of real devices in tests.
        public static Controls? Pretended { get; set; }

        public static Controls Read()
        {
            if (Pretended != null)
                return Pretended;
            var now = new Controls { Left = Read(CommonUsages.LeftHand), Right = Read(CommonUsages.RightHand) };
            if (InputSystem.GetDevice<XRHMD>() is { } head)
                (now.HasHead, now.HeadPosition, now.HeadRotation) = (head.isTracked.isPressed, head.centerEyePosition.ReadValue(), head.centerEyeRotation.ReadValue());
            return now;
        }

        static Hand Read(InternedString side)
        {
            var hand = new Hand { Rotation = Quaternion.identity };
            if (!(InputSystem.GetDevice<XRController>(side) is { } device))
                return hand;
            hand.IsTracked = device.isTracked.isPressed;
            hand.Position = (device.TryGetChildControl<Vector3Control>("pointerPosition") ?? device.devicePosition).ReadValue();
            hand.Rotation = (device.TryGetChildControl<QuaternionControl>("pointerRotation") ?? device.deviceRotation).ReadValue();
            hand.Trigger = device.TryGetChildControl<AxisControl>("trigger")?.ReadValue() ?? 0;
            hand.Grip = device.TryGetChildControl<AxisControl>("grip")?.ReadValue() ?? 0;
            hand.Stick = (device.TryGetChildControl<Vector2Control>("thumbstick") ?? device.TryGetChildControl<Vector2Control>("primary2DAxis"))?.ReadValue() ?? Vector2.zero;
            hand.Lower = device.TryGetChildControl<ButtonControl>("primaryButton")?.isPressed ?? false;
            hand.Upper = device.TryGetChildControl<ButtonControl>("secondaryButton")?.isPressed ?? false;
            return hand;
        }
    }
}
