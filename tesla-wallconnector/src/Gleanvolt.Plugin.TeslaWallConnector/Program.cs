using Gleanvolt.Chargers;
using Gleanvolt.Plugin.TeslaWallConnector;
using Gleanvolt.Tesla.Link;

// The Tesla Wall Connector (Gen 3) as a Gleanvolt charger plugin: readings from its local vitals, commands through the
// car over Bluetooth (TeslaBleHttpProxy or an ESP32 running ESPHome). See README.md.

var plugin = new PluginInfo("tesla-wallconnector", "Tesla Wall Connector", "TeslaWallConnector", Port: 8112, DefaultDevicePort: 80);
var builder = PluginHost.CreateBuilder<TeslaWallConnectorCharger>(args, plugin);

builder.Services.AddSingleton<TeslaWallConnectorOptions>();
builder.Services.AddSingleton(provider => new WallConnectorClient(
    provider.GetRequiredService<IHttpClientFactory>(),
    provider.GetRequiredService<PluginSettings>(),
    provider.GetRequiredService<TeslaWallConnectorOptions>().RequestTimeout));
builder.Services.AddSingleton(provider => new TeslaLinkFactory(
    provider.GetRequiredService<PluginSettings>(),
    provider.GetRequiredService<IHttpClientFactory>(),
    TeslaWallConnectorOptions.SectionName,
    provider.GetRequiredService<TimeProvider>()));

// Each recorded while a recording runs.
builder.Services.AddHttpClient(WallConnectorClient.HttpClientName).AddHttpMessageHandler<RecordingHandler>();
builder.Services.AddHttpClient(TeslaLinkFactory.ProxyClientName).AddHttpMessageHandler<RecordingHandler>();
builder.Services.AddHttpClient(TeslaLinkFactory.EspHomeClientName).AddHttpMessageHandler<RecordingHandler>();

PluginHost.Build(builder).Run();
