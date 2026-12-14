using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Xunit;
using RetroVideoPortal.Infrastructure.Security;

namespace RetroVideoPortal.Tests;

public sealed class StorageModeSwitchTests
{
    [Fact]
    public async Task PublicEndpointFollowsTheSelectedStorage()
    {
        var directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(directory, "admin-settings.json");
            await File.WriteAllTextAsync(path, """{"Storage":{"BlobEndpoint":"https://acct.blob.core.windows.net/","PublicBlobEndpoint":"https://acct.blob.core.windows.net/"}}""");
            await File.WriteAllTextAsync(Path.Combine(directory, "azure-storage-identity.json"), """{"mode":"ManagedIdentity","accountName":"acct"}""");
            var service = new AzureStorageIdentityService(
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["DataDirectory"] = directory }).Build(),
                new EphemeralDataProtectionProvider());
            JsonObject Storage() => JsonNode.Parse(File.ReadAllText(path))!["Storage"]!.AsObject();

            await service.SetStorageModeAsync("ConnectionString", default);
            Assert.False(Storage().ContainsKey("PublicBlobEndpoint"));

            await service.SetStorageModeAsync("Entra", default);
            Assert.Equal("https://acct.blob.core.windows.net/", Storage()["PublicBlobEndpoint"]!.GetValue<string>());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
