# Tesla for Gleanvolt

A Tesla's battery level, range and charging state as a car plugin for [Gleanvolt](https://github.com/mpospisil/gleanvolt),
read over Bluetooth. MIT.

It works with **any charger plugin**: a Tesla on a go-e, a Wall Connector or any other charger Gleanvolt supports. Gleanvolt
uses the battery level to plan the charge; this plugin only reads the car.

**Expected, not verified on hardware.** Written from the public descriptions of the two Bluetooth backends; every test is
synthetic.

## What it does

- **Reads the car** over Bluetooth through a small device near it: a computer running TeslaBleHttpProxy, or an ESP32
  running ESPHome. It publishes the battery level, the range, whether a cable is in and whether the car is charging.
- **Never wakes the car.** Waking drains the battery and is not Gleanvolt's decision. While the car sleeps it says nothing
  new: Gleanvolt keeps the last battery level and shows it with its age, and the plugin's page shows the same.
- **Reads every minute** while Gleanvolt has a charging session open or the car says it is charging, and every 10 minutes
  otherwise. A sleeping car costs a Bluetooth request, not a wake.
- **Shows the charge limit on the plugin's page only.** Gleanvolt's car reading has no field for it.
- **Asks you** when no backend is set up or the backend refuses; a link that does not answer (an ESP32 that has not heard from the
  car, a proxy that is down) is reported as unreachable and read again on the next turn.

One Tesla per installation.

## Before you start

- A **Tesla with Phone Key**, and a **Bluetooth link to the car** within reach of where it parks.
- **Gleanvolt 1.5.0 or later**, with **A plugin** chosen under *What reads this car* on Gleanvolt's Car page.

## Set up the Bluetooth link

