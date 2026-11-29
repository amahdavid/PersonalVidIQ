using System.Globalization;
using System.Text.Json;

namespace PersonalVidIQ.Application.DTOs.Analytics;

/// <summary>
/// One YouTube Analytics <c>reports.query</c> request. Dates are inclusive and in YouTube's Pacific day. Metrics and
/// dimensions are sent comma-joined; <see cref="Filters"/> and <see cref="Sort"/> are passed through as given.
/// </summary>
public sealed record AnalyticsQuery(
    DateOnly Start,
    DateOnly End,
    IReadOnlyList<string> Metrics,
    IReadOnlyList<string>? Dimensions = null,
    string? Filters = null,
    string? Sort = null,
    int? MaxResults = null);

/// <summary>Column headers and rows of an Analytics response, with lookups by column name.</summary>
public sealed record AnalyticsTable(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<JsonElement>> Rows)
{
    /// <summary>The cell as a number, or null when the row or column doesn't exist or the cell isn't numeric.</summary>
    public double? Number(int row, string column)
    {
        var cell = Cell(row, column);
        if (cell is not { } value)
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    /// <summary>The cell as text (numbers keep their JSON spelling), or null when missing or null.</summary>
    public string? Text(int row, string column)
    {
        var cell = Cell(row, column);
        if (cell is not { } value)
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => null,
        };
    }

    private JsonElement? Cell(int row, string column)
    {
        if (row < 0 || row >= Rows.Count)
        {
            return null;
        }

        var index = -1;
        for (var i = 0; i < Columns.Count; i++)
        {
            if (string.Equals(Columns[i], column, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        return index < 0 || index >= Rows[row].Count ? null : Rows[row][index];
    }
}
