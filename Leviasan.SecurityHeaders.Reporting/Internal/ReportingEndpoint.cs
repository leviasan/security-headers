using System;
using System.Globalization;
using System.Net;
using System.Text;
using Leviasan.StructuredFieldValues;

namespace Leviasan.SecurityHeaders.Reporting.Internal
{
    /// <summary>
    /// Represents a reporting endpoint with an <see href="https://www.rfc-editor.org/rfc/rfc9651.html#section-4.1.1.3">RFC 9651</see> key name and a URL reference.
    /// </summary>
    /// <remarks>
    /// Validates that the name is a valid RFC 9651 key and that the URL is a valid absolute or relative reference.
    /// Absolute URLs must be <see href="https://www.w3.org/TR/2023/CRD-secure-contexts-20231110/#is-origin-trustworthy">potentially trustworthy</see>, and absolute values are stored in normalized absolute URI string form.
    /// The stored value contains only printable ASCII characters, as required for an <see href="https://www.rfc-editor.org/rfc/rfc9651.html#section-3.3.3">sf-string</see>:
    /// an internationalized host of an absolute URL is converted to its IDNA (punycode) form, and other characters outside printable ASCII are percent-encoded as UTF-8.
    /// </remarks>
    internal sealed class ReportingEndpoint
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ReportingEndpoint"/> class from the specified name and URL.
        /// </summary>
        /// <remarks>Absolute URLs are normalized to their absolute URI string representation with an IDNA host; characters outside printable ASCII are percent-encoded as UTF-8.</remarks>
        /// <param name="name">A reporting endpoint identifier formatted as a valid RFC 9651 key.</param>
        /// <param name="path">An absolute or relative URL reference for the reporting endpoint.</param>
        /// <exception cref="ArgumentException">
        /// The <paramref name="name"/> or <paramref name="path"/> is empty or whitespace.
        /// -or- The <paramref name="name"/> is not a valid RFC 9651 key.
        /// -or- The <paramref name="path"/> is not a valid URL reference.
        /// -or- An absolute <paramref name="path"/> is not potentially trustworthy.
        /// </exception>
        /// <exception cref="ArgumentNullException">The <paramref name="name"/> or <paramref name="path"/> is <see langword="null"/>.</exception>
        public ReportingEndpoint(string name, string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentException.ThrowIfNullOrWhiteSpace(path);

            if (!StructuredFieldSyntax.IsValidKey(name))
            {
                throw new ArgumentException("The value must be a valid RFC 9651 key", nameof(name));
            }
            if (!Uri.TryCreate(path, UriKind.RelativeOrAbsolute, out _))
            {
                throw new ArgumentException("The value must be an absolute or relative URL reference", nameof(path));
            }
            if (UriReferenceComparer.TryCreateAbsolute(path, out Uri? absolute) && !IsPotentiallyTrustworthy(absolute))
            {
                throw new ArgumentException("The value must be a potentially trustworthy URL", nameof(path));
            }

            Name = name;
            Path = EscapeNonPrintableAscii(absolute is null ? path : ToIdnAbsoluteUri(absolute));
        }

        /// <summary>
        /// Gets the endpoint name.
        /// </summary>
        public string Name { get; }
        /// <summary>
        /// Gets the endpoint path at which reports are received.
        /// </summary>
        public string Path { get; }

        /// <summary>
        /// Determines whether a URI is potentially trustworthy.
        /// </summary>
        /// <param name="uri">The URI to evaluate.</param>
        /// <returns><see langword="true"/> if the URI uses the <c>https</c> or <c>wss</c> scheme, or if its host is loopback; otherwise, <see langword="false"/>.</returns>
        private static bool IsPotentiallyTrustworthy(Uri uri) => uri.Scheme is "https" or "wss" || IsLoopback(uri.Host);
        /// <summary>
        /// Determines whether a host represents a loopback endpoint.
        /// </summary>
        /// <param name="host">The host name or IP address to evaluate.</param>
        /// <returns><see langword="true"/> if the host is <c>localhost</c>, a subdomain of <c>.localhost</c>, or a loopback IP address; otherwise, <see langword="false"/>.</returns>
        private static bool IsLoopback(ReadOnlySpan<char> host)
        {
            host = host.TrimEnd('.');
            return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
                || (IPAddress.TryParse(host, out IPAddress? address) && IPAddress.IsLoopback(address));
        }
        /// <summary>
        /// Returns the absolute URI string of a URI with an internationalized host converted to its IDNA (punycode) form.
        /// </summary>
        /// <remarks><see cref="Uri.AbsoluteUri"/> escapes the path, query and user information, but keeps an internationalized host in Unicode.</remarks>
        /// <param name="uri">The absolute URI.</param>
        /// <returns>The absolute URI string.</returns>
        private static string ToIdnAbsoluteUri(Uri uri)
            => uri.HostNameType != UriHostNameType.Dns || string.Equals(uri.Host, uri.IdnHost, StringComparison.Ordinal)
                ? uri.AbsoluteUri
                : new UriBuilder(uri) { Host = uri.IdnHost }.Uri.AbsoluteUri;
        /// <summary>
        /// Percent-encodes, as UTF-8, every character that is not printable ASCII (<c>0x20</c>-<c>0x7E</c>) and therefore cannot appear in an sf-string.
        /// </summary>
        /// <remarks>
        /// The <see href="https://url.spec.whatwg.org/#concept-host-parser">URL host parser</see> percent-decodes a host before the IDNA conversion,
        /// so an internationalized host of a network-path reference (<c>//host/path</c>) keeps its meaning.
        /// </remarks>
        /// <param name="value">The URI reference.</param>
        /// <returns>The URI reference that contains only printable ASCII characters.</returns>
        private static string EscapeNonPrintableAscii(string value)
        {
            StringBuilder builder = new(value.Length);
            Span<byte> utf8 = stackalloc byte[4];
            foreach (Rune rune in value.EnumerateRunes())
            {
                if (rune.Value is >= 0x20 and <= 0x7E)
                {
                    _ = builder.Append((char)rune.Value);
                    continue;
                }
                foreach (byte octet in utf8[..rune.EncodeToUtf8(utf8)])
                {
                    _ = builder.Append('%').Append(octet.ToString("X2", CultureInfo.InvariantCulture));
                }
            }
            return builder.ToString();
        }
    }
}