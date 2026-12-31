using System.Net;

namespace Bytex.Data.Tests;

public sealed partial class S3RequestTests
{
    public sealed class BatchTwoListingTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Issue3518_XmlDeclarationsAfterKeepAliveWhitespaceAreReadable(bool bucket)
        {
            var (store, wire) = Store();
            using (store)
            {
                const string heading = " \r\n\n<?xml version=\"1.0\"?>";
                if (bucket)
                {
                    wire.Status = HttpStatusCode.Conflict;
                    wire.Response = heading + "<Error><Code>BucketAlreadyOwnedByYou</Code></Error>";
                    Assert.Null(await Record.ExceptionAsync(() => store.CreateBucketIfMissingAsync()));
                }
                else
                {
                    wire.Response = heading + "<ListBucketResult><Contents><Key>catalog/items/a</Key><Size>1</Size></Contents></ListBucketResult>";
                    Assert.Null(Record.Exception(() => Assert.Equal("items/a", Assert.Single(store.List("items")).Key)));
                }
            }
        }

        [Fact]
        public void Issue4594_AListingCannotEscapeIntoASiblingDirectory()
        {
            var (store, wire) = Store();
            using (store)
            {
                wire.Response = "<ListBucketResult><Contents><Key>catalog/a/file</Key><Size>1</Size></Contents>" +
                    "<Contents><Key>catalog/ab/file</Key><Size>2</Size></Contents></ListBucketResult>";
                Assert.Throws<InvalidDataException>(() => store.List("a"));
            }
        }

        [Theory]
        [InlineData("<Contents><Key>catalog/a/../outside</Key><Size>5</Size></Contents>")]
        [InlineData("<IsTruncated>false</IsTruncated><IsTruncated>true</IsTruncated>")]
        [InlineData("<NextContinuationToken>one</NextContinuationToken><NextContinuationToken>two</NextContinuationToken>")]
        public void Issue4822_RejectUnsafeKeysOrAmbiguousPaginationBeforeAnotherRequest(string content)
        {
            var (store, wire) = Store();
            using (store)
            {
                wire.Response = $"<ListBucketResult>{content}</ListBucketResult>";
                Assert.Throws<InvalidDataException>(() => store.List("a"));
                Assert.Single(wire.Requests);
            }
        }
    }
}
