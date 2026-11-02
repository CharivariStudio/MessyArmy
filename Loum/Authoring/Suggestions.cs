namespace Loum.Authoring;

/// <summary>"Did you mean": the known name closest to a typo (decision 76).</summary>
internal static class Suggestions
{
    /// <summary>
    /// The known name within a few edits of <paramref name="name"/> (one edit per three letters, at
    /// least one), the closest first and, on a tie, the first in ordinal order; null if none is
    /// close. An edit is a letter added, removed, changed or two neighbours swapped.
    /// </summary>
    public static string? Closest(string name, IEnumerable<string> known)
    {
        var limit = Math.Max(1, name.Length / 3);
        string? best = null;
        var bestDistance = int.MaxValue;
        foreach (var candidate in known)
        {
            if (candidate == name)
                continue;
            var distance = Distance(name, candidate);
            if (distance > limit)
                continue;
            if (distance < bestDistance || (distance == bestDistance && string.CompareOrdinal(candidate, best) < 0))
            {
                best = candidate;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>
    /// The edits between two names, by optimal string alignment: Levenshtein plus the swap of two
    /// neighbours, so <c>decya</c> is one edit from <c>decay</c>.
    /// </summary>
    internal static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
            d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++)
            d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }

        return d[a.Length, b.Length];
    }
}
