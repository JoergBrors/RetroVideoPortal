using Azure.Storage.Blobs.Models;
using RetroVideoPortal.Infrastructure.Storage;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class CorsMergeTests
{
    [Fact]
    public void PortalRuleReplacesOldPortalRulesAndKeepsForeignOnes()
    {
        var portal = new BlobCorsRule { AllowedOrigins = "http://localhost:8080,http://127.0.0.1:8080", AllowedMethods = "PUT" };
        var merged = BlobVideoStorage.MergeCorsRules(
            [new BlobCorsRule { AllowedOrigins = "http://127.0.0.1:8080" }, new BlobCorsRule { AllowedOrigins = "https://other.example" }], portal);
        Assert.Equal(["http://localhost:8080,http://127.0.0.1:8080", "https://other.example"], merged.Select(rule => rule.AllowedOrigins));
    }
}
