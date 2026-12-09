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
