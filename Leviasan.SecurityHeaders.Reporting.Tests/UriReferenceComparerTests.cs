namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class UriReferenceComparerTests
    {
        public static TheoryData<string, string> Equivalent => new()
        {
            { "https://example.com/r", "https://example.com/r" },
            { "HTTPS://EXAMPLE.COM/r", "https://example.com/r" },
            { "https://example.com:443/r", "https://example.com/r" },
            { "https://example.com/a/../r", "https://example.com/r" },
            { "https://user@example.com/r", "https://example.com/r" },
            { "https://example.com/r#fragment", "https://example.com/r" },
            { "/a/../r", "/r" },
            { "/a/./r", "/a/r" },
            { "https://example.com/%7Euser", "https://example.com/~user" },
            { "https://example.com/my%20r", "https://example.com/my r" },
            { "https://user:password@example.com/r#x", "https://example.com/r#y" },
            { "/%7Euser", "/~user" },
            { "/r#fragment", "/r" },
        
            // RFC 3986 §6.2.2.1
            { "https://example.com/%2f", "https://example.com/%2F" },
            { "https://example.com/%7e", "https://example.com/~" },
            { "/%2f", "/%2F" },
        
            // Encoded dot-segment normalization
            { "https://example.com/a/%2e%2E/r", "https://example.com/r" },
            { "/a/%2E%2E/r", "/r" },
            { "/a/.%2e/r", "/r" },
        
            // Invalid % treated as literal %
            { "https://example.com/%zz", "https://example.com/%25zz" },
            { "https://example.com/a%", "https://example.com/a%25" },
            { "https://example.com/a%z1", "https://example.com/a%25z1" },
            { "https://example.com/a%1z", "https://example.com/a%251z" },
        
            // Same kind of relative references resolving to the same URI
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
        
            // Backslash before query behaves as slash
            { "/a\\b", "/a/b" },
            { "a\\b", "a/b" },
            { "/\\example.com/r", "//example.com/r" },
        
            // IPv6 hex case-insensitive
            { "https://[2001:DB8::1]/r", "https://[2001:db8::1]/r" },
            { "https://[FE80::ABCD]/r", "https://[fe80::abcd]/r" },
        
            // Absolute-path references with equivalent dot-segment normalization
            { "/a/.", "/a/" },
            { "/a/..", "/" },
            { "/a/b/../../c", "/c" },
            { "/a/./b/../c", "/a/c" },
        
            // Dot-segments in fragment do not affect URI comparison
            { "/a/b#/../c", "/a/b" },

            // Fragment is ignored during comparison
            { "/path", "/path#" },
            { "/path#", "/path#section" },

            // RFC 3986 §5.4.2 - redundant dot-segments
            { "./../r", "../r" },
            { "./r/.", "r/" },
            { "r/./s", "r/s" },
            { "r/../s", "s" },
            
            // Dot-segments with ordinary path parameters
            { "r;x=1/./s", "r;x=1/s" },
            { "r;x=1/../s", "s" },
        };

        public static TheoryData<string, string> Different => new()
        {
            { "https://example.com/R", "https://example.com/r" },
            { "https://example.com/r?a=1", "https://example.com/r?a=2" },
            { "https://example.com:8443/r", "https://example.com/r" },
            { "http://localhost/r", "https://localhost/r" },
            { "https://example.com/r", "/r" },
            { "//example.com/r", "https://example.com/r" },
            { "/R", "/r" },
            { "https://example.com/r?A", "https://example.com/r?a" },
            { "/r?a=1", "/r?a=2" },
        
            // Encoded slash is not a segment separator
            { "https://example.com/a%2Fb", "https://example.com/a/b" },
            { "/a%2Fb", "/a/b" },
        
            // Relative references that differ depending on the base URI
            { "r", "/r" },
            { "?q=1", "/?q=1" },
            { "?q=1", "r?q=1" },
            { "", "." },
            { "", "?" },
            { "../r", "/r" },
            { "../r", "r" },
            { "../../r", "../r" },
            { "//example.com/r", "/r" },
        
            // RFC 3986 reserved characters
            { "https://example.com/a%3Fb", "https://example.com/a?b" },
            { "https://example.com/a%23b", "https://example.com/a#b" },
            { "https://example.com/a%40b", "https://example.com/a@b" },
            { "https://example.com/a%3Ab", "https://example.com/a:b" },
            { "https://example.com/a%26b", "https://example.com/a&b" },
            { "https://example.com/a%3Db", "https://example.com/a=b" },
            { "https://example.com/a%2Bb", "https://example.com/a+b" },
            { "https://example.com/a%3Bb", "https://example.com/a;b" },
        
            // Relative references resolving to different URIs
            { "a/b/../../c", "../c" },
        
            // Dot-segments in query are not normalized as path segments
            { "/a/b?path=/../c", "/a/b?path=/c" },

            // Empty path segments must be preserved
            { "/a//b", "/a/b" },
            
            // Only complete "." and ".." segments are dot-segments
            { "/a/.../b", "/a/b" },
            { "/a/..../b", "/a/b" },
            { "/a/.hidden/b", "/a/b" },
            { "/a/..hidden/b", "/a/b" },

            // Undefined and empty query are different
            { "/path", "/path?" },

            // A scheme-bearing reference is not a relative-path reference
            { "http:g", "g" },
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
