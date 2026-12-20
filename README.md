# Modbus Lamp Simulator

A small Windows app that simulates an **8-channel Modbus TCP relay module** with a green and a red
indicator lamp. Use it to develop and test an app that drives lamps over Modbus (for example an RFID
access app: accepted → green, rejected → red) before the real hardware is available.

The simulator is a Modbus TCP **server (slave)**. Your app is the **client (master)**: it connects to
the simulator's host and port and writes coils.

## Download

Grab `ModbusLampSimulator.exe` from the [Releases](../../releases) page. It is a self-contained
single file, so no .NET installation is needed.

## Features

- Modbus TCP server with configurable **host**, **port** and **Unit ID**
- 8 relays (coils 0–7), shown as R1–R8 like the LEDs on a real module
- Big green and red lamps mapped to configurable coils
- Fault simulation: response delay, hang (no reply), drop all connections, reset relays
- Request log
- Settings are saved to `simulator.config.json` next to the exe

## Supported Modbus functions

| Function | Code | Notes |
|---|---|---|
| Read Coils | FC01 | Coils 0–7 |
| Write Single Coil | FC05 | `0xFF00` = ON, `0x0000` = OFF |
| Write Multiple Coils | FC15 | |

Anything else is answered with exception `01 Illegal Function`. Coils outside 0–7 are answered with
`02 Illegal Data Address`. Requests to a different Unit ID are ignored (the client will time out),
just like a real module.

## Usage

1. Run `ModbusLampSimulator.exe`. It starts listening right away using the last saved settings
   (default `127.0.0.1:502`, Unit ID `1`, green lamp on coil 0, red lamp on coil 1).
2. Point your app at the same host, port and Unit ID.
3. Write coils from your app, e.g. green ON + red OFF for an accepted scan.

Use host `0.0.0.0` to accept connections from other machines on the network (Windows Firewall may
ask for permission).

> Relay manuals usually number channels from 1, while Modbus addresses start at 0:
> **R1 = coil 0**, R2 = coil 1, and so on.

## Build

Requires the .NET 10 SDK.

```
dotnet publish ModbusLampSimulator.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

## Release

Pushing a version tag builds the exe and attaches it to a GitHub release:

```
git tag v1.0.0
git push origin v1.0.0
```

The version shown in the app footer comes from the tag.

## License

[MIT](LICENSE) © 2026 Adam Wahyu Hariyadi
