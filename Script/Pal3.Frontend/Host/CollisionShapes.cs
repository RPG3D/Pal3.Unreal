namespace Pal3.Presentation
{
    public struct Bounds
    {
        public Vector3 center, extents, size, min, max;
        public Bounds(Vector3 c, Vector3 s)
        {
            center = c; size = s; extents = s * 0.5f; min = c - extents; max = c + extents;
        }
        public void Encapsulate(Bounds b)
        {
            Vector3 nmin = new(Math.Min(min.X, b.min.X), Math.Min(min.Y, b.min.Y), Math.Min(min.Z, b.min.Z));
            Vector3 nmax = new(Math.Max(max.X, b.max.X), Math.Max(max.Y, b.max.Y), Math.Max(max.Z, b.max.Z));
            min = nmin; max = nmax; center = (nmin + nmax) * 0.5f; size = nmax - nmin; extents = size * 0.5f;
        }
        public void Encapsulate(Vector3 p)
        {
            if (p.X < min.X) min.X = p.X; if (p.Y < min.Y) min.Y = p.Y; if (p.Z < min.Z) min.Z = p.Z;
            if (p.X > max.X) max.X = p.X; if (p.Y > max.Y) max.Y = p.Y; if (p.Z > max.Z) max.Z = p.Z;
            center = (min + max) * 0.5f; size = max - min; extents = size * 0.5f;
        }
        public Vector3 ClosestPoint(Vector3 point) => new(
            Math.Clamp(point.X, min.X, max.X),
            Math.Clamp(point.Y, min.Y, max.Y),
            Math.Clamp(point.Z, min.Z, max.Z));
        public bool Contains(Vector3 p) => p.X >= min.X && p.X <= max.X && p.Y >= min.Y && p.Y <= max.Y && p.Z >= min.Z && p.Z <= max.Z;
    }

    public struct Rect
    {
        public float x, y, width, height;
        public Rect(float x, float y, float w, float h) { this.x = x; this.y = y; width = w; height = h; }
        public float xMin => x;
        public float yMin => y;
        public float xMax => x + width;
        public float yMax => y + height;
        public Vector2 position { get => new(x, y); set { x = value.X; y = value.Y; } }
        public Vector2 size { get => new(width, height); set { width = value.X; height = value.Y; } }
        public Vector2 center { get => new(x + width * 0.5f, y + height * 0.5f); set { x = value.X - width * 0.5f; y = value.Y - height * 0.5f; } }
        public Vector2 min => new(xMin, yMin);
        public Vector2 max => new(xMax, yMax);
        public bool Contains(Vector2 p) => p.X >= xMin && p.X <= xMax && p.Y >= yMin && p.Y <= yMax;
    }

    public class Component
    {
        public bool enabled { get; set; } = true;
    }

    public class Collider : Component
    {
        public Bounds bounds;
        public bool isTrigger;
        public Vector3 center;
    }

    public class BoxCollider : Collider
    {
        public Vector3 size;
    }

    public class CapsuleCollider : Collider
    {
        public float radius;
        public float height;
        public int direction;
    }
}
