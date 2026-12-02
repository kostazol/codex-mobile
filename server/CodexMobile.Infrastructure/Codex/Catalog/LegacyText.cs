using System.Text;

namespace CodexMobile.Infrastructure.Codex.Catalog;

/// <summary>Default full Unicode casing used by the existing JS search and cursor kinds.</summary>
public static class LegacyText
{
    public static string UpperFirstUnit(string value) => value.Length == 0 ? value : (LegacyCaseData.UpperUnit.TryGetValue(value[0], out var mapped) ? mapped : value[..1]) + value[1..];
    public static string Lower(string value)
    {
        var points = new List<int>(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            if (index + 1 < value.Length && char.IsHighSurrogate(value[index]) && char.IsLowSurrogate(value[index + 1])) points.Add(char.ConvertToUtf32(value[index], value[++index]));
            else points.Add(value[index]);
        }
        var output = new StringBuilder(value.Length);
        for (var index = 0; index < points.Count; index++)
        {
            var point = points[index];
            if (point == 0x130) { output.Append("i\u0307"); continue; }
            if (point == 0x3a3)
            {
                var before = index - 1; while (before >= 0 && Contains(LegacyCaseData.Ignorable, points[before])) before--;
                var after = index + 1; while (after < points.Count && Contains(LegacyCaseData.Ignorable, points[after])) after++;
                if (before >= 0 && Contains(LegacyCaseData.Cased, points[before]) && (after == points.Count || !Contains(LegacyCaseData.Cased, points[after]))) { output.Append('\u03c2'); continue; }
            }
            var target = Map(point);
            if (target <= 0xffff) output.Append((char)target); else output.Append(char.ConvertFromUtf32(target));
        }
        return output.ToString();
    }
    private static int Map(int point)
    {
        var data = LegacyCaseData.Lower; var low = 0; var high = data.Length / 2 - 1;
        while (low <= high) { var middle = (low + high) / 2; var key = data[middle * 2]; if (key == point) return data[middle * 2 + 1]; if (key < point) low = middle + 1; else high = middle - 1; }
        return point;
    }
    private static bool Contains(int[] ranges, int point)
    {
        var low = 0; var high = ranges.Length / 2 - 1;
        while (low <= high) { var middle = (low + high) / 2; if (point < ranges[middle * 2]) high = middle - 1; else if (point > ranges[middle * 2 + 1]) low = middle + 1; else return true; }
        return false;
    }
}
