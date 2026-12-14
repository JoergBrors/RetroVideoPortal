using Microsoft.Extensions.Configuration;
using RetroVideoPortal.Infrastructure.Storage;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class StorageModeConfigurationTests
{
    private const string Azure = "https://acct.blob.core.windows.net/";

    private static Dictionary<string, string?> Apply(string mode, string publicEndpoint) =>
        StorageModeConfiguration.Overrides(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:AuthMode"] = mode, ["Storage:BlobEndpoint"] = Azure, ["Storage:PublicBlobEndpoint"] = publicEndpoint
        }).Build(), "http://localhost:11000");

    [Fact]
    public void LocalModeIgnoresAzureValuesLeftInTheAdminFile()
    {
        var values = Apply("ConnectionString", Azure);
        Assert.Equal("http://localhost:11000", values["Storage:PublicBlobEndpoint"]);
        Assert.Equal("false", values["Storage:Sas:RequireHttps"]);
    }

    [Fact]
    public void AzureModeIgnoresLocalValuesLeftInTheAdminFile()
    {
        var values = Apply("Entra", "http://localhost:11000");
        Assert.Equal(Azure, values["Storage:PublicBlobEndpoint"]);
        Assert.Equal("true", values["Storage:Sas:RequireHttps"]);
    }
}
