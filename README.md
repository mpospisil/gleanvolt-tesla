# Gleanvolt Tesla plugins

[Gleanvolt](https://github.com/mpospisil/gleanvolt) charges an electric car from your own solar power. It reaches a
charger or a car through a **plugin**: a small program for one device family. This repository holds the plugins for a
Tesla: one that steers a Tesla Wall Connector and the car on it, and one that reads a Tesla's battery and charging
state. A fix to either ships here without a Gleanvolt release.

## The plugins

Each plugin's README is its setup page: what you need, how to start the plugin, and what it does.

| Plugin | Kind | What it is for | Status |
|---|---|---|---|
| [tesla-wallconnector](tesla-wallconnector/README.md) | Charger | A Tesla Wall Connector (Gen 3 or Universal): reads it over the LAN, and starts, stops and sets the current on the car over Bluetooth | Expected, not yet run on a device |
| [tesla](tesla/README.md) | Car | A Tesla's battery level, range and charging state, read over Bluetooth, beside any charger plugin | Expected, not yet run on a device |

**Verified** would mean run on a real installation; **expected** means built from the public descriptions of the
devices and not yet run on one. Every test here is synthetic.

## Two ways to reach the car

The Wall Connector's own API only reports, and a Tesla is steered over Bluetooth. Both plugins therefore talk to the car
through a small device within Bluetooth reach of where it parks. Pick one on the plugin's page.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/two-ways-to-reach-the-car-dark.svg">
  <img src="docs/two-ways-to-reach-the-car.svg" width="100%"
       alt="Two ways to reach the car. 1: TeslaBleHttpProxy on a Linux machine within Bluetooth reach of the car, here the same machine as Gleanvolt and both plugins. 2: Gleanvolt anywhere on the network, an ESP32 in the garage within Bluetooth reach. In both, the Wall Connector only reports its status; start, stop and current always go to the car.">
</picture>

| | TeslaBleHttpProxy | An ESP32 |
|---|---|---|
| What it is | A container on a Linux machine with Bluetooth, such as a Raspberry Pi | A classic ESP32 board you flash with ESPHome |
| Pick it when | A Pi or server already stands near the car | The garage has no computer |
| Set-up | [tesla-wallconnector/README.md](tesla-wallconnector/README.md#teslablehttpproxy) | [esphome/README.md](esphome/README.md) |

[`docker/compose.example.yml`](docker/compose.example.yml) runs the proxy and both plugins together.

## Releases

Each plugin is released on its own, by a tag `<name>-v<version>` such as `tesla-v1.0.0`, through
[gleanvolt-plugin-release](https://github.com/mpospisil/gleanvolt-plugin-release), as an image (`linux/amd64`,
`linux/arm64`), a `.deb` (amd64, arm64) and a self-contained zip (`win-x64`, `linux-x64`, `linux-arm64`). Gleanvolt
1.5 or later.

| Plugin | Image | Page |
|---|---|---|
| tesla-wallconnector | `ghcr.io/mpospisil/gleanvolt-plugin-tesla-wallconnector` | 8112 |
| tesla | `ghcr.io/mpospisil/gleanvolt-plugin-tesla` | 8113 |

## Layout

```
tesla-wallconnector/   the charger plugin: a solution of its own, src/ and tests/
tesla/                 the car plugin: the same
link/                  the Bluetooth link both plugins share (proxy and ESP32 clients), with its tests
esphome/               the ESP32's ESPHome configuration and its README
docker/                the images' Dockerfile and a compose example
```

Each plugin's solution includes `link/`, so either is built and tested on its own. Nothing outside the repository is
referenced but the packages from nuget.org.

## Building

```sh
dotnet test tesla-wallconnector/Gleanvolt.Plugin.TeslaWallConnector.slnx   # one plugin, with the link tests
dotnet test tesla/Gleanvolt.Plugin.Tesla.slnx
dotnet test Gleanvolt.Tesla.slnx -c Release                                # everything
```

The packages come from nuget.org (`GleanvoltSdkVersion` in `Directory.Build.props`). To build against ones not released
yet, pack them from Gleanvolt's source into `artifacts/feed/`, which `NuGet.config` also reads:

```sh
cd ../gleanvolt
for p in Gleanvolt.Modbus Gleanvolt.Providers.Contracts Gleanvolt.Providers.Client Gleanvolt.Providers.Server \
         Gleanvolt.Providers.Testing Gleanvolt.Plugins.Hosting Gleanvolt.Devices.Abstractions Gleanvolt.Devices.Hosting \
         Gleanvolt.Chargers.Hosting Gleanvolt.Cars.Hosting; do
  dotnet pack src/$p -c Release -p:Version=1.5.1-preview.1 -o ../gleanvolt-tesla/artifacts/feed
done
cd ../gleanvolt-tesla
NUGET_PACKAGES=$PWD/artifacts/packages dotnet test Gleanvolt.Tesla.slnx
```

Restore a local pack into a package folder of its own (`NUGET_PACKAGES`, git-ignored): in the shared cache it would
stand in for the released package of the same version long after that is on nuget.org.

An image is built from the repository root, for example
`docker build -f docker/Dockerfile --build-arg PLUGIN=Tesla --build-arg PORT=8113 -t gleanvolt-plugin-tesla .`

## Licence

MIT, see `LICENSE`. The plugins talk to, but do not include, two components you run yourself:
[TeslaBleHttpProxy](https://github.com/wimaha/TeslaBleHttpProxy) (Apache-2.0) and
[esphome-tesla-ble](https://github.com/yoziru/esphome-tesla-ble) (AGPL-3.0), which the ESP32's configuration pulls in.
Each keeps its own licence. `THIRD-PARTY-NOTICES.md` lists what the plugins build on.
