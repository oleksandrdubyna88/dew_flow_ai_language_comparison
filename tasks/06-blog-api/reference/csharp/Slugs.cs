using System.Globalization;
using System.Text;

namespace App;

/// <summary>R11: the slug chosen at creation from the title.</summary>
static class Slugs
{
    /// <summary>
    /// Lower-cases A-Z, keeps a-z and 0-9, turns every maximal run of other characters into one '-',
    /// then drops a '-' at either end. Non-ASCII characters count as "other".
    /// </summary>
    public static string BaseOf(string title)
    {
        var sb = new StringBuilder(title.Length);
        var inRun = false;
        foreach (var ch in title)
        {
            if (Rules.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                inRun = false;
            }
            else if (!inRun)
            {
                sb.Append('-');
                inRun = true;
            }
        }
        return sb.ToString().Trim('-');
    }

    /// <summary>The base when no existing article has it, else base-k for the smallest k of 2 or more that is free.</summary>
    public static string Unique(Store store, string title)
    {
        var slugBase = BaseOf(title);
        if (!store.BySlug.ContainsKey(slugBase))
        {
            return slugBase;
        }
        for (var k = 2; ; k++)
        {
            var candidate = slugBase + "-" + k.ToString(CultureInfo.InvariantCulture);
            if (!store.BySlug.ContainsKey(candidate))
            {
                return candidate;
            }
        }
    }
}
