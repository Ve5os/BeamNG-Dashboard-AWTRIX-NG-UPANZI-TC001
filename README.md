
# BeamNG.drive Dashboard for AWTRIX NG — ULANZI TC001
<img width="1280" height="960" alt="photo_2026-12-19_01-34-32" src="https://github.com/user-attachments/assets/0b73639b-319b-465e-afb2-7a7b68f4b4c7" />
A real-time vehicle dashboard for the **ULANZI TC001 running AWTRIX NG**. The project reads vehicle telemetry from BeamNG.drive, processes it on a Windows PC, and sends a rendered dashboard to the clock.

> [!IMPORTANT]
> **This project is a standalone Windows application (`.exe`), not an AWTRIX Flow, Script, or XML configuration.**
>
> You do not need to upload, install, or configure anything on the AWTRIX clock. The Windows application discovers the clock, creates its own pushed app named `beamng`, and updates it automatically through the AWTRIX NG HTTP API.

## Features

### 32-pixel tachometer

- Uses the full 32-pixel width of the TC001 display.
- RPM bar with green, yellow, orange, and red zones.
- Learns the engine's rev limit automatically from live telemetry while the throttle is applied.
- Flashes the full tachometer bar red when the RPM approaches the learned limit.
- Uses a hysteresis range to prevent the warning from flickering on and off when RPM fluctuates around the activation threshold.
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

### Automatic operation

- Searches the local network for AWTRIX NG devices at startup.
- Allows manual IP entry if automatic discovery does not find the clock.
- Creates, enables, and activates the `beamng` pushed app automatically.
- Sends display updates at up to 30 FPS.
- Removes the pushed app from the clock when the Windows application exits normally or is closed.

## How it works

```text
BeamNG.drive
    |
    | OutGauge UDP telemetry
    | Destination: 127.0.0.1
    | Port: 4444
    v
Windows application (C# / .NET 10)
    |
    | Parses and processes vehicle data
    | Learns the rev limit
    | Renders the 32x8 dashboard
    |
    +---- HTTP telemetry endpoint: TCP 18766
    |
    | AWTRIX NG HTTP API
    v
ULANZI TC001 running AWTRIX NG
    |
    +---- Pushed app: beamng
```

The Windows application is the dashboard renderer and telemetry bridge. The clock only displays the frames sent by the PC.

## Requirements

- Windows 10 or Windows 11.
- BeamNG.drive with the OutGauge UDP protocol available.
- ULANZI TC001 with **AWTRIX NG** firmware.
- The PC and the clock must be connected to the same local network.
- The Windows application must be allowed to communicate through Windows Firewall on a private network.

This project targets AWTRIX NG. It is not designed as an AWTRIX Flow XML import and does not require the AWTRIX 3 script workflow.

## Installation

1. Open the project's [GitHub repository](https://github.com/Ve5os/BeamNG-Dashboard-AWTRIX-NG-UPANZI-TC001).
2. Download the Windows executable from the repository's available release or download section. If you are building from source, see [Building from source](#building-from-source).
3. Extract the downloaded archive if it is packaged as a ZIP file.
4. Start BeamNG.drive and enable OutGauge as described below.
5. Run the dashboard `.exe` on the same PC as BeamNG.drive.
6. The application searches for AWTRIX NG clocks on the local network. Select a discovered clock or enter its IP address manually if the search does not find it.
7. Once connected, the application creates and activates the `beamng` dashboard on the clock.

> [!NOTE]
> **Nothing needs to be installed on the clock.** Do not import an XML file, install an AWTRIX Script, create an AWTRIX Flow, or manually create a pushed app. The Windows application does this itself.

## Configure BeamNG.drive

The dashboard receives vehicle data using BeamNG.drive's built-in **OutGauge UDP protocol**.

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
7. Start the dashboard application if it is not already running.

`127.0.0.1` is the loopback address. Use it when BeamNG.drive and the dashboard application are running on the same computer. You do not need to enter the AWTRIX clock's IP in BeamNG's OutGauge settings; the Windows application discovers or asks for the clock address separately.

