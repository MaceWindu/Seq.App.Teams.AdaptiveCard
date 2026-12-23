using AdaptiveCards.Templating;
using Seq.Apps;
using Seq.Apps.LogEvents;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Seq.App.Teams;

public sealed partial class TeamsApp
{
    // message envelope, required by Teams; card json is placed between prefix and suffix
    private const string WRAP_PREFIX = """{"type":"message","attachments":[{"contentType":"application/vnd.microsoft.card.adaptive","content":""";
    private const string WRAP_SUFFIX = "}]}";

    private Dictionary<string, object?> BuildPayload(Event<LogEventData> evt)
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            { "Id", evt.Id },
            { "TimeStamp", evt.Timestamp.ToString("O") },
            { "Level", evt.Data.Level.ToString() },
            { "MessageTemplate", evt.Data.MessageTemplate },
            { "Message", evt.Data.RenderedMessage },
            { "Exception", evt.Data.Exception },
            { "Properties", evt.Data.Properties },
            { "EventType", evt.EventType },
            { "AppTitle", App.Title },
            { "InstanceName", Host.InstanceName },
            { "BaseUri", Host.BaseUri },
        };

        foreach (var propertyPath in _excludedProperties)
        {
            RemoveProperty(data, propertyPath);
        }

        if (TraceEnabled)
        {
            _log.Information("Template data: {json}", JsonSerializer.Serialize(data));
        }

        return data;
    }

    private static void RemoveProperty(Dictionary<string, object?> data, List<string> path)
    {
        var current = data;

        foreach (var name in path[..^1])
        {
            if (!current.TryGetValue(name, out var value) || value is not IReadOnlyDictionary<string, object?> nested)
            {
                return;
            }

            // nested objects belong to the event, so remove from a copy
            var copy = new Dictionary<string, object?>(nested, StringComparer.Ordinal);
            current[name] = copy;
            current = copy;
        }

        _ = current.Remove(path[^1]);
    }

    private async Task SendCard(string card)
    {
        var message = WRAP_PREFIX + card + WRAP_SUFFIX;
        using var content = new StringContent(message, Encoding.UTF8, "application/json");
        using var response = await _client!.PostAsync(new Uri(TeamsBaseUrl!), content).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            _log.Error(
                "Could not send Teams message, server replied {StatusCode} {StatusMessage}: {Message}. Request Body: {RequestBody}",
                (int)response.StatusCode,
                response.StatusCode,
                await response.Content.ReadAsStringAsync().ConfigureAwait(false),
                message);
        }
        else if (TraceEnabled)
        {
            _log.Information(
                "Server replied {StatusCode} {StatusMessage}: {Message}",
                (int)response.StatusCode,
                response.StatusCode,
                await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        }
    }

    async Task ISubscribeToAsync<LogEventData>.OnAsync(Event<LogEventData> evt)
    {
        try
        {
            //If the event level is defined and it is not in the list do not log it
            if (_logEventLevels.Count > 0 && !_logEventLevels.Contains(evt.Data.Level))
            {
                return;
            }

            var template = new AdaptiveCardTemplate(string.IsNullOrWhiteSpace(CardTemplate) ? _defaultTemplate : CardTemplate);

            var bodyJson = template.Expand(BuildPayload(evt));

            if (TraceEnabled)
            {
                _log.Information("ActionCard: {json}", bodyJson);
            }

            var warnings = template.GetLastTemplateExpansionWarnings();
            foreach (var warn in warnings)
            {
                _log.Warning("AdaptiveCard template warning: {Warning}", warn);
            }

            await SendCard(bodyJson).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "An error occurred while constructing the request");
        }
    }
}