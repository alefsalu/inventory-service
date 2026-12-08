using System.Globalization;
using System.Text.Json;
using Serilog.Events;
using Serilog.Formatting;

namespace Inventory.Api.Observability;

public sealed class JsonConsoleLogFormatter : ITextFormatter
{
    public const string ServiceName = "inventory-service";

    public void Format(LogEvent logEvent, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(output);

        string? correlationId = null;
        if (logEvent.Properties.TryGetValue("correlationId", out var propertyValue)
            && propertyValue is ScalarValue scalar
            && scalar.Value is not null)
        {
            correlationId = scalar.Value.ToString();
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("timestamp", logEvent.Timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("level", logEvent.Level.ToString());
            writer.WriteString("message", logEvent.RenderMessage(CultureInfo.InvariantCulture));
            if (correlationId is not null)
            {
                writer.WriteString("correlationId", correlationId);
            }
            else
            {
                writer.WriteNull("correlationId");
            }

            writer.WriteString("service", ServiceName);

            if (logEvent.Exception is not null)
            {
                writer.WriteString("exception", logEvent.Exception.ToString());
            }

            writer.WriteEndObject();
        }

        output.WriteLine(System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
    }
}
