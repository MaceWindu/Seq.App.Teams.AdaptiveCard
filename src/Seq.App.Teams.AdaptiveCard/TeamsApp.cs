using Seq.Apps;
using Seq.Apps.LogEvents;
using Serilog;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;

namespace Seq.App.Teams;

[SeqApp("Teams (AdaptiveCard)", Description = "Sends events and notifications to Microsoft Teams.")]
public sealed partial class TeamsApp : SeqApp, ISubscribeToAsync<LogEventData>, IDisposable
{
    private static readonly char[] _propertiesSeparators = ['\r', '\n'];

    // initialized in OnAttached
    private ILogger _log = default!;
    private string _defaultTemplate = default!;
    private HttpClient? _client;
    private HashSet<LogEventLevel> _logEventLevels = [];
    private List<List<string>> _excludedProperties = [];

    // called by the Seq host when the app instance is stopped
    public void Dispose()
    {
        _client?.Dispose();
    }

    private HashSet<LogEventLevel> ParseLogEventLevels(string? levels)
    {
        var result = new HashSet<LogEventLevel>();

        foreach (var name in (levels ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Enum.TryParse(name, ignoreCase: true, out LogEventLevel level) && Enum.IsDefined(level))
            {
                _ = result.Add(level);
            }
            else
            {
                _log.Warning("Unknown event level {Level} in application settings is ignored", name);
            }
        }

        return result;
    }

    private List<List<string>> ParseExcludedProperties(string? properties)
    {
        var result = new List<List<string>>();

        foreach (var line in (properties ?? string.Empty).Split(_propertiesSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var propertyPath = ParsePropertyPath(line);
            if (propertyPath != null)
            {
                result.Add(propertyPath);
            }
            else
            {
                _log.Warning("Invalid excluded property {Property} in application settings is ignored", line);
            }
        }

        return result;
    }

    public static List<string>? ParsePropertyPath(string path)
    {
        path = path.Trim();

        if (path.Length < 2 || path[0] != '[' || path[^1] != ']')
        {
            return null;
        }

        List<string>? properties = null;

        var isInName = true;
        var valid = true;
        var sb = new StringBuilder();
        for (var i = 1; i < path.Length && valid; i++)
        {
            switch (path[i])
            {
                case ']':
                    if (isInName)
                    {
                        (properties ??= []).Add(sb.ToString());
                        sb.Length = 0;
                        isInName = false;
                    }
                    else
                    {
                        valid = false;
                    }
                    break;
                case '[':
                    if (isInName)
                    {
                        _ = sb.Append('[');
                    }
                    else
                    {
                        isInName = true;
                    }
                    break;
                case '\\':
                    valid = isInName && TryAppendEscape(path, sb, ref i);
                    break;
                case '\r':
                case '\n':
                    valid = false;
                    break;
                default:
                    if (isInName)
                    {
                        _ = sb.Append(path[i]);
                    }
                    else
                    {
                        valid = false;
                    }
                    break;
            }
        }

        // still in name: the last bracket is escaped, so the last name is not terminated
        return valid && !isInName ? properties : null;
    }

    // Handles a backslash escape sequence at path[i]; appends the unescaped char to sb,
    // advances i past the escaped char, and returns whether the sequence was valid.
    private static bool TryAppendEscape(string path, StringBuilder sb, ref int i)
    {
        if (path.Length < i + 2)
        {
            return false;
        }

        switch (path[i + 1])
        {
            case 'r':
                _ = sb.Append('\r');
                i++;
                return true;
            case 'n':
                _ = sb.Append('\n');
                i++;
                return true;
            case ']':
            case '\\':
                _ = sb.Append(path[i + 1]);
                i++;
                return true;
            default:
                return false;
        }
    }
}