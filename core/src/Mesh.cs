namespace Vistara.Core
{
    /// Triangles in metres, counter-clockwise from the front, as in glTF.
    public sealed class Mesh
    {
        public Mesh(float[] positions, int[] triangles, float[]? uvs = null, byte[]? classes = null) =>
            (Positions, Triangles, Uvs, Classes) = (positions, triangles, uvs, classes);

        /// x, y, z of each vertex.
        public float[] Positions { get; }
        /// 3 vertices per triangle.
        public int[] Triangles { get; }
        /// u, v of each vertex, from the upper left corner of the texture.
        public float[]? Uvs { get; }
        /// One per triangle, the classes of mesh.ply.
        public byte[]? Classes { get; }
    }
}
