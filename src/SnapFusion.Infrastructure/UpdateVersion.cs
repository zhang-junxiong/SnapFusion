using System.Globalization;
using System.Text.RegularExpressions;

namespace SnapFusion.Infrastructure;

public sealed record UpdateVersion(Version Core, string Prerelease) : IComparable<UpdateVersion>
{
    public static UpdateVersion? Parse(string text)
    {
        if (text.Length > 120) return null;
        var match = Regex.Match(text, @"^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!match.Success || !Version.TryParse($"{match.Groups[1]}.{match.Groups[2]}.{match.Groups[3]}", out var core)) return null;
        string prerelease = match.Groups[4].Value;
        if (prerelease.Length > 0 && prerelease.Split('.').Any(part => part.Length == 0 ||
            part.Length > 1 && part[0] == '0' && part.All(char.IsAsciiDigit))) return null;
        return new(core, prerelease);
    }

    public int CompareTo(UpdateVersion? other)
    {
        if (other is null) return 1;
        int core = Core.CompareTo(other.Core); if (core != 0) return core;
        if (Prerelease == other.Prerelease) return 0;
        if (Prerelease.Length == 0) return 1;
        if (other.Prerelease.Length == 0) return -1;
        string[] left = Prerelease.Split('.'), right = other.Prerelease.Split('.');
        for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            bool ln = left[i].All(char.IsAsciiDigit), rn = right[i].All(char.IsAsciiDigit);
            int order = ln && rn ? left[i].Length.CompareTo(right[i].Length) : ln != rn ? (ln ? -1 : 1) : 0;
            if (order == 0) order = string.Compare(left[i], right[i], StringComparison.Ordinal);
            if (order != 0) return order;
        }
        return left.Length.CompareTo(right.Length);
    }

    public override string ToString() => Core.ToString(3) + (Prerelease.Length == 0 ? "" : "-" + Prerelease);
}
