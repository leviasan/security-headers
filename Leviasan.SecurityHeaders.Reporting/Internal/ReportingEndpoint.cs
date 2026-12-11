using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Leviasan.StructuredFieldValues;

namespace Leviasan.SecurityHeaders.Reporting.Internal
{
    /// <summary>
    /// Represents a reporting endpoint with an <see href="https://www.rfc-editor.org/rfc/rfc9651.html#section-4.1.1.3">RFC 9651</see> key name and a URL reference.
    /// </summary>
    /// <remarks>
    /// Validates that the name is a valid RFC 9651 key and that the URL is a valid absolute or relative reference.
    /// Absolute URLs must use the <c>https</c> scheme, or the <c>http</c> scheme with a loopback host, since reports are delivered with an HTTP <c>POST</c> request
    /// to a <see href="https://www.w3.org/TR/2023/CRD-secure-contexts-20231110/#is-origin-trustworthy">potentially trustworthy</see> URL; absolute values are stored in normalized absolute URI string form.
    /// The stored value is a valid <see href="https://www.rfc-editor.org/rfc/rfc3986#section-4.1">RFC 3986 URI-reference</see> without a fragment, which the Reporting API requires,
    /// and contains only printable ASCII characters, as required for an <see href="https://www.rfc-editor.org/rfc/rfc9651.html#section-3.3.3">sf-string</see>:
    /// an internationalized host of an absolute URL is converted to its IDNA (punycode) form, and other characters that are not allowed in a URI-reference are percent-encoded as UTF-8.
    /// </remarks>
    internal sealed class ReportingEndpoint
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ReportingEndpoint"/> class from the specified name and URL.
        /// </summary>
        /// <remarks>Absolute URLs are normalized to their absolute URI string representation with an IDNA host; the fragment is removed; characters that are not allowed in a URI-reference are percent-encoded as UTF-8.</remarks>
        /// <param name="name">A reporting endpoint identifier formatted as a valid RFC 9651 key.</param>
        /// <param name="path">An absolute or relative URL reference for the reporting endpoint.</param>
        /// <exception cref="ArgumentException">
        /// The <paramref name="name"/> or <paramref name="path"/> is empty or whitespace.
        /// -or- The <paramref name="name"/> is not a valid RFC 9651 key.
        /// -or- The <paramref name="path"/> is not a valid URL reference.
        /// -or- An absolute <paramref name="path"/> does not use the <c>https</c> scheme, or the <c>http</c> scheme with a loopback host.
        /// -or- The <paramref name="path"/> contains user information or consists of a fragment only.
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
            if (!UriReferenceComparer.TryResolve(path, out Uri? resolved))
            {
                throw new ArgumentException("The value must be an absolute or relative URL reference", nameof(path));
            }
            if (UriReferenceComparer.TryCreateAbsolute(path, out Uri? absolute) && !IsDeliverable(absolute))
            {
                throw new ArgumentException("The value must be an https URL, or an http URL with a loopback host, since reports are delivered with an HTTP POST request", nameof(path));
            }
            if (resolved.UserInfo.Length > 0)
            {
                throw new ArgumentException("The value must not contain user information (user name or password), since the header is sent with every response", nameof(path));
            }

            string value = RemoveFragment(absolute is null ? path : ToIdnAbsoluteUri(absolute));
            if (value.Length == 0)
            {
                throw new ArgumentException("The value must not consist of a fragment only", nameof(path));
            }

