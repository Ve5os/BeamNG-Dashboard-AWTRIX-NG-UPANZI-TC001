# BeamNG.drive Dashboard for AWTRIX NG — ULANZI TC001

A real-time vehicle dashboard for the **ULANZI TC001 running AWTRIX NG**. It displays live BeamNG.drive telemetry on the clock's 32×8 LED matrix.

The **recommended version is a native BeamNG.drive mod**. It runs inside the game, receives OutGauge telemetry through Lua, and communicates directly with AWTRIX NG. A separate Windows `.exe` build is also documented below as a fallback for users who prefer the older PC-side bridge.

> [!IMPORTANT]
> **You do not need to install anything on the AWTRIX clock.**
>
> No AWTRIX Script, Flow, XML file, or manually created app is required. The mod creates and updates its own AWTRIX NG pushed app named `beamng`.

## Features

### 32-pixel tachometer

- Uses the full 32-pixel width of the TC001 display.
- RPM bar with green, yellow, orange, and red zones.
- Learns the engine's rev limit automatically from live telemetry while the throttle is applied.
- Flashes the entire tachometer bar red when RPM approaches the learned limit.
- Uses hysteresis to prevent the warning from rapidly switching on and off when RPM fluctuates around the threshold.
- Resets and relearns the limit when a vehicle change is detected.

### Speedometer

- Displays current vehicle speed in km/h.
- Keeps the speed readout centered in the dashboard layout.

### Gear indicator

- Displays Reverse, Neutral, and the selected forward gear.
- Uses a blue background while the engine is running.
- Changes the background to dark grey when the engine is stopped or stalled.

### Turn signals

- Separate left and right indicators.
- Dark green when inactive.
- Flash light green when the corresponding turn signal is active.
- Supports the hazard / shared turn-signal state reported by OutGauge.

### In-game settings

The mod adds a dedicated **AWTRIX Dashboard** page to the BeamNG.drive main menu. From this page you can:

- Enter the AWTRIX device IP address and HTTP port.
- Connect to or disconnect from the clock.
- Enable automatic connection to the saved device when BeamNG.drive starts.
- Configure the rev-limit warning range and hysteresis.
- Configure the engine-running threshold and dashboard update rate.
- Save settings so they persist between game sessions.
- View connection and telemetry status.

Automatic AWTRIX discovery is not used by the native mod: BeamNG's Lua sandbox restricts the broadcast UDP packets required by the AWTRIX discovery protocol. Enter the device IP address manually in the mod's settings page. The automatic connection option reconnects to that saved IP; it does not scan the network.

## Recommended installation: native BeamNG.drive mod