For details about OutGauge and the fields BeamNG sends, see the [official BeamNG protocols documentation](https://documentation.beamng.com/modding/protocols/).

## First run and rev-limit learning

The tachometer learns a rev limit from the telemetry received for the current vehicle. It records high RPM values while the throttle is applied; it does not rely on a single universal redline value for every car.

- Make sure OutGauge is enabled and telemetry is reaching the application.
- Spawn the vehicle you want to use.
- Apply throttle while driving safely in-game so the application can observe the engine's upper RPM range.
- Once a limit has been learned, the tachometer uses it to scale the RPM bar and trigger the red warning.
- When a different vehicle is detected, the previous learned limit is reset and learning starts again.
- If telemetry stops arriving for more than approximately two seconds, the learned limit is cleared until fresh telemetry is received and learning resumes.

The red warning activates as the RPM approaches the learned rev limit. A hysteresis range is used so small RPM fluctuations do not make the warning rapidly switch between normal and warning states.

## Dashboard layout

The display is designed for the TC001's **32 × 8 LED matrix**.

| Element | Description |
| --- | --- |
| Tachometer | Full-width 32-pixel RPM bar with coloured zones and a red rev-limit warning. |
| Turn-signal indicators | Both left and right indicators are positioned on the left side; dark green when off and flashing light green when active. |
| Speed | Current speed in km/h, centered in the available display area. |
| Gear | Reverse / Neutral / forward gear, positioned on the right with an engine-state background colour. |

## Network and ports

The application uses the following network communication:

| Port / protocol | Direction | Purpose |
| --- | --- | --- |
| UDP `4444` | BeamNG.drive → Windows PC | OutGauge vehicle telemetry. |
| TCP `18766` | Clients on the local network → Windows PC | HTTP telemetry endpoint at `/telemetry`. |
| HTTP to the AWTRIX device | Windows PC → AWTRIX NG | Create, activate, update, and remove the `beamng` pushed app. |

The HTTP telemetry endpoint is available at:

```text
http://127.0.0.1:18766/telemetry
```

From another device on the same LAN, use the PC's local IP address instead of `127.0.0.1`:

```text
http://<PC-IP>:18766/telemetry
```

The endpoint returns JSON telemetry, including connection state, speed, RPM, gear, fuel, throttle, brake, clutch, learned rev limit, and available/active dashboard lights.

If Windows Firewall displays a prompt, allow the application on **Private networks**. Do not expose the HTTP endpoint or the AWTRIX device directly to the public internet.

## Troubleshooting

### The dashboard says it is waiting for telemetry

- Check that **OutGauge UDP protocol** is enabled in BeamNG.drive.
- Confirm the destination IP is `127.0.0.1` and the port is `4444`.
- Make sure BeamNG.drive and the dashboard application are running on the same PC.
- Check Windows Firewall if UDP traffic is being blocked.
- Spawn a vehicle and confirm that the game is actively sending telemetry.

### The AWTRIX clock is not found

- Make sure the clock is powered on and running AWTRIX NG.
- Confirm that the PC and clock are connected to the same local network.
- Check that the router does not isolate wireless clients from each other or block local broadcast traffic.
- Use the manual IP option shown by the application.
- Make sure Windows Firewall allows the application to communicate on the private network.

### The tachometer does not show a learned limit yet

- Confirm that fresh telemetry is arriving.
- Apply throttle and let the application observe the engine at higher RPM.
- The limit is learned per vehicle and is reset when a vehicle change is detected.

### The pushed app does not disappear after an unexpected shutdown

The application removes the `beamng` pushed app during normal shutdown and handles Windows close events. If Windows forcibly terminates the process, loses power, or the network connection is unavailable, the cleanup request may not reach the clock. In that case, restart the application or remove the stale `beamng` app through the AWTRIX NG interface/API.

## Building from source

The application is written in C# and targets .NET 10.

1. Install the .NET 10 SDK.
2. Clone or download this repository.
3. Open a terminal in the directory containing the project file (`.csproj`).
4. Build the project:

   ```powershell
   dotnet build -c Release
   ```

5. To publish a self-contained Windows x64 executable:

   ```powershell
   dotnet publish -c Release -r win-x64 --self-contained true
   ```

The publish output is placed under the project's `bin/Release` directory, in the target framework/runtime-specific publish folder.

## Frequently asked questions

### Do I need to upload an XML file to AWTRIX Hub?

No. This project is not an AWTRIX Flow. It is a Windows executable that communicates with AWTRIX NG through its HTTP API. There is no Flow XML file to import.

### Do I need to install a script or app on the clock?

No. The PC application creates and manages the `beamng` pushed app automatically. Nothing needs to be installed on the clock.

### Does the PC need to be on the same network as the clock?

Yes. The PC must be able to discover or reach the AWTRIX NG device over the local network. BeamNG.drive itself sends OutGauge to the local PC using `127.0.0.1`.

### Does it work with AWTRIX 3?

The project is designed for AWTRIX NG and its HTTP API. AWTRIX 3 compatibility is not claimed.

## Links

- [Project repository](https://github.com/Ve5os/BeamNG-Dashboard-AWTRIX-NG-UPANZI-TC001)
- [BeamNG.drive — Protocols and OutGauge documentation](https://documentation.beamng.com/modding/protocols/)
- [AWTRIX NG documentation](https://ang.blueforcer.de/)
- [AWTRIX NG source project](https://github.com/Blueforcer/awtrix-ng)

---

*BeamNG.drive is a trademark of BeamNG GmbH. AWTRIX NG is a separate project. This community project is not affiliated with or endorsed by BeamNG GmbH, Blueforcer, or ULANZI.*
