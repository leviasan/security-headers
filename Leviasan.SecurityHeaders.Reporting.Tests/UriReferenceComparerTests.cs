
namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class UriReferenceComparerTests
    {
        public static TheoryData<string, string> Equivalent => new()
        {
            // Absolute URI normalization:
            // scheme and host are case-insensitive, default ports are normalized, and dot-segments are removed
            { "https://example.com/r", "https://example.com/r" },
            { "HTTPS://EXAMPLE.COM/r", "https://example.com/r" },
            { "https://example.com:443/r", "https://example.com/r" },
            { "https://example.com/a/../r", "https://example.com/r" },

            // Application-specific comparison policy:
            // UserInfo is ignored by System.Uri URI comparison
            { "https://user@example.com/r", "https://example.com/r" },
            { "https://user:password@example.com/r#x", "https://example.com/r#y" },

            // Fragments are ignored because they are not sent to the server
            { "https://example.com/r#fragment", "https://example.com/r" },
            { "/r#fragment", "/r" },
            { "/a/b#/../c", "/a/b" },
            { "/path", "/path#" },
            { "/path#", "/path#section" },

            // RFC 3986 §6.2.2 - combined syntax-based normalization:
            // scheme and host case normalization, percent-encoding normalization, and dot-segment removal
            { "example://a/b/c/%7Bfoo%7D", "eXAMPLE://a/./b/../b/%63/%7bfoo%7d" },

            // RFC 3986 §6.2.2.1 - percent-encoding hex digits are case-insensitive
            { "https://example.com/%2f", "https://example.com/%2F" },
            { "https://example.com/%7e", "https://example.com/~" },
            { "/%2f", "/%2F" },
            { "/r?q=%2f", "/r?q=%2F" },
            { "https://user%2fname@example.com/r", "https://user%2Fname@example.com/r" },
            { "/%41", "/A" },

            // RFC 3986 §6.2.2.2 - percent-encoding normalization:
            // percent-encoded unreserved characters are decoded
            { "https://example.com/%7Euser", "https://example.com/~user" },
            { "https://example.com/my%20r", "https://example.com/my r" },
            { "/%7Euser", "/~user" },

            // Encoded dot-segments:
            // unreserved percent-encoded dots are decoded before path normalization
            { "https://example.com/a/%2e%2E/r", "https://example.com/r" },
            { "/a/%2E%2E/r", "/r" },
            { "/a/.%2e/r", "/r" },

            // Invalid percent-encoding is treated as a literal percent character
            { "https://example.com/%zz", "https://example.com/%25zz" },
            { "https://example.com/a%", "https://example.com/a%25" },
            { "https://example.com/a%z1", "https://example.com/a%25z1" },
            { "https://example.com/a%1z", "https://example.com/a%251z" },

            // Relative references that produce equivalent keys under the comparer's fixed dummy base URI
            { "//EXAMPLE.com/r", "//example.com/r" },
            { "//example.com/a/../r", "//example.com/r" },
            { "r", "./r" },
            { "a/../r", "r" },
            { "../r", "a/../../r" },
            { "a/..", "./" },
            { "a/.", "a/" },
            { "r?q=1#f", "r?q=1" },
            { "?q=1#f", "?q=1" },
            { "#a", "#b" },

            // Backslash compatibility: backslashes before the query are treated as path separators
            { "/a\\b", "/a/b" },
            { "a\\b", "a/b" },
            { "/\\example.com/r", "//example.com/r" },

            // IPv6 address hexadecimal digits are case-insensitive
            { "https://[2001:DB8::1]/r", "https://[2001:db8::1]/r" },
            { "https://[FE80::ABCD]/r", "https://[fe80::abcd]/r" },

            // Absolute-path references with equivalent dot-segment normalization
            { "/a/../r", "/r" },
            { "/a/./r", "/a/r" },
            { "/a/.", "/a/" },
            { "/a/..", "/" },
            { "/a/b/../../c", "/c" },
            { "/a/./b/../c", "/a/c" },

            // Relative-path references with equivalent dot-segment normalization
            { "./../r", "../r" },
            { "./r/.", "r/" },
            { "r/./s", "r/s" },
            { "r/../s", "s" },

            // Dot-segments are removed without affecting ordinary path parameters
            { "r;x=1/./s", "r;x=1/s" },
            { "r;x=1/../s", "s" },

            // Dot-segment normalization in absolute URIs
            { "https://example.com/a/./b/../c", "https://example.com/a/c" },
            
            // Repeated slashes must be preserved during dot-segment removal
            { "/a//../b", "/a/b" },

            // RFC 3986 §6.2.3 - scheme-based normalization
            // HTTP: an empty path is equivalent to "/"
            { "http://example.com", "http://example.com/" },
            { "http://example.com", "http://example.com:80/" },
            { "http://example.com:/", "http://example.com/" },
            // HTTPS: an empty path is equivalent to "/"
            { "https://example.com", "https://example.com/" },
            { "https://example.com", "https://example.com:443/" },
        };

        public static TheoryData<string, string> Different => new()
        {
            // Path and query are case-sensitive
            { "https://example.com/R", "https://example.com/r" },
            { "/R", "/r" },
            { "https://example.com/r?A", "https://example.com/r?a" },
            { "https://example.com/r?a=1", "https://example.com/r?a=2" },
            { "/r?a=1", "/r?a=2" },

            // Different schemes, ports, or URI-reference kinds
            { "https://example.com:8443/r", "https://example.com/r" },
            { "http://localhost/r", "https://localhost/r" },
            { "https://example.com/r", "/r" },
            { "//example.com/r", "https://example.com/r" },

            // Percent-encoded reserved characters are not decoded:
            // decoding them could change URI structure or interpretation
            { "https://example.com/a%2Fb", "https://example.com/a/b" },
            { "https://example.com/a%3Fb", "https://example.com/a?b" },
            { "https://example.com/a%23b", "https://example.com/a#b" },
            { "https://example.com/a%40b", "https://example.com/a@b" },
            { "https://example.com/a%3Ab", "https://example.com/a:b" },
            { "https://example.com/a%26b", "https://example.com/a&b" },
            { "https://example.com/a%3Db", "https://example.com/a=b" },
            { "https://example.com/a%2Bb", "https://example.com/a+b" },
            { "https://example.com/a%3Bb", "https://example.com/a;b" },
            { "/a%2Fb", "/a/b" },

            // Relative references that produce different keys under the comparer's fixed dummy base URI
            { "r", "/r" },
            { "?q=1", "/?q=1" },
            { "?q=1", "r?q=1" },
            { "", "." },
            { "", "?" },
            { "../r", "/r" },
            { "../r", "r" },
            { "../../r", "../r" },
            { "//example.com/r", "/r" },
            { "a/b/../../c", "../c" },

            // Dot-segments in the query are not path segments
            { "/a/b?path=/../c", "/a/b?path=/c" },

            // Repeated slashes represent empty path segments and are preserved
            { "/a//b", "/a/b" },

            // Only complete "." and ".." path segments are dot-segments.
            // Similar-looking ordinary segments must remain unchanged
            { "/a/.../b", "/a/b" },
            { "/a/..../b", "/a/b" },
            { "/a/.hidden/b", "/a/b" },
            { "/a/..hidden/b", "/a/b" },

            // Undefined and empty query components are different
            { "http://example.com", "http://example.com/?" },
            { "/path", "/path?" },

            // A scheme-bearing reference is not a relative-path reference
            { "http:g", "g" },

            // Protocol-based normalization is not performed.
            // Different paths remain different regardless of possible server redirects
            { "https://example.com/data", "https://example.com/data/" },
        };

        [Fact]
        public void Instance_IsSingleton()
            => Assert.Same(UriReferenceComparer.Instance, UriReferenceComparer.Instance);

        [Theory]
        [MemberData(nameof(Equivalent))]
        public void Equals_WhenEquivalent_ReturnsTrueInBothDirections(string x, string y)
        {
            Assert.True(UriReferenceComparer.Instance.Equals(x, y));
            Assert.True(UriReferenceComparer.Instance.Equals(y, x));
        }

        [Theory]
        [MemberData(nameof(Different))]
        public void Equals_WhenDifferent_ReturnsFalseInBothDirections(string x, string y)
        {
            Assert.False(UriReferenceComparer.Instance.Equals(x, y));
            Assert.False(UriReferenceComparer.Instance.Equals(y, x));
        }

        [Theory]
        [MemberData(nameof(Equivalent))]
        public void GetHashCode_WhenEquivalent_ReturnsSameValue(string x, string y)
            => Assert.Equal(UriReferenceComparer.Instance.GetHashCode(x), UriReferenceComparer.Instance.GetHashCode(y));

        [Fact]
        public void Equals_WhenNull_ReturnsTrueOnlyForTwoNulls()
        {
            Assert.True(UriReferenceComparer.Instance.Equals(null, null));
            Assert.False(UriReferenceComparer.Instance.Equals(null, "/r"));
            Assert.False(UriReferenceComparer.Instance.Equals("/r", null));
        }

        [Fact]
        public void Equals_WhenReferenceIsInvalid_EqualsOnlySameString()
        {
            Assert.True(UriReferenceComparer.Instance.Equals("//bad host/r", "//bad host/r"));
            Assert.False(UriReferenceComparer.Instance.Equals("//bad host/r", "//bad%20host/r"));
            Assert.False(UriReferenceComparer.Instance.Equals("/r", "//bad host/r"));
            Assert.Equal("//bad host/r".GetHashCode(StringComparison.Ordinal), UriReferenceComparer.Instance.GetHashCode("//bad host/r"));
        }

        [Fact]
        public void GetHashCode_WhenNull_ThrowsArgumentNullException()
            => Assert.Throws<ArgumentNullException>(() => UriReferenceComparer.Instance.GetHashCode(null!));

        [Fact]
        public void HashSet_WithComparer_TreatsEquivalentReferencesAsDuplicates()
        {
            HashSet<string> set = new(UriReferenceComparer.Instance) { "HTTPS://Example.com:443/r", "/a/../b" };

            Assert.False(set.Add("https://example.com/r"));
            Assert.False(set.Add("/b"));
            Assert.True(set.Add("https://example.com/R"));
            Assert.Equal(3, set.Count);
        }
    }
}