            Name = name;
            Path = EscapeToUriReference(value, absolute is not null);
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
        /// Determines whether reports can be delivered to an absolute URI.
        /// </summary>
        /// <remarks>
        /// Reports are delivered with a fetch <c>POST</c> request, which fails for any scheme other than <c>http</c> and <c>https</c> (for example <c>wss</c>),
        /// and the URL must be <see href="https://www.w3.org/TR/2023/CRD-secure-contexts-20231110/#is-origin-trustworthy">potentially trustworthy</see>.
        /// </remarks>
        /// <param name="uri">The URI to evaluate.</param>
        /// <returns><see langword="true"/> if the URI uses the <c>https</c> scheme, or the <c>http</c> scheme with a loopback host; otherwise, <see langword="false"/>.</returns>
        private static bool IsDeliverable(Uri uri) => uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && IsLoopback(uri.Host));
        /// <summary>
        /// Determines whether a host represents a loopback endpoint, as <see href="https://www.w3.org/TR/2023/CRD-secure-contexts-20231110/#is-origin-trustworthy">Secure Contexts</see> defines it.
        /// </summary>
        /// <remarks>
        /// An IP address is loopback when it is in <c>127.0.0.0/8</c> or is <c>::1</c>. <see cref="IPAddress.IsLoopback(IPAddress)"/> also treats an IPv4-mapped address
        /// such as <c>::ffff:127.0.0.1</c> as loopback, while Secure Contexts accepts only <c>::1/128</c>, so it is not used for IPv6 addresses.
        /// </remarks>
        /// <param name="host">The host name or IP address to evaluate.</param>
        /// <returns><see langword="true"/> if the host is <c>localhost</c>, a subdomain of <c>.localhost</c>, or a loopback IP address; otherwise, <see langword="false"/>.</returns>
        private static bool IsLoopback(ReadOnlySpan<char> host)
        {
            host = host.TrimEnd('.');
            return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
                || (IPAddress.TryParse(host, out IPAddress? address)
                    && (address.AddressFamily == AddressFamily.InterNetwork ? IPAddress.IsLoopback(address) : address.Equals(IPAddress.IPv6Loopback)));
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
        /// Removes the fragment, which the browser does not send when it delivers reports.
        /// </summary>
        /// <remarks>An unescaped <c>#</c> in a URI reference always starts the fragment.</remarks>
        /// <param name="value">The URI reference.</param>
        /// <returns>The URI reference without the fragment.</returns>
        private static string RemoveFragment(string value)
        {
            int index = value.IndexOf('#', StringComparison.Ordinal);
            return index < 0 ? value : value[..index];
        }
        /// <summary>
        /// Percent-encodes, as UTF-8, every character that is not allowed in an <see href="https://www.rfc-editor.org/rfc/rfc3986#section-4.1">RFC 3986 URI-reference</see>.
        /// </summary>
        /// <remarks>
        /// Unreserved characters, <c>%</c> followed by two hexadecimal digits, reserved characters and <c>[</c> and <c>]</c> in the authority (an IPv6 host) are kept;
        /// any other character, including a space, <c>" &lt; &gt; ^ ` { | }</c>, a <c>%</c> that does not start a percent-encoded octet and a character outside ASCII, is percent-encoded.
        /// A <c>\</c> before the query is replaced with <c>/</c>, as the <see href="https://url.spec.whatwg.org/#concept-url-parser">URL parser</see> of the browser does for an <c>http</c> or <c>https</c> URL.
        /// The URL host parser percent-decodes a host before the IDNA conversion, so an internationalized host of a network-path reference (<c>//host/path</c>) keeps its meaning.
        /// </remarks>
        /// <param name="value">The URI reference without a fragment.</param>
        /// <param name="absolute"><see langword="true"/> if <paramref name="value"/> is an absolute URI; otherwise, <see langword="false"/>.</param>
        /// <returns>The URI reference that contains only characters allowed in a URI-reference.</returns>
        private static string EscapeToUriReference(string value, bool absolute)
        {
            int authorityStart = absolute ? value.IndexOf("://", StringComparison.Ordinal) + 3 : value.StartsWith("//", StringComparison.Ordinal) ? 2 : 0;
            int authorityEnd = authorityStart == 0 ? 0 : value.AsSpan(authorityStart).IndexOfAny("/?\\") is int end and >= 0 ? authorityStart + end : value.Length;

            bool query = false;
            Span<byte> utf8 = stackalloc byte[4];
            StringBuilder builder = new(value.Length);
            for (int index = 0; index < value.Length;)
            {
                _ = Rune.DecodeFromUtf16(value.AsSpan(index), out Rune rune, out int length);
                if (IsAllowed(value, index, rune, index >= authorityStart && index < authorityEnd))
                {
                    _ = builder.Append((char)rune.Value);
                }
                else if (rune.Value == '\\' && !query)
                {
                    _ = builder.Append('/');
                }
                else
                {
                    foreach (byte octet in utf8[..rune.EncodeToUtf8(utf8)])
                    {
                        _ = builder.Append('%').Append(octet.ToString("X2", CultureInfo.InvariantCulture));
                    }
                }
                query |= rune.Value == '?';
                index += length;
            }
            return builder.ToString();
        }
        /// <summary>
        /// Determines whether a character may appear unencoded at the specified position of a URI-reference.
        /// </summary>
        /// <param name="value">The URI reference.</param>
        /// <param name="index">The position of <paramref name="rune"/> in <paramref name="value"/>.</param>
        /// <param name="rune">The character to evaluate.</param>
        /// <param name="authority"><see langword="true"/> if the character is in the authority component; otherwise, <see langword="false"/>.</param>
        /// <returns><see langword="true"/> if the character is allowed; otherwise, <see langword="false"/>.</returns>
        private static bool IsAllowed(string value, int index, Rune rune, bool authority) => rune.Value switch
        {
            '%' => index + 2 < value.Length && char.IsAsciiHexDigit(value[index + 1]) && char.IsAsciiHexDigit(value[index + 2]),
            '[' or ']' => authority,
            _ => rune.IsAscii && (char.IsAsciiLetterOrDigit((char)rune.Value) || "-._~:/?@!$&'()*+,;=".Contains((char)rune.Value, StringComparison.Ordinal)),
        };
    }
}