Either backend does the same job; pick one on the plugin's page, under **Car link**. Setting up TeslaBleHttpProxy (including pairing
the key with the car) is described in the
[Wall Connector plugin's guide](../tesla-wallconnector/README.md#choose-how-gleanvolt-reaches-the-car); the ESP32 in
[`../esphome/README.md`](../esphome/README.md). Both plugins can share the same backend.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../docs/two-ways-to-reach-the-car-dark.svg">
  <img src="../docs/two-ways-to-reach-the-car.svg" width="100%"
       alt="Two ways to reach the car. 1: TeslaBleHttpProxy on a Linux machine within Bluetooth reach of the car, here the same machine as Gleanvolt and both plugins. 2: Gleanvolt anywhere on the network, an ESP32 in the garage within Bluetooth reach. In both, the Wall Connector only reports its status; start, stop and current always go to the car.">
</picture>

On the page: choose the backend, enter its address (and the car's VIN for the proxy; the web user and password for the
ESP32), **Save**, then **Test the link**. The test says whether the backend answers and whether the car is awake; it never
wakes the car, and gives up after 15 seconds. The page cannot tell whether the key is paired: an awake car with a battery
level on the Test means it is paired (a sleeping car says only that it sleeps; try again when it is awake).

## Run it

Docker, the Debian package and the zip work as for the Wall Connector plugin; only the name and the port differ:

```sh
docker run -d --name gleanvolt-plugin-tesla --restart unless-stopped --network host \
  -v gleanvolt-plugin-tesla:/data \
  -e Gleanvolt__Endpoint=http://localhost:8090 \
  ghcr.io/mpospisil/gleanvolt-plugin-tesla:latest
```

```sh
curl -fsSL https://github.com/mpospisil/gleanvolt-plugin-release/releases/latest/download/install.sh | sudo sh -s -- --repo mpospisil/gleanvolt-tesla --port 8113 tesla
```

The page is on port 8113. Start it, then accept it in Gleanvolt under **Settings → Plugins**. Only one car plugin is
installed at a time: installing another `.deb` replaces it. The installer checks only for a Docker copy of this same
plugin, not for another car plugin running in Docker; stop that one yourself. The zips are on the [releases](https://github.com/mpospisil/gleanvolt-tesla/releases) page; run
`Gleanvolt.Plugin.Tesla` from inside the unpacked platform folder. There is no winget package yet.

## Configuration

Every setting can be given on the command line (`--Section:Key=value`), in the environment (`Section__Key=value`) or with
`dotnet user-secrets`. What is saved on the page wins over it.

| Key | Default | What it is |
|---|---|---|
| `Gleanvolt:Endpoint` | `http://localhost:8090` | Gleanvolt's address |
| `Gleanvolt:Token` | | An optional token; without it the plugin asks to be paired |
| `Gleanvolt:PageUrl` | from `Urls` | The page's address as your browser reaches it |
| `Urls` | `http://localhost:8113` | Where the page listens |
| `DataDirectory` | `data` | Where the saved settings and the page's keys are kept, owner-only |
| `Tesla:PollInterval` | `00:01:00` | How often to read while charging or while Gleanvolt has a session open |
| `Tesla:IdlePollInterval` | `00:10:00` | How often to read otherwise |
| `Tesla:Backend` | | `proxy` or `esphome` |
| `Tesla:ProxyUrl`, `Vin` | | The proxy's address and the car's VIN |
| `Tesla:EspHomeUrl`, `EspHomeUser` | | The ESP32's address and web user; its password is saved on the page |

## Building

```sh
dotnet test tesla/Gleanvolt.Plugin.Tesla.slnx
```

---

# Tesla pro Gleanvolt

Úroveň baterie, dojezd a stav nabíjení Tesly jako plugin auta pro [Gleanvolt](https://github.com/mpospisil/gleanvolt),
čtené přes Bluetooth. MIT.

Funguje s **jakýmkoli pluginem nabíječky**: Tesla na go-e, na Wall Connectoru i na jiné nabíječce, kterou Gleanvolt podporuje.
Gleanvolt podle úrovně baterie plánuje nabíjení; tento plugin auto pouze čte.

**Očekávané, na hardwaru neověřené.** Vzniklo podle veřejných popisů obou Bluetooth backendů; všechny testy jsou syntetické.

## Co dělá

- **Čte auto** přes Bluetooth pomocí malého zařízení poblíž: počítače s TeslaBleHttpProxy, nebo ESP32 s ESPHome. Gleanvoltu
  předává úroveň baterie, dojezd, zda je zapojený kabel a zda auto nabíjí.
- **Auto nikdy nebudí.** Probuzení vybíjí baterii a není to rozhodnutí Gleanvoltu. Dokud auto spí, neříká nic nového:
  Gleanvolt si ponechá poslední úroveň baterie a ukazuje ji s jejím stářím, stejně jako stránka pluginu.
- **Čte každou minutu**, když Gleanvolt má otevřené nabíjení nebo auto říká, že nabíjí, jinak každých 10 minut. Spící auto stojí
  jeden požadavek přes Bluetooth, ne probuzení.
- **Limit nabíjení ukazuje jen stránka pluginu.** Údaj o autu, který Gleanvolt přijímá, na něj nemá pole.
- **Vyžádá si vás**, když není nastavený žádný backend nebo ho backend odmítne. Spojení, které neodpovídá (ESP32, které o autu
  dlouho neslyšelo, nebo proxy, která neběží), hlásí jako nedostupné a při dalším čtení to zkusí znovu.

Jedna Tesla na instalaci.

## Než začnete

- **Tesla s Phone Key** a **Bluetooth spojení s autem** v dosahu místa, kde parkuje.
- **Gleanvolt 1.5.0 nebo novější**, na stránce Auto v Gleanvoltu vyberte u položky *Co čte toto auto* možnost **Plugin**.

## Nastavení Bluetooth spojení

Oba backendy dělají totéž; jeden vyberete na stránce pluginu v části **Spojení s autem**. Nastavení TeslaBleHttpProxy (včetně
spárování klíče s autem) je popsané v
[návodu k pluginu Wall Connector](../tesla-wallconnector/README.md#choose-how-gleanvolt-reaches-the-car), ESP32 v
[`../esphome/README.md`](../esphome/README.md). Oba pluginy mohou používat tentýž backend.

Na stránce vyberte backend, zadejte jeho adresu (u proxy i VIN auta, u ESP32 webového uživatele a heslo), dejte **Uložit** a
**Vyzkoušet spojení**. Test řekne, zda backend odpovídá a zda auto bdí; auto nikdy nebudí.

## Spuštění

Docker, balíček Debian i zip fungují jako u pluginu Wall Connector; liší se jen název a port (příkazy výše). Stránka běží na
portu 8113. Plugin spusťte a přijměte ho v Gleanvoltu v **Nastavení → Pluginy**. Najednou se instaluje jen jeden plugin auta.
Winget balíček zatím není.
