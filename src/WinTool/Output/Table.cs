using System.Text;

namespace WinTool.Output;

internal static class Table
{
    /// <summary>
    /// Writes an aligned text table. Columns that are empty in every row are dropped.
    /// Non-final columns are truncated to <paramref name="maxColumnWidth"/>; the final column is never truncated.
    /// </summary>
    public static void Write(
        IReadOnlyList<string> headers,
        IEnumerable<IReadOnlyList<string?>> rows,
        int maxColumnWidth = 60,
        string indent = "  ")
    {
        var data = rows.Select(r => Enumerable.Range(0, headers.Count)
                .Select(i => i < r.Count ? r[i] ?? "" : "")
                .ToArray())
            .ToList();

        var keep = Enumerable.Range(0, headers.Count)
            .Where(i => data.Any(r => r[i].Length > 0))
            .ToArray();
        if (keep.Length == 0)
        {
            keep = Enumerable.Range(0, headers.Count).ToArray();
        }

        var widths = keep.Select(i => Math.Min(maxColumnWidth, Math.Max(headers[i].Length, data.Count == 0 ? 0 : data.Max(r => r[i].Length)))).ToArray();

        string Line(Func<int, string> cell)
        {
            var sb = new StringBuilder(indent);
            for (var k = 0; k < keep.Length; k++)
            {
                var text = cell(keep[k]);
                var last = k == keep.Length - 1;
                if (!last && text.Length > widths[k])
                {
                    text = text[..(widths[k] - 1)] + "…";
                }
                sb.Append(last ? text : text.PadRight(widths[k] + 2));
            }
            return sb.ToString().TrimEnd();
        }

        Console.WriteLine(Line(i => headers[i]));
        Console.WriteLine(Line(i => new string('-', widths[Array.IndexOf(keep, i)])));
        foreach (var row in data)
        {
            Console.WriteLine(Line(i => row[i]));
        }
    }
}
