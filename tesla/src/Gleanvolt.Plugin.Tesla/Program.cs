using Gleanvolt.Cars;
using Gleanvolt.Plugin.Tesla;
using Gleanvolt.Tesla.Link;

// A Tesla as a Gleanvolt car plugin: its battery, charge limit and charging state over Bluetooth (TeslaBleHttpProxy or
// an ESP32 running ESPHome). It never wakes the car. See README.md.

const string Section = "Tesla";

var plugin = new PluginInfo("tesla", "Tesla", Section, Port: 8113);
var builder = CarPluginHost.CreateBuilder<TeslaCar>(args, plugin);

// A Tesla is read more often than the layer's defaults (1 and 10 minutes); the section overrides them. Registered after
// the host's own, so this one is the one the poller and the car get.
var poll = new CarPollOptions { PollInterval = TimeSpan.FromMinutes(1), IdlePollInterval = TimeSpan.FromMinutes(10) };
builder.Configuration.GetSection(Section).Bind(poll);
poll.Validate(Section);
builder.Services.AddSingleton(poll);

builder.Services.AddSingleton(provider => new TeslaLinkFactory(
    provider.GetRequiredService<PluginSettings>(),
    provider.GetRequiredService<IHttpClientFactory>(),
    Section,
    provider.GetRequiredService<TimeProvider>()));

builder.Services.AddHttpClient(TeslaLinkFactory.ProxyClientName);
builder.Services.AddHttpClient(TeslaLinkFactory.EspHomeClientName);

CarPluginHost.Build(builder).Run();
