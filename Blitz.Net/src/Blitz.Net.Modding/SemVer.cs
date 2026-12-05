using System.Globalization;
using System.Text;

namespace Blitz.Net.Modding;

/// <summary>
/// A Semantic Versioning 2.0 version: <c>MAJOR.MINOR.PATCH[-prerelease][+build]</c>. Comparison follows the spec:
/// numeric core first, a prerelease sorts before its release, prerelease identifiers compare numerically when both are
/// numbers and ordinally otherwise, and build metadata is ignored.
/// </summary>
public readonly struct SemVersion : IComparable<SemVersion>, IEquatable<SemVersion>
{
    /// <summary>Creates a version.</summary>
    public SemVersion(int major, int minor, int patch, string? prerelease = null, string? build = null)
    {
        Major = major; Minor = minor; Patch = patch;
        _pre = string.IsNullOrEmpty(prerelease) ? null : prerelease;
        _build = string.IsNullOrEmpty(build) ? null : build;
    }

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    /// <summary>Dot-separated prerelease identifiers ("" for a release).</summary>
    public string Prerelease => _pre ?? "";
    /// <summary>Build metadata ("" when absent). Ignored by comparisons.</summary>
    public string Build => _build ?? "";
    private readonly string? _pre, _build;
    /// <summary>True for prerelease versions (<c>1.0.0-beta.2</c>).</summary>
    public bool IsPrerelease => Prerelease.Length > 0;

    /// <summary>Parses a strict semver string; throws <see cref="FormatException"/> when invalid.</summary>
    public static SemVersion Parse(string text) =>
        TryParse(text, out var v) ? v : throw new FormatException($"'{text}' is not a semantic version (expected MAJOR.MINOR.PATCH, for example 1.4.0).");

    /// <summary>Parses a strict semver string (no leading "v", no missing components, no leading zeros).</summary>
    public static bool TryParse(string? text, out SemVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        string? build = null, pre = null;
        int plus = text.IndexOf('+');
        if (plus >= 0) { build = text[(plus + 1)..]; text = text[..plus]; if (!ValidIdentifiers(build, false)) return false; }
        int dash = text.IndexOf('-');
        if (dash >= 0) { pre = text[(dash + 1)..]; text = text[..dash]; if (!ValidIdentifiers(pre, true)) return false; }
        var parts = text.Split('.');
        if (parts.Length != 3) return false;
        if (!Num(parts[0], out int a) || !Num(parts[1], out int b) || !Num(parts[2], out int c)) return false;
        version = new SemVersion(a, b, c, pre, build);
        return true;
    }

    internal static bool Num(string s, out int n)
    {
        n = 0;
        if (s.Length == 0 || (s.Length > 1 && s[0] == '0')) return false;
        foreach (char ch in s) if (ch is < '0' or > '9') return false;
        return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out n);
    }

    private static bool ValidIdentifiers(string s, bool noLeadingZeros)
    {
        if (s.Length == 0) return false;
        foreach (var id in s.Split('.'))
        {
            if (id.Length == 0) return false;
            bool numeric = true;
            foreach (char ch in id)
            {
                if (!(char.IsAsciiLetterOrDigit(ch) || ch == '-')) return false;
                if (!char.IsAsciiDigit(ch)) numeric = false;
            }
            if (noLeadingZeros && numeric && id.Length > 1 && id[0] == '0') return false;
        }
        return true;
    }

    /// <inheritdoc/>
    public int CompareTo(SemVersion other)
    {
        int c = Major.CompareTo(other.Major);
        if (c == 0) c = Minor.CompareTo(other.Minor);
        if (c == 0) c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        if (Prerelease.Length == 0) return other.Prerelease.Length == 0 ? 0 : 1;
        if (other.Prerelease.Length == 0) return -1;
        var a = Prerelease.Split('.');
        var b = other.Prerelease.Split('.');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            bool an = long.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out long x);
            bool bn = long.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out long y);
            int r = an && bn ? x.CompareTo(y) : an ? -1 : bn ? 1 : string.CompareOrdinal(a[i], b[i]);
            if (r != 0) return r;
        }
        return a.Length.CompareTo(b.Length);
    }

    /// <inheritdoc/>
    public bool Equals(SemVersion other) => CompareTo(other) == 0;
    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is SemVersion v && Equals(v);
    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Prerelease);
    public static bool operator ==(SemVersion a, SemVersion b) => a.Equals(b);
    public static bool operator !=(SemVersion a, SemVersion b) => !a.Equals(b);
    public static bool operator <(SemVersion a, SemVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(SemVersion a, SemVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(SemVersion a, SemVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(SemVersion a, SemVersion b) => a.CompareTo(b) >= 0;

    /// <inheritdoc/>
    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Major).Append('.').Append(Minor).Append('.').Append(Patch);
        if (Prerelease.Length > 0) sb.Append('-').Append(Prerelease);
        if (Build.Length > 0) sb.Append('+').Append(Build);
        return sb.ToString();
    }
}

