using System.Text;
using FileCat.Core.Compare;

namespace FileCat.Terminal;

/// <summary>
/// Names that look alike (H-12): Unicode's Default_Ignorable_Code_Point, which a terminal draws as nothing, and UTS #39
/// skeletons, equal for names a reader cannot tell apart (a Cyrillic look-alike of "paypal.txt" and the Latin one). Default-ignorables
/// and the canonical decomposition are C-02's (NameKeys, pinned to one Unicode version); the prototypes are generated
/// from the ICU Windows ships (TerminalConfusables.g.cs), compared numerically, so no look-alike character appears in
/// FileCat's own source.
/// </summary>
internal static partial class TerminalConfusables
{
    /// <summary>Whether a terminal draws <paramref name="code"/> as nothing at all (Default_Ignorable_Code_Point).</summary>
    internal static bool IsDefaultIgnorable(int code) => NameKeys.IsDefaultIgnorable(code);

    /// <summary>
    /// The UTS #39 skeleton of <paramref name="text"/>, after removing default-ignorable code points: NFD, each code point
    /// replaced by its prototype, NFD again. Two names with one skeleton look alike.
    /// </summary>
    internal static string Skeleton(string text)
    {
        string decomposed = Decomposed(text);
        var skeleton = new StringBuilder(decomposed.Length);
        foreach (Rune rune in decomposed.EnumerateRunes())
        {
            if (IsDefaultIgnorable(rune.Value)) continue;
            int at = Array.BinarySearch(PrototypeKeys, rune.Value);
            if (at < 0) { skeleton.Append(rune.ToString()); continue; }
            foreach (string hex in PrototypeValues[at].Split(' '))
                skeleton.Append(char.ConvertFromUtf32(Convert.ToInt32(hex, 16)));
        }
        return Decomposed(skeleton.ToString());
    }

    /// <summary>NFD by FileCat's own tables, the same on every system, for every name (an unpaired surrogate included).</summary>
    private static string Decomposed(string text) => NameKeys.Canonical(text);
}
