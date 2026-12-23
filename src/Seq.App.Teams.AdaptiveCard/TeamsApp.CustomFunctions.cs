using Microsoft.Bot.AdaptiveExpressions.Core;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Seq.App.Teams;

public sealed partial class TeamsApp
{
    private static readonly Dictionary<(byte, byte, byte), string> _colors = [];

    public static void RegisterCustomFunctions()
    {
        // _nomd: escapes markdown control characters to disable markdown
        Expression.Functions.Add("_nomd", NoMarkdown);
        // _jsonPrettify: jsonStringify() rendered indented
        Expression.Functions.Add("_jsonPrettify", JsonPrettify);
        // _colorUri: data uri with a one-pixel image of the requested color
        Expression.Functions.Add("_colorUri", ColorUri);
    }

    private static object NoMarkdown(IReadOnlyList<object> args)
    {
        var input = args[0];

        if (input is string strValue)
        {
            // supported markdown controls
            // https://learn.microsoft.com/en-us/adaptive-cards/authoring-cards/text-features
            // "_", "**", "- ", "\D. ", "[?](?)"
            // there is no need to analyze text for real markdown sequences - we can just replace
            // character, used in markdown
            return strValue
                .Replace("_", "\\_", StringComparison.Ordinal)
                // escape * instead of ** as MS implementation works not like documented
                //.Replace("**", "\\**")
                .Replace("*", "\\*", StringComparison.Ordinal)
                .Replace("- ", "\\- ", StringComparison.Ordinal)
                // for D. we should escape dot
                .Replace(". ", "\\. ", StringComparison.Ordinal)
                .Replace("](", "\\](", StringComparison.Ordinal)
                // not documented and not formatted, but disappears from text if not escaped
                .Replace("`", "\\`", StringComparison.Ordinal)
                ;
        }

        return input;
    }

    private static object JsonPrettify(IReadOnlyList<object> args)
    {
        var sb = new StringBuilder();
        AppendJson(sb, args[0] as JsonNode ?? JsonSerializer.SerializeToNode(args[0]), level: 0);
        return sb.ToString();
    }

    // Custom formatter, because Utf8JsonWriter supports neither the Teams newline nor the indentation character
    // we need, and it escapes characters outside of the BMP (e.g. emoji)
    private static void AppendJson(StringBuilder sb, JsonNode? node, int level)
    {
        switch (node)
        {
            case JsonObject { Count: > 0 } obj:
                _ = sb.Append('{');
                var separator = string.Empty;
                foreach (var (name, value) in obj)
                {
                    AppendNewLine(sb.Append(separator), level + 1);
                    AppendJsonString(sb, name);
                    AppendJson(sb.Append(": "), value, level + 1);
                    separator = ",";
                }

                AppendNewLine(sb, level);
                _ = sb.Append('}');
                break;
            case JsonArray { Count: > 0 } array:
                _ = sb.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    AppendNewLine(i > 0 ? sb.Append(',') : sb, level + 1);
                    AppendJson(sb, array[i], level + 1);
                }

                AppendNewLine(sb, level);
                _ = sb.Append(']');
                break;
            case JsonValue when node.GetValueKind() == JsonValueKind.String:
                AppendJsonString(sb, node.Deserialize<string>()!);
                break;
            default:
                // null, number, boolean or empty container
                _ = sb.Append(node?.ToJsonString() ?? "null");
                break;
        }
    }

    // Teams newline, followed by indentation with a non-trimmed invisible character (U+2800 BRAILLE PATTERN BLANK)
    private static void AppendNewLine(StringBuilder sb, int level)
    {
        _ = sb.Append("\n\n").Append('\u2800', level * 2);
    }

    private static void AppendJsonString(StringBuilder sb, string value)
    {
        _ = sb.Append('"');

        foreach (var chr in value)
        {
            _ = chr switch
            {
                '"' => sb.Append("\\\""),
                '\\' => sb.Append(@"\\"),
                '\n' => sb.Append("\\n"),
                '\r' => sb.Append("\\r"),
                '\t' => sb.Append("\\t"),
                '\b' => sb.Append("\\b"),
                '\f' => sb.Append("\\f"),
                < ' ' or '\u0085' or '\u2028' or '\u2029' => sb.Append(CultureInfo.InvariantCulture, $"\\u{(int)chr:x4}"),
                _ => sb.Append(chr),
            };
        }

        _ = sb.Append('"');
    }

    private static object ColorUri(IReadOnlyList<object> args)
    {
        if (args[0] is string { Length: 6 } color
            && byte.TryParse(color.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var red)
            && byte.TryParse(color.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var green)
            && byte.TryParse(color.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var blue))
        {
            var key = (red, green, blue);

            if (!_colors.TryGetValue(key, out var uri))
            {
                ReadOnlySpan<byte> image =
                [
                    0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00,
                    0x01, 0x00, 0x80, 0x00, 0x00, red, green, blue,
                    0x00, 0x00, 0x00, 0x21, 0xf9, 0x04, 0x00, 0x00,
                    0x00, 0x00, 0x00, 0x2c, 0x00, 0x00, 0x00, 0x00,
                    0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x44,
                    0x01, 0x00, 0x3b,
                ];

                // supported formats by AdaptiveCard: PNG, JPEG and GIF
                // GIF is easiest to generate and smallest one
                uri = $"data:image/gif;base64,{Convert.ToBase64String(image)}";
                _colors[key] = uri;
            }

            return uri;
        }

        return string.Empty;
    }
}