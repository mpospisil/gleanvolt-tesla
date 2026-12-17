# Tesla Wall Connector for Gleanvolt

The Tesla Wall Connector (Gen 3 or Universal), for a Tesla. A charger plugin for [Gleanvolt](https://github.com/mpospisil/gleanvolt): Gleanvolt decides when
and how fast the car charges, and this plugin reads the Wall Connector and commands the car. MIT.

The Wall Connector cannot be steered over your network: its local API only reports (its vitals). So the plugin does
both halves. It **reads** the Wall Connector's vitals over the LAN, and it **commands the Tesla itself** (start, stop,
current) over Bluetooth, through a small device near the car: a computer running TeslaBleHttpProxy, or an ESP32.

**Expected, not verified on hardware.** Written from the public descriptions of the Wall Connector's vitals and of the
two Bluetooth backends; every test is synthetic. Run it in `ChargeControl:DryRun` first, record a session (below) and attach the
recording to an issue.

## Before you start

- A Wall Connector **Gen 3 or Universal**, with a **fixed address** in your router.
- **Power sharing off**: with the Wall Connector in a load-sharing group, the plugin does not know what the others do.
- A **Tesla with Phone Key** (the car takes the plugin's Bluetooth key as a phone key).
- **One Tesla per installation.** The plugin steers one car, and the Wall Connector does not say which car is plugged in
  (see "What it does").
- **Gleanvolt's minimum charging current 5 A or more**: the plugin never sets less than 5 A. A setpoint below it pauses
  the charge instead.
- **A Bluetooth link to the car** (next section), within Bluetooth reach of where the car parks.
- **Gleanvolt 1.5.0 or later**.

## Choose how Gleanvolt reaches the car

Either backend does the same job; pick one on the plugin's page.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../docs/two-ways-to-reach-the-car-dark.svg">
  <img src="../docs/two-ways-to-reach-the-car.svg" width="100%"
       alt="Two ways to reach the car. 1: TeslaBleHttpProxy on a Linux machine within Bluetooth reach of the car, here the same machine as Gleanvolt and both plugins. 2: Gleanvolt anywhere on the network, an ESP32 in the garage within Bluetooth reach. In both, the Wall Connector only reports its status; start, stop and current always go to the car.">
</picture>

| | TeslaBleHttpProxy | An ESP32 |
|---|---|---|
| What it is | [wimaha/TeslaBleHttpProxy](https://github.com/wimaha/TeslaBleHttpProxy), a container on a Linux machine with Bluetooth | A classic ESP32 board you flash with ESPHome |
| Good for | A Raspberry Pi or server already near the car | A garage with no computer: the ESP32 sits by the car |
| Set-up | Below | [`../esphome/README.md`](../esphome/README.md) |

### TeslaBleHttpProxy

Run it with Docker on a machine with Bluetooth that is within reach of the car (a Raspberry Pi 3 or later will do):

```yaml
services:
  tesla-ble-proxy:
    image: wimaha/tesla-ble-http-proxy:2.5.0
    container_name: tesla-ble-proxy
    restart: unless-stopped
    # How the container reaches the machine's Bluetooth adapter.
    privileged: true
    network_mode: host
    environment:
      # The proxy has no login of its own: anyone who can reach it can charge or stop the car. Loopback only, for the
      # plugins on this machine. To pair from another machine, open it for that while (":8080" listens on every
      # address), and set it back after.
      - httpListenAddress=127.0.0.1:8080
    volumes:
      - /var/run/dbus:/var/run/dbus
      # The key pair the proxy makes for itself: keep it, or you pair again.
      - tesla-ble-keys:/key

volumes:
  tesla-ble-keys:
```

`privileged`, host networking and the D-Bus mount are how the container reaches the machine's Bluetooth adapter.
The `/key` volume holds the key pair the proxy makes for itself: keep it, or you pair again.

Pair it with the car once, following the proxy's own instructions: sit in the car with your key card, ask the proxy to
send its key to the VIN, and tap the card on the console when the car asks. Pair it as a **Charging Manager** key: that
role can start and stop charging and set the current, and cannot unlock or drive the car. It takes one of the car's
**three phone-key slots**.

The proxy has **no login of its own**: anyone who can reach it can charge or stop your car.

- On the **same machine as Gleanvolt's plugin**, bind it to `127.0.0.1` only, and enter `http://127.0.0.1:8080` on the
  plugin's page. With host networking the proxy listens on port 8080; its environment variable `httpListenAddress`
  (default `:8080`, all addresses) sets where: `httpListenAddress=127.0.0.1:8080`, as in
  [`docker/compose.example.yml`](../docker/compose.example.yml), limits it to the loopback address. Open it (for
  example `:8080`) only while you pair from another machine, or limit it with the machine's firewall.
- On another machine, allow port 8080 from the plugin's machine only.
- **Never expose it to the internet**, with a port forward or otherwise.

### An ESP32

Flash and pair it following [`../esphome/README.md`](../esphome/README.md), then enter its address, web user and web
password on the plugin's page.

## Run it

### Docker (Linux, a Raspberry Pi, a NAS)

```sh
docker run -d --name gleanvolt-plugin-tesla-wallconnector --restart unless-stopped --network host \
  -v gleanvolt-plugin-tesla-wallconnector:/data \
  -e Gleanvolt__Endpoint=http://localhost:8090 \
  ghcr.io/mpospisil/gleanvolt-plugin-tesla-wallconnector:latest
```

`--network host` lets the page reach the Wall Connector, and the car's backend, on your LAN and puts it on port 8112. Run it on the same machine
as Gleanvolt, or set `Gleanvolt__Endpoint` to Gleanvolt's address and `Gleanvolt__PageUrl` to the page's address as your
browser reaches it (`http://<this machine>:8112/`).

`Gleanvolt__Token` is optional. Without it the plugin asks to be paired, and you accept it in Gleanvolt (see "Set it up").

### Debian, Ubuntu, Raspberry Pi OS (.deb)

```sh
curl -fsSL https://github.com/mpospisil/gleanvolt-plugin-release/releases/latest/download/install.sh | sudo sh -s -- --repo mpospisil/gleanvolt-tesla --port 8112 tesla-wallconnector
```

This installs the newest `gleanvolt-plugin-tesla-wallconnector` package and starts its systemd service at once (amd64
and arm64). Run it again to upgrade. The page is on port 8112. Settings are in
`/etc/gleanvolt-plugin-tesla-wallconnector/plugin.env`, data in `/var/lib/gleanvolt-plugin-tesla-wallconnector`. Check it with
`systemctl status gleanvolt-plugin-tesla-wallconnector` and `journalctl -u gleanvolt-plugin-tesla-wallconnector`.

This plugin lives outside the installer's list of built-in plugins, hence `--repo` (and `--port`, so the installer checks
the port is free). Only one charger plugin is installed at a time: installing another `.deb` replaces it. The installer
does not know this plugin is a charger, so it checks only for a Docker copy of this same plugin: stop and remove any
other charger plugin running in Docker yourself first.

### From the zip (Windows, Linux)

Download `gleanvolt-plugin-tesla-wallconnector-<version>-<platform>.zip` (`win-x64`, `linux-x64` or `linux-arm64`) from the
[releases](https://github.com/mpospisil/gleanvolt-tesla/releases) and unpack it. It holds one folder named for the
platform, such as `linux-arm64/`; run from inside it:

```sh
./Gleanvolt.Plugin.TeslaWallConnector --Gleanvolt:Endpoint=http://localhost:8090
```

On Windows, `Gleanvolt.Plugin.TeslaWallConnector.exe`. Nothing needs .NET installed. The settings it saves go to
`data/` beside it; `--DataDirectory=<path>` puts them elsewhere. There is no winget package yet.

## Set it up

1. Start the plugin, then accept it in Gleanvolt: **Settings → Plugins** (or the setup Wizard) lists it
   as asking to be paired. Press **Accept**. The **Charger** row then shows connected, with an **Open** link to this
   plugin's page.
2. On the page, type the Wall Connector's address and port (80), then **Save and check**. The page says whether a car is
   plugged in.
3. Set the **maximum current** (6 to 80 A, as wired and fused) and the **phases** (1 or 3). The Wall Connector reports
   neither.
4. Under **Car link**, choose the backend, enter its address (and the car's VIN for the proxy; the web user and password
   for the ESP32), **Save**, then **Test the link**. It says whether the backend answers, and whether the car is awake;
   it never wakes the car, and gives up after 15 seconds. The page cannot tell whether the key is paired: an awake car
   with a battery level on the Test means it is paired (a sleeping car says only that it sleeps; try again when it is
   awake).
5. Start a charging mode on Gleanvolt's **Charging plan**, in **dry run** first (below).

Gleanvolt remembers the first charger plugin it accepts and lets in no other; to switch, stop the old one and press
**Forget** beside it under **Settings → Plugins**.

## What it does

- **Reads never touch the car.** The Wall Connector's vitals answer within a second or two; reading never wakes the Tesla.
- **Commands go to the car.** Before each one the plugin reads fresh vitals, then talks to the Tesla over Bluetooth, within 9 seconds.
- **Minimum 5 A.** A setpoint below 5 A is a **pause**: the car is stopped, and reads as suspended by the charger
  rather than finished. A setpoint raised again writes the current first, then starts charging.
- **No vehicle on the Wall Connector: commands fail.** With no car plugged in there is nothing to start or set. The page's
  last command says so.
- **The wrong-car check.** The Wall Connector does not say which car is on it. Before a start or a current change the
  plugin asks the Tesla whether its charge cable is in. A sleeping Tesla is **woken once**. If the cable is not in, another car is
  on the Wall Connector: the page warns, nothing is sent to the Tesla, and every start and current change is refused
  **until the Wall Connector reports no vehicle** (the car is unplugged). For the first **60 seconds after a plug-in** the
  car may not have reported its cable yet: a command that would depend on it fails with "The car has not reported its
  cable yet; trying again." and nothing is sent or remembered as the wrong car.
- **A stop or pause reaches the Tesla only when the Tesla is the car charging.** If nothing flows, or another car is on
  the Wall Connector, it is only remembered. A sleeping Tesla is read, never woken for a stop.
- **The car starting by itself is reported, not overridden.** A Tesla starts on plug-in, on its schedule, or from
  its app. Current flowing against a pause or stop makes the plugin forget the pause or stop and report what happens;
  Gleanvolt then decides again.
- **A 30-second grace after the plugin's own stop**: the car ramping down is not mistaken for a car that started by itself.
- **The pause and stop are not kept across a restart.** Gleanvolt decides again. A Tesla keeps a stop by itself, so a
  current change on a car that reads stopped also starts it (unless Gleanvolt has stopped charging).
- **The last command (log)** on the page is the plugin's English log text: what was asked and how it ended.
- **A recording for testers.** **Start recording** on the page records every exchange with the Wall Connector and the
  car backend, as sent and as received, for 15 minutes while Gleanvolt runs as usual. The car's VIN shows as `VIN` in it,
  and passwords are left out. **Download** it and attach it to an
  [issue](https://github.com/mpospisil/gleanvolt-tesla/issues): it is how hardware nobody here has gets verified.

## Dry run first

Before Gleanvolt steers the car for real, start it in `ChargeControl:DryRun`. Gleanvolt then logs what it would ask and
sends nothing, and you can check the page: the Wall Connector's state, the link's test, and that the wrong-car check sees
your Tesla. Then turn it off, and start with a short charge you watch.

## What is not known yet

- **The 5 A floor.** Tesla's usual minimum is 5 A; the Wall Connector and your car may differ. A car that refuses 5 A shows
  as the last command failing.
- **How long a sleeping car takes to wake.** The plugin waits for the wake within the command's 9 seconds; a car that takes
  longer fails that command, and the next one finds it awake.
- **The Wall Connector's `evse_state` numbers.** The page and Gleanvolt show it as the Wall Connector sends it.

## Configuration

Every setting can be given on the command line (`--Section:Key=value`), in the environment (`Section__Key=value`) or with
`dotnet user-secrets` from the source tree. What is saved on the page wins over it.

| Key | Default | What it is |
|---|---|---|
| `Gleanvolt:Endpoint` | `http://localhost:8090` | Gleanvolt's address |
| `Gleanvolt:Token` | | An optional token; without it the plugin asks to be paired |
| `Gleanvolt:PageUrl` | from `Urls` | The page's address as your browser reaches it |
| `Urls` | `http://localhost:8112` | Where the page listens |
| `DataDirectory` | `data` | Where the saved settings and the page's keys are kept, owner-only |
| `TeslaWallConnector:Host` | | The Wall Connector's address, until one is saved on the page |
| `TeslaWallConnector:MaxCurrentAmps` | `16` | The highest current the installation allows (6 to 80) |
| `TeslaWallConnector:Phases` | `3` | 1 or 3 |
| `TeslaWallConnector:Backend` | | `proxy` or `esphome` |
| `TeslaWallConnector:ProxyUrl`, `Vin` | | The proxy's address and the car's VIN |
| `TeslaWallConnector:EspHomeUrl`, `EspHomeUser` | | The ESP32's address and web user; its password is saved on the page |
