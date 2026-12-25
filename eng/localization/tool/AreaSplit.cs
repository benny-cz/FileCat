using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary>
/// Divides the areas that would hold too many texts (<c>CONVERSION_RULES.md</c> §8.4): their files go, in ordinal order and
/// never divided, to <c>Windows</c>, <c>Windows2</c>, …. The rows that say so stay in <c>parts.json</c>, so that no message moves later,
/// and the part that had the area has them all.
/// </summary>
internal static class AreaSplit
{
    public static PartsFile Of(PartsFile parts, IReadOnlyList<FileReport> files)
    {
        var rows = new List<AreaRow>();
        var divided = new List<(AreaRow Row, string[] Areas)>();
        foreach (var row in parts.Areas)
        {
            if (row.Split is not { } most)
            {
                rows.Add(row);
                continue;
            }
            var groups = new List<List<string>> { new() };
            int texts = 0;
            foreach (var file in files.Where(f => parts.AreaOf(f.Path) == row))
            {
                int count = file.Texts.Count(t => t.IsCounted);
                if (groups[^1].Count > 0 && texts + count > most)
                {
                    groups.Add([]);
                    texts = 0;
                }
                groups[^1].Add(file.Path);
                texts += count;
            }
            string[] areas = [.. groups.Select((_, i) => i == 0 ? row.Area : row.Area + (i + 1).ToString(CultureInfo.InvariantCulture))];
            if (groups.Count > 1)
            {
                foreach (var (group, area) in groups.Zip(areas)) rows.Add(row with { Files = new FileSet(group), Area = area, Split = null });
                divided.Add((row, areas));
            }
            // A file that comes later goes to the last area, which has the most room.
            rows.Add(row with { Area = areas[^1], Split = null });
        }
        return parts.With(rows, [.. parts.Parts.Select(p => p with { Areas = [.. AreasOf(p).Distinct(StringComparer.Ordinal)] })]);

        IEnumerable<string> AreasOf(ConversionPart part) =>
            part.Areas.SelectMany(a => divided.FirstOrDefault(d => d.Row.Component == part.Component && d.Row.Area == a).Areas ?? [a]);
    }
}
