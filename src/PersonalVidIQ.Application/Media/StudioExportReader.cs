using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.Media;

/// <summary>One row of a Studio export's table. <see cref="IsTotal"/> marks the "Total" row; <see cref="VideoId"/> is null there.</summary>
public sealed record StudioRow(string? VideoId, string? Title, double? Impressions, double? CtrPercent, long? Views, double? WatchHours, long? Subscribers, bool IsTotal);

/// <summary>A parsed Studio export. The date range and name come from the file name (<c>Content START_END NAME</c>) when present.</summary>
public sealed record StudioExport(IReadOnlyList<StudioRow> Rows, DateOnly? Start, DateOnly? End, string? NameFromFile, IReadOnlyList<string> Headers);

public interface IStudioExportReader
{
    /// <summary>Reads a Studio export ZIP, its unzipped folder, or its <c>Table data.csv</c>. Throws InvalidInput when it can't.</summary>
    StudioExport Read(string path);
}

/// <summary>
/// Reads YouTube Studio's Advanced mode export (layout checked on 2026-11-29, see DECISIONS.md Milestone 8): the ZIP
/// holds <c>Table data.csv</c> (read here), <c>Totals.csv</c> and sometimes <c>Chart data.csv</c> (ignored). Columns
/// are matched by name, so their order doesn't matter. There are no tests against export files by the user's decision;
/// when the layout changes, the error lists the headers found so it can be fixed.
/// </summary>
public sealed partial class StudioExportReader : IStudioExportReader
{
    public const string TableFile = "Table data.csv";
    private const long MaxTableBytes = 10 * 1024 * 1024;

    public StudioExport Read(string path)
    {
        string text;
        string name;
        if (Directory.Exists(path))
        {
            var table = Path.Combine(path, TableFile);
            if (!File.Exists(table))
            {
                throw Invalid($"No \"{TableFile}\" in that folder.");
            }

            text = File.ReadAllText(table, Encoding.UTF8);
            name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        }
        else if (string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.Name, TableFile, StringComparison.OrdinalIgnoreCase))
                ?? throw Invalid($"No \"{TableFile}\" in that ZIP. Files inside: {string.Join(", ", zip.Entries.Select(e => e.FullName))}.");
            if (entry.Length > MaxTableBytes)
            {
                throw Invalid($"\"{TableFile}\" in that ZIP is over 10 MB.");
            }

            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            text = reader.ReadToEnd();
            name = Path.GetFileNameWithoutExtension(path);
        }
        else
        {
            text = File.ReadAllText(path, Encoding.UTF8);
            name = Path.GetFileNameWithoutExtension(path);
        }

        var (start, end, nameFromFile) = ParseName(name);
        var records = ParseCsv(text);
        if (records.Count == 0)
        {
            throw Invalid("The table is empty.");
        }

        var headers = records[0].Select(h => h.Trim()).ToList();
        int Col(params string[] names) => headers.FindIndex(h => names.Any(n => string.Equals(h, n, StringComparison.OrdinalIgnoreCase)));

        var content = Col("Content", "Video");
        var title = Col("Video title");
        var impressions = Col("Thumbnail impressions", "Impressions");
        var ctr = Col("Thumbnail click-through rate (%)", "Impressions click-through rate (%)");
        var views = Col("Views");
        var watch = Col("Watch time (hours)");
        var subs = Col("Subscribers");
        if (content < 0 || (impressions < 0 && ctr < 0))
        {
            throw Invalid($"This doesn't look like a Studio Content export with impressions or CTR. Headers found: {string.Join(", ", headers)}.");
        }

        var rows = new List<StudioRow>();
        foreach (var record in records.Skip(1))
        {
            string? Cell(int i) => i >= 0 && i < record.Count ? record[i].Trim() : null;
            var id = Cell(content);
            if (string.IsNullOrEmpty(id))
            {
                continue;
            }

            var isTotal = string.Equals(id, "Total", StringComparison.OrdinalIgnoreCase);
            rows.Add(new StudioRow(
                isTotal ? null : id, Cell(title), Number(Cell(impressions)), Number(Cell(ctr)),
                Number(Cell(views)) is { } v ? (long)v : null, Number(Cell(watch)), Number(Cell(subs)) is { } s ? (long)s : null, isTotal));
        }

        return new StudioExport(rows, start, end, nameFromFile, headers);
    }

    /// <summary>"Content 2026-10-31_2026-11-28 Some name" → dates and the trailing name.</summary>
    public static (DateOnly? Start, DateOnly? End, string? Name) ParseName(string fileName)
    {
        var match = RangePattern().Match(fileName);
        if (!match.Success)
        {
            return (null, null, null);
        }

        if (!DateOnly.TryParseExact(match.Groups["s"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || !DateOnly.TryParseExact(match.Groups["e"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
        {
            return (null, null, null);
        }

        var rest = fileName[(match.Index + match.Length)..].Trim();
        return (start, end, rest.Length == 0 ? null : rest);
    }

    /// <summary>RFC 4180: quoted fields may contain commas, newlines and doubled quotes.</summary>
    internal static List<List<string>> ParseCsv(string text)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var i = text.Length > 0 && text[0] == '﻿' ? 1 : 0;
        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                record.Add(field.ToString());
                field.Clear();
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                record.Add(field.ToString());
                field.Clear();
                if (record.Any(f => f.Length > 0))
                {
                    records.Add(record);
                }

                record = [];
            }
            else
            {
                field.Append(c);
            }
        }

        record.Add(field.ToString());
        if (record.Any(f => f.Length > 0))
        {
            records.Add(record);
        }

        return records;
    }

    private static double? Number(string? text) =>
        double.TryParse(text?.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static YouTubeApiException Invalid(string message) => new(YouTubeErrorKind.InvalidInput, message);

    [GeneratedRegex(@"(?<s>\d{4}-\d{2}-\d{2})_(?<e>\d{4}-\d{2}-\d{2})", RegexOptions.CultureInvariant)]
    private static partial Regex RangePattern();
}
