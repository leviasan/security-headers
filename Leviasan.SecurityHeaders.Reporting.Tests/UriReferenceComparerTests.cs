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
            // RFC 3986 §6.2.2.1: the hexadecimal digits of a percent-encoded octet are case-insensitive
            { "https://example.com/%2f", "https://example.com/%2F" },
            { "https://example.com/%7e", "https://example.com/~" },
            { "/%2f", "/%2F" },
            // RFC 3986 §6.2.2.2 and §6.2.2.3: a percent-encoded "." is a dot-segment too
            { "https://example.com/a/%2e%2E/r", "https://example.com/r" },
            { "/a/%2E%2E/r", "/r" },
            { "/a/.%2e/r", "/r" },
            // a "%" that does not start a percent-encoded octet is the "%" character itself
            { "https://example.com/%zz", "https://example.com/%25zz" },
            { "https://example.com/a%", "https://example.com/a%25" },
            { "https://example.com/a%z1", "https://example.com/a%25z1" },
            { "https://example.com/a%1z", "https://example.com/a%251z" },
            // relative references of the same kind that resolve to the same URI against any base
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
            // "\" before the query is "/", as the URL parser of the browser treats it
            { "/a\\b", "/a/b" },
            { "a\\b", "a/b" },
            { "/\\example.com/r", "//example.com/r" },
            { "/%3f", "/%3F" },
            { "/%26", "/%26" },
            { "/%3d", "/%3D" },
            // IPv6 hexadecimal letters are case-insensitive
            { "https://[2001:DB8::1]/r", "https://[2001:db8::1]/r" },
            { "https://[FE80::ABCD]/r", "https://[fe80::abcd]/r" },
            // relative references that resolve to the same URI only against some base URIs (on the page /page or /a/page)
            { "/a/.", "/a/" },
            { "/a/..", "/" },
            { "a/.", "a/" },
            { "a/..", "./" },
            { "/a/b/../../c", "/c" },
            { "/a/./b/../c", "/a/c" },
            { "/a/b?path=/../c", "/a/b?path=/../c" },
            { "/a/b#/../c", "/a/b#/../c" },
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
            // a percent-encoded "/" is not a segment separator
            { "https://example.com/a%2Fb", "https://example.com/a/b" },
            { "/a%2Fb", "/a/b" },
            // relative references that resolve to the same URI only against some base URIs (on the page /page or /a/page)
            { "r", "/r" },
            { "?q=1", "/?q=1" },
            { "?q=1", "r?q=1" },
            { "", "." },
            { "", "?" },
            { "../r", "/r" },
            { "../r", "r" },
            { "../../r", "../r" },
            { "//example.com/r", "/r" },
            // RFC 3986 §6.2.2.2: percent-encoded reserved characters
            // must not be decoded because they may act as delimiters.
            { "https://example.com/a%3Fb", "https://example.com/a?b" },
            { "https://example.com/a%23b", "https://example.com/a#b" },
            { "https://example.com/a%40b", "https://example.com/a@b" },
            { "https://example.com/a%3Ab", "https://example.com/a:b" },
            { "https://example.com/a%26b", "https://example.com/a&b" },
            { "https://example.com/a%3Db", "https://example.com/a=b" },
            { "https://example.com/a%2Bb", "https://example.com/a+b" },
            { "https://example.com/a%3Bb", "https://example.com/a;b" },
            // relative references that resolve to different URIs against any base
            { "a/b/../../c", "../c" },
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
