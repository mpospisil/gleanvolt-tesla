# The ESP32 in the garage

`tesla-ble-gleanvolt.yaml` turns a classic ESP32 (an ESP32-DevKitC V4, board `esp32dev`) into Gleanvolt's Bluetooth
link to a Tesla. It runs [ESPHome](https://esphome.io) with
[yoziru/esphome-tesla-ble](https://github.com/yoziru/esphome-tesla-ble), pinned to one commit, and Gleanvolt's Tesla
plugin talks to it over Wi-Fi through ESPHome's web server. Put it within Bluetooth reach of where the car parks.

The component is AGPL-3.0. ESPHome fetches it from GitHub when it builds the firmware; none of its code is in this
repository.

## Flash it

1. Install ESPHome (`pip install esphome`, or its Docker image `ghcr.io/esphome/esphome`), version 2026.11.3 or newer.
2. Copy `secrets.example.yaml` to `secrets.yaml` in this folder and fill it in: your Wi-Fi, a fallback hotspot
   password, a new API encryption key (`openssl rand -base64 32` makes one), the car's VIN and Bluetooth MAC (an Android
   BLE scanner app shows the MAC; iPhone apps cannot), and a user and password for the ESP32's web page. ESPHome refuses
   the file until the key and the web password are your own. Never commit `secrets.yaml`.
3. Connect the ESP32 by USB and run `esphome run tesla-ble-gleanvolt.yaml`. Later updates can go over Wi-Fi the same
   way.

## Pair it with the car

1. Open `http://<the ESP32's address>/` and log in with the web user and password.
2. Sit in the car with your key card, press **Pair BLE Key** on the page, and tap the card on the console when the
   car asks.
3. The car's **Asleep**, **Battery** and **Charging** values appear on the page within a minute of the car waking.

The key is paired as a **charging manager**: it can start and stop charging and set the current and limit, and it
cannot unlock or drive the car. It takes one of the car's three phone-key slots.

## Then, in Gleanvolt

On the Tesla plugin's page, choose the ESP32 backend and enter `http://<the ESP32's address>`, the web user and the
web password. The page's check reads the ESP32's ESPHome version.

The web password must not start or end with a space: Gleanvolt trims the settings it saves.

When the ESP32 loses its Bluetooth connection to the car (the car drove off, or is out of reach), its page keeps showing
the last values it heard. Gleanvolt does not take those as current: it reads the **BLE Signal** sensor first, and while
that has no value the link reports "The ESP32 has lost the car." The car plugin then keeps its last reading with its
age, and the Wall Connector plugin fails the command.

The web password travels as HTTP Basic authentication: readable by anyone on your network who can watch its traffic.
Keep the ESP32 on a network you trust.

## Home Assistant

The configuration keeps ESPHome's API, so Home Assistant will offer to add the device. If you add it, Home Assistant
can change the charging current and start or stop charging too, and it will fight Gleanvolt over the car. Leave its
charging controls alone, or do not add the device.

## Not verified yet

The component ships a generic ESP32 package next to ones for newer chips (AtomS3, NanoC6). Whether a classic ESP32's
memory carries Bluetooth, Wi-Fi and the web server together has not been checked on a real board.

The component itself has no entity that says whether the ESP32 is connected to the car, or when it last heard from it.
Gleanvolt uses the package's **BLE Signal** sensor instead: ESPHome's source sets it to no value when the Bluetooth
connection closes. That has not been watched on a real board, and after a reconnect it may stay empty until its next
reading (up to a minute), during which Gleanvolt reports the car as lost.
