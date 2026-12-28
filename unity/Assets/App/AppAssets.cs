using UnityEngine;

namespace Vistara.App
{
    /// What the Studio and the headset both draw with. Setup makes the only one.
    public sealed class AppAssets : ScriptableObject
    {
        public UnityEngine.Material surface = null!;
        public UnityEngine.Material glass = null!;
        public UnityEngine.Material bulb = null!;
        public UnityEngine.Material highlight = null!;
        public UnityEngine.Material line = null!;
        public TextAsset english = null!;
        public TextAsset german = null!;
    }
}
