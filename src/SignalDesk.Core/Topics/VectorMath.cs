namespace SignalDesk.Core.Topics;

public static class VectorMath
{
    /// <summary>Cosine similarity, -1..1. 0 when either vector is empty or the lengths differ.</summary>
    public static double Cosine(float[]? a, float[]? b)
    {
        if (a is null || b is null || a.Length == 0 || a.Length != b.Length) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        return na == 0 || nb == 0 ? 0 : dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }

    /// <summary>Keeps the first dimensions and rescales to length 1 (Gemini embeddings are trained to be cut like this).</summary>
    public static float[] Truncate(IReadOnlyList<float> values, int dimensions)
    {
        var n = Math.Min(dimensions, values.Count);
        var v = new float[n];
        for (var i = 0; i < n; i++) v[i] = values[i];
        return Normalize(v);
    }

    public static float[] Normalize(float[] v)
    {
        double sum = 0;
        foreach (var x in v) sum += x * x;
        if (sum == 0) return v;
        var len = (float)Math.Sqrt(sum);
        var r = new float[v.Length];
        for (var i = 0; i < v.Length; i++) r[i] = v[i] / len;
        return r;
    }

    /// <summary>The normalized mean of vectors of equal length, or null if there are none.</summary>
    public static float[]? Mean(IEnumerable<float[]?> vectors)
    {
        float[]? sum = null;
        foreach (var v in vectors)
        {
            if (v is null || v.Length == 0) continue;
            if (sum is null) sum = new float[v.Length];
            if (v.Length != sum.Length) continue;
            for (var i = 0; i < v.Length; i++) sum[i] += v[i];
        }
        return sum is null ? null : Normalize(sum);
    }
}
