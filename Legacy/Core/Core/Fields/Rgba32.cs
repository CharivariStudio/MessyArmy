namespace Messy.Core.Fields;

public readonly struct Rgba32 : IEquatable<Rgba32>
{
    public readonly float R, G, B, A;

    public Rgba32(float r, float g, float b, float a = 1f)
    {
        R = r; G = g; B = b; A = a;
    }

    /// <summary>"#RRGGBB" (alpha dropped), channels clamped to 0..1 —
    /// same shape as <c>"#" + ColorUtility.ToHtmlStringRGB(c)</c>.</summary>
    public string ToHex()
    {
        return $"#{To8(R):X2}{To8(G):X2}{To8(B):X2}";

        static int To8(float v) => (int)(Math.Clamp(v, 0f, 1f) * 255f + 0.5f);
    }

    public bool Equals(Rgba32 other) => R.Equals(other.R) && G.Equals(other.G) && B.Equals(other.B) && A.Equals(other.A);
    public override bool Equals(object? obj) => obj is Rgba32 other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(R, G, B, A);
    public override string ToString() => ToHex();
}