/// <summary>
/// A set of versions, written the way npm and Cargo users expect:
/// <list type="bullet">
/// <item><c>*</c> or empty: any version.</item>
/// <item><c>1.2.3</c> or <c>=1.2.3</c>: exactly that version.</item>
/// <item><c>^1.2.3</c>: compatible (same major; for 0.x the same minor).</item>
/// <item><c>~1.2.3</c>: same minor.</item>
/// <item><c>1.x</c>, <c>1.2.*</c>: wildcards.</item>
/// <item><c>&gt;=1.0.0 &lt;2.0.0</c>: comparators separated by spaces are all required (AND).</item>
/// <item><c>^1.0.0 || ^2.0.0</c>: alternatives (OR).</item>
/// </list>
/// As in npm, a prerelease version only matches a range that names a prerelease of the same MAJOR.MINOR.PATCH, so
/// <c>^1.0.0</c> does not pull in <c>2.0.0-beta</c>.
/// </summary>
public sealed class VersionRange
{
    private readonly (Op Op, SemVersion V)[][] _sets;

    private enum Op : byte { Eq, Gt, Ge, Lt, Le }

    private VersionRange(string text, (Op, SemVersion)[][] sets) { Text = text; _sets = sets; }

    /// <summary>Any version.</summary>
    public static VersionRange Any { get; } = new("*", [[]]);

    /// <summary>The range as written.</summary>
    public string Text { get; }

    /// <summary>Parses a range; throws <see cref="FormatException"/> when invalid.</summary>
    public static VersionRange Parse(string? text) =>
        TryParse(text, out var r, out var error) ? r : throw new FormatException(error);

