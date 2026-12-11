using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Leviasan.SecurityHeaders.Reporting
{
    /// <summary>
    /// Compares URI references (absolute or relative) for equivalence per <see href="https://www.rfc-editor.org/rfc/rfc3986#section-6.2.2">RFC 3986 §6.2.2</see>:
    /// the <c>scheme</c> and <c>host</c> components and the hexadecimal digits of a percent-encoded octet are case-insensitive (§6.2.2.1),
    /// a percent-encoded unreserved character equals the character itself (§6.2.2.2), and dot-segments are removed (§6.2.2.3).
    /// Absolute references are compared with <see cref="Uri.Equals(Uri?)"/>, which additionally normalizes default ports,
    /// and ignores userinfo and fragment; the path and query remain case-sensitive.
    /// Relative references are equal only when they resolve to the same URI against any base URI, so references of different kinds
    /// (network-path <c>//host/path</c>, absolute-path <c>/path</c>, relative-path <c>path</c> and an empty path such as <c>?query</c>) are never equal,
    /// and the <c>..</c> segments of a relative-path reference that go above the base are kept; the fragment is ignored.
    /// A relative reference never equals an absolute one. A <c>\</c> before the query of a relative reference is treated as <c>/</c>,
    /// as the <see href="https://url.spec.whatwg.org/#concept-url-parser">URL parser</see> of the browser does for an <c>http</c> or <c>https</c> base URL.
    /// </summary>
    public sealed class UriReferenceComparer : IEqualityComparer<string>
    {
        /// <summary>
        /// Gets the singleton <see cref="UriReferenceComparer"/> instance.
        /// </summary>
        public static UriReferenceComparer Instance { get; } = new();

        /// <summary>
        /// The origin of the dummy base URI.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private const string DummyOrigin = "https://uri-reference.invalid";
        /// <summary>
        /// A dummy base URI used to resolve relative references.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private static readonly Uri DummyBaseUri = new(DummyOrigin + "/");
        /// <summary>
        /// The dummy directory under which the normalized path of a relative-path reference is placed.
        /// </summary>
        /// <remarks>It keeps an empty first segment of the normalized path (<c>a/..//b</c> → <c>/b</c>) from being taken as an authority.</remarks>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private const string RelativePathBase = DummyOrigin + "/relative-path/";

        /// <summary>
        /// Determines whether the specified objects are equal and refer to the same URI, per <see href="https://www.rfc-editor.org/rfc/rfc3986#section-6.2.2">RFC 3986 §6.2.2</see>.
        /// </summary>
        /// <remarks>
        /// Absolute references are compared as <see cref="Uri"/> values. Relative references are equal when they are of the same kind and resolve to the same URI against any base URI;
        /// they have no scheme/authority component of their own, so their path and query remain case-sensitive. A relative and an absolute reference never compare equal to each other.
        /// A reference that is not a valid absolute or relative reference equals only the same string.
        /// </remarks>
        /// <param name="x">The first object of type T to compare.</param>
        /// <param name="y">The second object of type T to compare.</param>
        /// <returns><see langword="true"/> if the specified objects are equal and refer to the same URI; otherwise, <see langword="false"/>.</returns>
        public bool Equals(string? x, string? y)
        {
            if (string.Equals(x, y, StringComparison.Ordinal))
            {
                return true;
            }
            if (x is null || y is null)
            {
                return false;
            }
            return TryCreateKey(x, out ReferenceKey xKey) && TryCreateKey(y, out ReferenceKey yKey) && xKey.Equals(yKey);
        }
        /// <summary>
        /// Returns a hash code for the specified object consistent with <see cref="Equals(string, string)"/>:
        /// a valid reference is hashed via its normalized form; any other string is hashed as an ordinal string.
        /// </summary>
        /// <param name="obj">The uri for which a hash code is to be returned.</param>
        /// <returns>A hash code for the specified object.</returns>
        /// <exception cref="ArgumentNullException">The <paramref name="obj"/> is <see langword="null"/>.</exception>
        public int GetHashCode([DisallowNull] string obj)
        {
            ArgumentNullException.ThrowIfNull(obj);
            return TryCreateKey(obj, out ReferenceKey key) ? key.GetHashCode() : obj.GetHashCode(StringComparison.Ordinal);
        }

        /// <summary>
        /// Tries to create an absolute URI from a URI reference.
        /// </summary>
        /// <remarks>
        /// <see cref="Uri"/> may parse a rooted path such as <c>/reports</c> (Unix-like systems) or <c>//host/path</c> (all platforms) as an absolute <c>file:</c> URI.
        /// Per <see href="https://www.rfc-editor.org/rfc/rfc3986#section-4.2">RFC 3986 §4.2</see> these are relative references (path-absolute and network-path), so they are never treated as absolute here.
        /// </remarks>
        /// <param name="reference">The URI reference to parse.</param>
        /// <param name="uri">When the method returns <see langword="true"/>, the absolute URI; otherwise <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if <paramref name="reference"/> is an absolute URI; otherwise, <see langword="false"/>.</returns>
        internal static bool TryCreateAbsolute(string reference, [NotNullWhen(true)] out Uri? uri)
        {
            if (reference.StartsWith('/'))
            {
                uri = null;
                return false;
            }
            return Uri.TryCreate(reference, UriKind.Absolute, out uri);
        }
        /// <summary>
        /// Tries to resolve a URI reference to an absolute URI, using a common base URI for a relative reference.
        /// </summary>
        /// <param name="reference">The URI reference to resolve.</param>
        /// <param name="uri">When the method returns <see langword="true"/>, the resolved absolute URI; otherwise <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if <paramref name="reference"/> is a valid absolute or relative reference; otherwise, <see langword="false"/>.</returns>
        internal static bool TryResolve(string reference, [NotNullWhen(true)] out Uri? uri)
        {
            return TryCreateAbsolute(reference, out uri) || Uri.TryCreate(DummyBaseUri, reference, out uri);
        }
        /// <summary>
        /// Tries to create the normalized form of a URI reference.
        /// </summary>
        /// <param name="reference">The URI reference.</param>
        /// <param name="key">When the method returns <see langword="true"/>, the normalized form of <paramref name="reference"/>; otherwise, the default value.</param>
        /// <returns><see langword="true"/> if <paramref name="reference"/> is a valid absolute or relative reference; otherwise, <see langword="false"/>.</returns>
        private static bool TryCreateKey(string reference, out ReferenceKey key)
        {
            // The fragment is ignored for equivalence, so it is removed before normalization and resolution
            int fragmentStart = reference.IndexOf('#', StringComparison.Ordinal);
            string value = NormalizePercentEncoding(fragmentStart < 0 ? reference : reference[..fragmentStart]);
            // The reference is resolved against a dummy base URI, so that relative references are normalized and compared as absolute URIs
            if (TryCreateAbsolute(value, out Uri? absolute))
            {
                key = new ReferenceKey(ReferenceKind.Absolute, 0, absolute);
                return true;
            }
            // The reference is a relative reference, so it is resolved by hand to avoid the quirks of Uri.TryCreate with a relative reference and a base URI
            int queryStart = value.IndexOf('?', StringComparison.Ordinal);
            string path = (queryStart < 0 ? value : value[..queryStart]).Replace('\\', '/');
            string query = queryStart < 0 ? string.Empty : value[queryStart..];
            // The reference is resolved by hand (RFC 3986 §5.2.2), so that the resolution does not depend on how Uri combines a relative reference with a base
            int climbs = 0;
            ReferenceKind kind;
            string resolvedString;
            if (path.StartsWith("//", StringComparison.Ordinal))
            {
                kind = ReferenceKind.NetworkPath;
                resolvedString = DummyBaseUri.Scheme + ":" + path + query;
            }
            else if (path.StartsWith('/'))
            {
                kind = ReferenceKind.AbsolutePath;
                resolvedString = DummyOrigin + path + query;
            }
            else if (path.Length == 0)
            {
                kind = ReferenceKind.EmptyPath;
                resolvedString = DummyOrigin + "/" + query;
            }
            else
            {
                kind = ReferenceKind.RelativePath;
                resolvedString = RelativePathBase + RemoveDotSegments(path, out climbs) + query;
            }
            // The resolved reference is parsed as an absolute URI, so that it can be compared with other references
            if (Uri.TryCreate(resolvedString, UriKind.Absolute, out Uri? resolved))
            {
                key = new ReferenceKey(kind, climbs, resolved);
                return true;
            }
            key = default;
            return false;
        }
        /// <summary>
        /// Normalizes the percent-encoded octets per <see href="https://www.rfc-editor.org/rfc/rfc3986#section-6.2.2.1">RFC 3986 §6.2.2.1 and §6.2.2.2</see>:
        /// an octet that encodes an unreserved character is decoded, and the hexadecimal digits of any other octet are upper-cased.
        /// </summary>
        /// <remarks>A <c>%</c> that is not followed by two hexadecimal digits is kept as is.</remarks>
        /// <param name="value">The URI reference.</param>
        /// <returns>The URI reference with normalized percent-encoded octets.</returns>
        private static string NormalizePercentEncoding(string value)
        {
            if (!value.Contains('%', StringComparison.Ordinal))
            {
                return value;
            }
            StringBuilder builder = new(value.Length);
            for (int index = 0; index < value.Length; index++)
            {
                if (value[index] == '%' && index + 2 < value.Length && char.IsAsciiHexDigit(value[index + 1]) && char.IsAsciiHexDigit(value[index + 2]))
                {
                    char decoded = (char)byte.Parse(value.AsSpan(index + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
                    _ = char.IsAsciiLetterOrDigit(decoded) || decoded is '-' or '.' or '_' or '~'
                        ? builder.Append(decoded)
                        : builder.Append('%').Append(char.ToUpperInvariant(value[index + 1])).Append(char.ToUpperInvariant(value[index + 2]));
                    index += 2;
                }
                else
                {
                    _ = builder.Append(value[index]);
                }
            }
            return builder.ToString();
        }
        /// <summary>
        /// Removes the dot-segments of the path of a relative-path reference, as <see href="https://www.rfc-editor.org/rfc/rfc3986#section-5.2.4">RFC 3986 §5.2.4</see>
        /// does after the path is merged with the base path, but without the base path: a <c>..</c> segment that goes above the base is counted instead of being applied.
        /// </summary>
        /// <remarks>A <c>.</c> or <c>..</c> last segment leaves a trailing slash (<c>a/..</c> resolves to the directory of the base URI).</remarks>
        /// <param name="path">The path of a relative-path reference.</param>
        /// <param name="climbs">When the method returns, the number of <c>..</c> segments that go above the base.</param>
        /// <returns>The path without dot-segments.</returns>
        private static string RemoveDotSegments(string path, out int climbs)
        {
            climbs = 0;
            string[] segments = path.Split('/');
            List<string> output = [with(segments.Length)];
            for (int index = 0; index < segments.Length; index++)
            {
                string segment = segments[index];
                if (segment is not "." and not "..")
                {
                    output.Add(segment);
                    continue;
                }
                if (segment == "..")
                {
                    if (output.Count > 0)
                    {
                        output.RemoveAt(output.Count - 1);
                    }
                    else
                    {
                        climbs++;
                    }
                }
                if (index == segments.Length - 1)
                {
                    output.Add(string.Empty);
                }
            }
            return string.Join('/', output);
        }

        /// <summary>
        /// The kind of a URI reference, per <see href="https://www.rfc-editor.org/rfc/rfc3986#section-4.2">RFC 3986 §4.1 and §4.2</see>.
        /// </summary>
        private enum ReferenceKind
        {
            /// <summary>
            /// An absolute URI (<c>https://host/path</c>).
            /// </summary>
            Absolute,
            /// <summary>
            /// A network-path reference (<c>//host/path</c>).
            /// </summary>
            NetworkPath,
            /// <summary>
            /// An absolute-path reference (<c>/path</c>).
            /// </summary>
            AbsolutePath,
            /// <summary>
            /// A relative-path reference (<c>path</c>).
            /// </summary>
            RelativePath,
            /// <summary>
            /// A reference with an empty path (<c>?query</c> or an empty string), which resolves to the path of the base URI.
            /// </summary>
            EmptyPath,
        }
        /// <summary>
        /// The normalized form of a URI reference.
        /// </summary>
        /// <param name="Kind">The kind of the reference.</param>
        /// <param name="Climbs">The number of <c>..</c> segments of a relative-path reference that go above the base; otherwise, zero.</param>
        /// <param name="Uri">The reference resolved against the dummy base URI; the path of a relative-path reference is placed under a dummy directory without its dot-segments.</param>
        private readonly record struct ReferenceKey(ReferenceKind Kind, int Climbs, Uri Uri);
    }
}