using System.Text;
using PinyinIme.Core.Models;

namespace PinyinIme.Core.Storage;

/// <summary>
/// RFC 4180 multiline-safe CSV serializer and parser for <see cref="SnippetEntry"/> records
/// (<c>trigger,title,content,category</c>).
/// </summary>
internal static class SnippetCsvCodec
{
    public const string Header = "trigger,title,content,category";

    public static string Serialize(IReadOnlyList<SnippetEntry> items)
    {
        var sb = new StringBuilder(64 + items.Count * 96);
        sb.Append(Header).Append("\r\n");

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            AppendField(sb, item.Trigger);
            sb.Append(',');
            AppendField(sb, item.Title);
            sb.Append(',');
            AppendField(sb, item.Content);
            sb.Append(',');
            AppendField(sb, item.Category);
            sb.Append("\r\n");
        }

        return sb.ToString();
    }

    public static bool IsHeaderRow(IReadOnlyList<string> row)
    {
        if (row.Count < 3)
        {
            return false;
        }

        return string.Equals(row[0].Trim(), "trigger", StringComparison.OrdinalIgnoreCase)
            && string.Equals(row[1].Trim(), "title", StringComparison.OrdinalIgnoreCase)
            && string.Equals(row[2].Trim(), "content", StringComparison.OrdinalIgnoreCase);
    }

    public static List<List<string>> ParseRecords(string csv)
    {
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var fieldWasQuoted = false;

        for (var i = 0; i < csv.Length; i++)
        {
            var ch = csv[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < csv.Length && csv[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }

                continue;
            }

            if (ch == '"' && field.Length == 0 && !fieldWasQuoted)
            {
                inQuotes = true;
                fieldWasQuoted = true;
                continue;
            }

            if (ch == ',')
            {
                currentRow.Add(field.ToString());
                field.Clear();
                fieldWasQuoted = false;
                continue;
            }

            if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n')
                {
                    i++;
                }

                if (currentRow.Count > 0 || field.Length > 0 || fieldWasQuoted)
                {
                    currentRow.Add(field.ToString());
                    rows.Add(currentRow);
                    currentRow = new List<string>();
                    field.Clear();
                    fieldWasQuoted = false;
                }

                continue;
            }

            field.Append(ch);
        }

        if (currentRow.Count > 0 || field.Length > 0 || fieldWasQuoted)
        {
            currentRow.Add(field.ToString());
            rows.Add(currentRow);
        }

        return rows;
    }

    private static void AppendField(StringBuilder sb, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        var needsQuoting = false;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] is ',' or '"' or '\r' or '\n')
            {
                needsQuoting = true;
                break;
            }
        }

        if (!needsQuoting)
        {
            sb.Append(value);
            return;
        }

        sb.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch == '"')
            {
                sb.Append("\"\"");
            }
            else
            {
                sb.Append(ch);
            }
        }

        sb.Append('"');
    }
}
