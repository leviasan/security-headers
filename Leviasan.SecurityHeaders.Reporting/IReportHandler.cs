using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Leviasan.SecurityHeaders.Reporting
{
    /// <summary>
    /// Defines a handler for processing report envelopes received by a reporting endpoint.
    /// </summary>
    public interface IReportHandler
    {
        /// <summary>
        /// Gets the report type this handler processes, which is compared case-sensitively to the <c>type</c> member of each report envelope.
        /// </summary>
        string Type { get; }
        /// <summary>
        /// Gets the media type this handler processes, which is compared case-insensitively to the <c>Content-Type</c> header of the request.
        /// </summary>
        string MediaType => MediaTypeNames.ReportsJson;

        /// <summary>
        /// Processes a report envelope received by a reporting endpoint.
        /// </summary>
        /// <param name="report">The report envelope to process.</param>
        /// <param name="context">The HTTP context associated with the current request.</param>
        /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
        /// <returns>A value task that represents the asynchronous operation.</returns>
        ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken);
    }
}