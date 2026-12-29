using UnityEngine;

namespace Vistara.App
{
    /// What the Studio and the headset both draw with. Setup makes the only one.
    public sealed class AppAssets : ScriptableObject
    {
        public UnityEngine.Material surface = null!;
        /// The same with a normal map, with holes, and with both. A player only has the kinds of a shader that its materials use.
        public UnityEngine.Material relief = null!, cut = null!, cutRelief = null!;
        public UnityEngine.Material glass = null!;
        public UnityEngine.Material bulb = null!;
        public UnityEngine.Material highlight = null!;
        public UnityEngine.Material line = null!;
        public UnityEngine.Material letters = null!;
        public TextAsset english = null!;
        public TextAsset german = null!;
    }
}
