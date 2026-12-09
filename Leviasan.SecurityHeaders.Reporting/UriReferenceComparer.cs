using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Leviasan.SecurityHeaders.Reporting
{
    /// <summary>
    /// Compares URI references (absolute or relative) for equality per <see href="https://www.rfc-editor.org/rfc/rfc3986#section-6.2.2.1">RFC 3986 §6.2.2.1</see>:
    /// the <c>scheme</c> and <c>host</c> components are case-insensitive.
    /// Absolute references are compared with <see cref="Uri.Equals(Uri?)"/>, which additionally normalizes default ports,
    /// dot-segments and percent-encoding, and ignores userinfo and fragment; the path and query remain case-sensitive.
    /// Relative references are resolved against a common base URI and compared the same way (dot-segments, percent-encoding and fragment);
    /// a relative reference never equals an absolute one.
    /// </summary>
    public sealed class UriReferenceComparer : IEqualityComparer<string>
    {
        /// <summary>
        /// Gets the singleton <see cref="UriReferenceComparer"/> instance.
        /// </summary>
        public static UriReferenceComparer Instance { get; } = new();
        /// <summary>
        /// A dummy base URI used to resolve relative references for comparison.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private static readonly Uri DummyBaseUri = new("https://uri-reference.invalid/");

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
        /// Determines whether the specified objects are equal and refer to the same URI, per <see href="https://www.rfc-editor.org/rfc/rfc3986#section-6.2.2.1">RFC 3986 §6.2.2.1</see>.
        /// </summary>
        /// <remarks>
        /// Absolute references are compared as <see cref="Uri"/> values. Relative references are resolved against a common base URI and compared as <see cref="Uri"/> values;
        /// they have no scheme/authority component of their own, so their path and query remain case-sensitive. A relative and an absolute reference never compare equal to each other.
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

            bool xIsAbsolute = TryCreateAbsolute(x, out Uri? xAbsolute);
            bool yIsAbsolute = TryCreateAbsolute(y, out Uri? yAbsolute);
            return xIsAbsolute && yIsAbsolute
                ? xAbsolute!.Equals(yAbsolute)
                : !xIsAbsolute && !yIsAbsolute && Uri.TryCreate(DummyBaseUri, x, out Uri? xResolved)
                && Uri.TryCreate(DummyBaseUri, y, out Uri? yResolved)
                && xResolved.Equals(yResolved);
        }
        /// <summary>
        /// Returns a hash code for the specified object consistent with <see cref="Equals(string, string)"/>:
        /// absolute references are hashed via their normalized <see cref="Uri"/>; relative references are
        /// hashed after resolving against the same dummy base URI used by <see cref="Equals(string, string)"/>.
        /// </summary>
        /// <param name="obj">The uri for which a hash code is to be returned.</param>
        /// <returns>A hash code for the specified object.</returns>
        /// <exception cref="ArgumentNullException">The <paramref name="obj"/> is <see langword="null"/>.</exception>
        public int GetHashCode([DisallowNull] string obj)
        {
            ArgumentNullException.ThrowIfNull(obj);
            return TryCreateAbsolute(obj, out Uri? absolute)
                ? absolute.GetHashCode()
                : Uri.TryCreate(DummyBaseUri, obj, out Uri? resolved) ? resolved.GetHashCode() : obj.GetHashCode(StringComparison.Ordinal);
        }
    }
}