1. Download the latest **BeamNG AWTRIX Dashboard** mod ZIP from the [GitHub Releases](https://github.com/Ve5os/BeamNG-Dashboard-AWTRIX-NG-UPANZI-TC001/releases) page, or use the latest mod ZIP provided in the repository.
2. Place the ZIP file in your BeamNG.drive user folder's `mods` directory. Do not extract the ZIP unless the release instructions specifically say otherwise.
3. Start or restart BeamNG.drive.
4. Open the **AWTRIX Dashboard** page from the game's main menu.
5. Enter the IP address of your AWTRIX NG clock. The default HTTP port is `80`.
6. Press **Save settings**, then press **Connect**.
7. Optionally enable **Connect automatically** and save the settings again.

The mod creates and manages the `beamng` pushed app on the clock. Nothing needs to be installed or configured on the clock itself.

### Configure OutGauge in BeamNG.drive

The mod receives vehicle data through BeamNG.drive's built-in **OutGauge UDP protocol**.

1. Open BeamNG.drive.
2. Go to **Options → Other → Protocols**.
3. Find **OutGauge UDP protocol** and enable it.
4. Configure the destination as follows:

   | Setting | Value |
   | --- | --- |
   | Destination IP | `127.0.0.1` |
   | UDP port | `4444` |

5. Apply/save the settings.
6. Load into a level and spawn a vehicle.
7. Open the **AWTRIX Dashboard** page and connect to your clock if it is not already connected.

`127.0.0.1` is the loopback address. Use it because the native mod and BeamNG.drive run on the same PC. The AWTRIX device IP is configured separately in the mod's settings page.

For more information about OutGauge and the telemetry fields BeamNG sends, see the [official BeamNG protocols documentation](https://documentation.beamng.com/modding/protocols/).

## First run and rev-limit learning

The tachometer learns a rev limit from telemetry for the current vehicle. It records high RPM values while the throttle is applied; it does not use one universal redline value for every car.

1. Make sure OutGauge is enabled and telemetry is reaching the mod.
2. Spawn the vehicle you want to use.
3. Apply throttle while driving safely in-game so the mod can observe the engine at higher RPM.
4. Once a limit has been learned, the tachometer uses it to scale the RPM bar and trigger the red warning.
5. When a different vehicle is detected, the previous learned limit is reset and learning starts again.
6. If telemetry stops arriving for more than approximately two seconds, the learned limit is cleared until fresh telemetry is received and learning resumes.

The red warning activates as RPM approaches the learned rev limit. Hysteresis prevents small RPM fluctuations from making the warning rapidly switch between normal and warning states.

## Dashboard layout

The display is designed for the TC001's **32 × 8 LED matrix**.

| Element | Description |
| --- | --- |
| Tachometer | Full-width 32-pixel RPM bar with coloured zones and a red rev-limit warning. |
| Turn-signal indicators | Left and right indicators on the left side; dark green when off and flashing light green when active. |
| Speed | Current speed in km/h, centered in the available display area. |
| Gear | Reverse / Neutral / forward gear on the right, with an engine-state background colour. |

## Requirements

- Windows 10 or Windows 11.
- BeamNG.drive with the OutGauge UDP protocol available.
- ULANZI TC001 running **AWTRIX NG** firmware.
- The PC and the AWTRIX clock must be connected to the same local network.
- The PC must be able to reach the clock through the local network.
- OutGauge UDP traffic must be allowed locally on UDP port `4444`.

This project targets AWTRIX NG. It is not an AWTRIX Flow XML import and does not require the AWTRIX 3 Script workflow.

## Network and ports — native mod

The native mod uses the following communication:

| Port / protocol | Direction | Purpose |
| --- | --- | --- |
| UDP `4444` | BeamNG.drive → native Lua mod | OutGauge vehicle telemetry. |
| HTTP to the AWTRIX device (default TCP `80`) | BeamNG.drive → AWTRIX NG | Create, activate, update, and remove the `beamng` pushed app. |

The PC and clock must be on the same local network. The AWTRIX device IP is entered in the mod's settings page.

## Fallback: standalone Windows EXE

A legacy standalone Windows application is also available as an alternative to the native mod. Use it only if you cannot use the in-game mod or prefer the older PC-side bridge.

The EXE is a separate **C# / .NET 10** application that runs on the same PC as BeamNG.drive:

```text
BeamNG.drive
    |
    | OutGauge UDP
    | 127.0.0.1:4444
    v
Windows dashboard application (.exe)
    |
    | Processes telemetry and renders the dashboard
    | HTTP telemetry endpoint: TCP 18766
    |
    | AWTRIX NG HTTP API
    v
ULANZI TC001 running AWTRIX NG
    |
    +---- Pushed app: beamng
```

The EXE version:

- Receives OutGauge telemetry on UDP port `4444`.
- Processes vehicle data and learns the rev limit.
- Creates, enables, activates, and updates the `beamng` pushed app.
- Sends dashboard updates at up to 30 FPS.
- Provides an HTTP telemetry endpoint at `http://127.0.0.1:18766/telemetry`.
- Supports AWTRIX discovery and manual IP entry.
- Attempts to remove the pushed app when the application exits.

### Important when using the EXE fallback

**Do not run the native mod and the standalone EXE at the same time.** Both modes use OutGauge UDP port `4444` and both manage an AWTRIX pushed app named `beamng`. Running them simultaneously can cause a port conflict and competing display updates.

Choose one mode:

- **Native mod (recommended):** launch BeamNG.drive, open the in-game AWTRIX Dashboard page, and connect.
- **Standalone EXE (fallback):** close/disable the native mod's AWTRIX connection, then launch the Windows EXE.

The EXE is not required for the native mod.

## Troubleshooting

### The dashboard is not receiving telemetry

- Check that **OutGauge UDP protocol** is enabled in BeamNG.drive.
- Confirm the destination IP is `127.0.0.1` and the port is `4444`.
- Make sure the game has loaded a level and a vehicle has been spawned.
- Do not run the native mod and the EXE fallback simultaneously.
- Check that local UDP traffic on port `4444` is not blocked.

### The AWTRIX clock does not connect

- Make sure the clock is powered on and running AWTRIX NG.
- Confirm that the PC and clock are connected to the same local network.
- Check the IP address entered in the **AWTRIX Dashboard** settings page.
- Confirm the HTTP port is correct (normally `80`).
- Open the clock's web interface from the PC to confirm that it is reachable.
- The native mod requires manual IP entry because network broadcast discovery is restricted by BeamNG's Lua sandbox. Use the saved IP with **Connect automatically** enabled to reconnect on the next game start.

### The tachometer has not learned a rev limit

- Confirm that fresh telemetry is arriving.
- Apply throttle and let the mod observe the engine at higher RPM.
- The limit is learned per vehicle and is reset when a vehicle change is detected.
- Avoid judging the warning before the engine has reached its upper RPM range.

### Settings do not persist

- Press **Save settings** after changing the IP, port, or other values.
- Enable **Connect automatically** and save again if you want the mod to reconnect at game startup.
- If the settings page reports a Lua error, capture the complete error from the BeamNG console.

### The pushed app remains on the clock after the game closes

If the game or PC is forcibly terminated, loses power, or the network connection disappears, the cleanup request may not reach the clock. In that case, remove the stale `beamng` pushed app through the AWTRIX NG interface/API, then reconnect from the mod.

## Building the standalone EXE fallback from source

The fallback application is written in C# and targets **.NET 10**.

1. Install the .NET 10 SDK.
2. Clone or download this repository.
3. Open a terminal in the directory containing the fallback application's `.csproj` file.
4. Build the project:

   ```powershell
   dotnet build -c Release
   ```

5. To publish a self-contained Windows x64 executable:

   ```powershell
   dotnet publish -c Release -r win-x64 --self-contained true
   ```

The publish output is placed under the project's `bin/Release` directory, in the target framework/runtime-specific publish folder.

The native BeamNG mod does not require a separate EXE build step. Install its ZIP through the BeamNG `mods` folder.

## Frequently asked questions

### Do I need to upload an XML file to AWTRIX Hub?

No. This project does not use AWTRIX Flow. The native mod and the fallback EXE both communicate with AWTRIX NG through its HTTP API. There is no Flow XML file to import.

### Do I need to install a script or app on the clock?

No. The mod or EXE creates and manages the `beamng` pushed app automatically. Nothing needs to be installed on the clock.

### Which version should I use?

Use the **native BeamNG mod** by default. It runs inside the game and has its own in-game settings page. The standalone Windows EXE is retained as a fallback for users who prefer the older PC-side bridge.

### Does the PC need to be on the same network as the clock?

Yes. The PC must be able to reach the AWTRIX NG device over the local network. BeamNG.drive sends OutGauge to the local PC using `127.0.0.1`.

### Does it work with AWTRIX 3?

The project is designed for **AWTRIX NG** and its HTTP API. AWTRIX 3 compatibility is not claimed.

## Links

- [Project repository](https://github.com/Ve5os/BeamNG-Dashboard-AWTRIX-NG-UPANZI-TC001)
- [Project releases](https://github.com/Ve5os/BeamNG-Dashboard-AWTRIX-NG-UPANZI-TC001/releases)
- [BeamNG.drive — Protocols and OutGauge documentation](https://documentation.beamng.com/modding/protocols/)
- [AWTRIX NG documentation](https://ang.blueforcer.de/)
- [AWTRIX NG source project](https://github.com/Blueforcer/awtrix-ng)

---

*BeamNG.drive is a trademark of BeamNG GmbH. AWTRIX NG is a separate project. This community project is not affiliated with or endorsed by BeamNG GmbH, Blueforcer, or ULANZI.*
