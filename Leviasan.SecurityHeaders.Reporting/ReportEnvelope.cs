using System.Text.Json;

namespace Leviasan.SecurityHeaders.Reporting
{
    /// <summary>
    /// Represents a report payload and its associated metadata.
    /// </summary>
    /// <param name="Type">The report type.</param>
    /// <param name="Age">The number of milliseconds between the report's timestamp and delivery.</param>
    /// <param name="Url">The URL of the document or worker that generated the report.</param>
    /// <param name="UserAgent">The user agent that generated the report.</param>
    /// <param name="Body">The report body, a JSON object or JSON <c>null</c>, whose shape is defined by <paramref name="Type"/>.</param>
    public sealed record ReportEnvelope(string Type, long Age, string? Url, string? UserAgent, JsonElement Body);
}