    /// <summary>Parses a range.</summary>
    public static bool TryParse(string? text, out VersionRange range, out string? error)
    {
        range = Any; error = null;
        string src = (text ?? "").Trim();
        if (src is "" or "*" or "x" or "X") return true;
        var sets = new List<(Op, SemVersion)[]>();
        foreach (var alt in src.Split("||"))
        {
            var set = new List<(Op, SemVersion)>();
            var tokens = alt.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0) { error = $"Empty alternative in version range '{src}'."; return false; }
            for (int i = 0; i < tokens.Length; i++)
            {
                string t = tokens[i];
                // ">= 1.0" written with a space: glue the operator to its version.
                if (t is ">" or ">=" or "<" or "<=" or "=" or "^" or "~" && i + 1 < tokens.Length) t += tokens[++i];
                if (!Comparator(t, set)) { error = $"'{t}' in version range '{src}' is not a valid comparator."; return false; }
            }
            sets.Add([.. set]);
        }
        range = new VersionRange(src, [.. sets]);
        return true;
    }

    private static bool Comparator(string t, List<(Op, SemVersion)> set)
    {
        string op = t.StartsWith(">=") || t.StartsWith("<=") ? t[..2] : t.Length > 0 && t[0] is '>' or '<' or '=' or '^' or '~' ? t[..1] : "";
        string ver = t[op.Length..].TrimStart('v');
        if (ver is "*" or "x" or "X") return op is "" or ">=" or "=" or "^" or "~";
        if (!Partial(ver, out int major, out int? minor, out int? patch, out string? pre)) return false;
        var lo = new SemVersion(major, minor ?? 0, patch ?? 0, pre);
        switch (op)
        {
            case "" or "=" when minor == null:
                set.Add((Op.Ge, lo)); set.Add((Op.Lt, new SemVersion(major + 1, 0, 0, "0"))); return true;
            case "" or "=" when patch == null:
                set.Add((Op.Ge, lo)); set.Add((Op.Lt, new SemVersion(major, minor!.Value + 1, 0, "0"))); return true;
            case "" or "=":
                set.Add((Op.Eq, lo)); return true;
            case "^":
                set.Add((Op.Ge, lo));
                if (major > 0 || minor == null) set.Add((Op.Lt, new SemVersion(major + 1, 0, 0, "0")));
                else if (minor > 0 || patch == null) set.Add((Op.Lt, new SemVersion(0, minor.Value + 1, 0, "0")));
                else set.Add((Op.Lt, new SemVersion(0, 0, patch!.Value + 1, "0")));
                return true;
            case "~":
                set.Add((Op.Ge, lo));
                set.Add((Op.Lt, minor == null ? new SemVersion(major + 1, 0, 0, "0") : new SemVersion(major, minor.Value + 1, 0, "0")));
                return true;
            case ">": set.Add((Op.Gt, minor == null ? new SemVersion(major + 1, 0, 0, "0") : patch == null ? new SemVersion(major, minor.Value + 1, 0, "0") : lo)); return true;
            case ">=": set.Add((Op.Ge, lo)); return true;
            case "<": set.Add((Op.Lt, pre == null && (minor == null || patch == null) ? new SemVersion(lo.Major, lo.Minor, lo.Patch, "0") : lo)); return true;
            case "<=": set.Add((Op.Le, minor == null ? new SemVersion(major, int.MaxValue, int.MaxValue) : patch == null ? new SemVersion(major, minor.Value, int.MaxValue) : lo)); return true;
        }
        return false;
    }

    private static bool Partial(string s, out int major, out int? minor, out int? patch, out string? pre)
    {
        major = 0; minor = null; patch = null; pre = null;
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        int dash = s.IndexOf('-');
        if (dash >= 0) { pre = s[(dash + 1)..]; s = s[..dash]; if (pre.Length == 0) return false; }
        var p = s.Split('.');
        if (p.Length is < 1 or > 3) return false;
        if (!SemVersion.Num(p[0], out major)) return false;
        if (p.Length > 1 && p[1] is not ("x" or "X" or "*"))
        {
            if (!SemVersion.Num(p[1], out int mi)) return false;
            minor = mi;
            if (p.Length > 2 && p[2] is not ("x" or "X" or "*"))
            {
                if (!SemVersion.Num(p[2], out int pa)) return false;
                patch = pa;
            }
        }
        if (pre != null && patch == null) return false;
        return true;
    }

    /// <summary>True when <paramref name="version"/> is in the range.</summary>
    public bool Contains(SemVersion version)
    {
        foreach (var set in _sets)
        {
            bool ok = true;
            foreach (var (op, v) in set)
            {
                int c = version.CompareTo(v);
                ok = op switch { Op.Eq => c == 0, Op.Gt => c > 0, Op.Ge => c >= 0, Op.Lt => c < 0, _ => c <= 0 };
                if (!ok) break;
            }
            if (!ok) continue;
            if (!version.IsPrerelease) return true;
            // npm rule: prereleases only match when a comparator in the set names the same core version with a prerelease.
            foreach (var (_, v) in set)
                if (v.IsPrerelease && v.Prerelease != "0" && v.Major == version.Major && v.Minor == version.Minor && v.Patch == version.Patch) return true;
        }
        return false;
    }

    /// <inheritdoc/>
    public override string ToString() => Text;
}
