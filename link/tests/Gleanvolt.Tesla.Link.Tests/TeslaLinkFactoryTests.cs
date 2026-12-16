using Gleanvolt.Plugins;
using Gleanvolt.Providers.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace Gleanvolt.Tesla.Link.Tests;

public sealed class TeslaLinkFactoryTests : IDisposable
{
    private const string Section = "Tesla";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gleanvolt-tesla-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private TeslaLinkFactory Factory(params (string Key, string Value)[] configured)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configured.Select(pair => new KeyValuePair<string, string?>($"{Section}:{pair.Key}", pair.Value)))
            .Build();
        var plugin = new PluginInfo("tesla", "Tesla", Section, 8113) { PageAssembly = typeof(TeslaLinkFactory).Assembly };
        var settings = new PluginSettings(new ProviderSecretStore(_directory), configuration, plugin);
        return new TeslaLinkFactory(settings, new StubHttpClientFactory(), Section, new FakeTimeProvider());
    }

    [Fact]
    public async Task No_backend_chosen_gives_a_link_that_fails_NotSetUp()
    {
        var link = Factory().Create();

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => link.ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.NotSetUp, error.Failure);
    }

    [Fact]
    public async Task Proxy_without_a_VIN_is_NotSetUp()
    {
        var link = Factory(("Backend", "proxy"), ("ProxyUrl", "http://192.168.2.20:8080"), ("Vin", "")).Create();

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => link.ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.NotSetUp, error.Failure);
    }

    [Fact]
    public void Proxy_backend_is_chosen_by_the_setting()
    {
        var factory = Factory(("Backend", "proxy"), ("ProxyUrl", "http://192.168.2.20:8080"), ("Vin", "LRW123"));

        Assert.IsType<ProxyLink>(factory.Create());
        Assert.Equal(TeslaBackend.Proxy, factory.Options.Backend);
        Assert.Equal(new Uri("http://192.168.2.20:8080"), factory.Options.ProxyUrl);
        Assert.Equal("LRW123", factory.Options.Vin);
    }

    [Fact]
    public void EspHome_backend_is_chosen_by_the_setting()
    {
        var factory = Factory(("Backend", "esphome"), ("EspHomeUrl", "http://tesla-ble.local"), ("EspHomeUser", "admin"));

        Assert.IsType<EspHomeLink>(factory.Create());
        Assert.Equal(TeslaBackend.EspHome, factory.Options.Backend);
        Assert.Equal("admin", factory.Options.EspHomeUser);
    }

    [Fact]
    public void The_EspHome_password_comes_from_the_secret_store()
    {
        var configuration = new ConfigurationBuilder().Build();
        var plugin = new PluginInfo("tesla", "Tesla", Section, 8113) { PageAssembly = typeof(TeslaLinkFactory).Assembly };
        var settings = new PluginSettings(new ProviderSecretStore(_directory), configuration, plugin);
        Assert.True(settings.Get("espHomePassword").Save("s3cret"));

        var factory = new TeslaLinkFactory(settings, new StubHttpClientFactory(), Section, new FakeTimeProvider());

        Assert.Equal("s3cret", factory.Options.EspHomePassword);
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}

public sealed class TeslaLinkClientsTests
{
    [Theory]
    [InlineData(TeslaLinkFactory.ProxyClientName)]
    [InlineData(TeslaLinkFactory.EspHomeClientName)]
    public void The_link_clients_give_up_after_30_s_not_HttpClients_100(string name)
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddTeslaLinkClients();
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);

        var client = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IHttpClientFactory>(provider).CreateClient(name);

        Assert.Equal(TimeSpan.FromSeconds(30), client.Timeout);
    }
}
