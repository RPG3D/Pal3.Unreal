namespace Pal4.Core.Formats
{
    public readonly struct Vec3f
    {
        public Vec3f(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public float X { get; }
        public float Y { get; }
        public float Z { get; }

        public override string ToString() => $"({X:0.##}, {Y:0.##}, {Z:0.##})";
    }
}
