# Visualedizer

DIY audio and ambient lighting visualization using ESP32 controllers, WS281x addressable LED strips, and Windows desktop clients.

The [ESP32 firmware](Server/README.md) drives LED strips, exposes a web UI and HTTP/WebSocket API, and can run built-in effects locally. Two Windows clients can send RGB frames to the same firmware.

## Windows clients

**Visualedizer Studio** (`Client.Studio/`) is a WinForms workspace for creating layered LED looks and previewing them with or without hardware. In **Player**, open local audio or video and place cues that select a look at specific playback positions. In **Live Input**, use playback audio to modulate layer brightness, map a row from a display onto a strip, or combine both inputs on one layer. See the [Studio setup and usage guide](Client.Studio/README.md).

| | Original client (`Client/`) | Studio (`Client.Studio/`) |
|---|---|---|
| Lighting workflow | Assign reusable scenes directly to devices or strips. Switch collections with global shortcuts. | Compose ordered layers into scenes and link scenes into looks. Preview, select a live look, or place it on the timeline. |
| Inputs | System audio, monitor rows, and rows from an image or image folder. | Live playback audio and display rows, plus local media audio and the video's middle row. |
| Collections | Save scene snapshots. Later edits to the source scene leave those snapshots intact. | Use shared scene and effect references. Edits to a shared item update the looks that use it. |
| Saving | Stores settings and scenes in `config.json` next to the executable. | Saves devices, effects, scenes, looks, and layer bindings to a project JSON file. Timeline cues are session-only. |

Both clients use the existing raw RGB WebSocket interface, so Studio works with the same controller firmware. See the [original client guide](Client/README.md) for its scene controls and configuration.

## How It Works

```mermaid
flowchart LR
  subgraph client [Windows Client]
    Audio[Audio capture]
    Screen[Screen / image capture]
    Scenes[Scene engine]
    Audio --> Scenes
    Screen --> Scenes
    Scenes --> WS[WebSocket binary frames]
  end

  subgraph devices [ESP32 Devices]
    FW[Visualedizer firmware]
    LEDs[WS2812/WS2813/WS2815 strips]
    FW --> LEDs
  end

  WS --> FW
  Browser[Web browser] --> FW
  DMX[DMX / E1.31] -. optional .-> FW
```

1. Flash the firmware to each ESP32 controller and connect LED strips.
2. Run either Windows client and add your controllers by hostname or IP address.
3. The client renders the lighting into RGB byte frames (`ledCount × 3`) and sends them to the firmware on port **81** by default.
4. Devices can also be controlled independently through the built-in web UI, HTTP API, IR remote, or DMX.

## Supported Hardware

| Component | Examples |
|-----------|----------|
| Controllers | Seeed XIAO ESP32S3, M5Stack Stamp S3, M5Stamp C3 |
| LED strips | WS2812B, WS2813, WS2815 |
| Host PC | Original client on Windows 10/11 with .NET 10. Studio on Windows 11 x64 with .NET 10 and WebView2 Runtime for media playback. |

Pre-configured firmware profiles exist for furniture, desk, ceiling, wardrobe, printer, and Kubis installations. See [Server/README.md](Server/README.md) for per-device LED counts, pin maps, and build environments.

## Scene Types (Original Client)

| Scene | Description |
|-------|-------------|
| Solid Color | Static HSV color across assigned LEDs |
| Gradient | HSV gradient across the strip |
| Volume Reactive | Audio volume mapped to LED positions and colors |
| Spectral Analysis | Frequency-band analysis mapped to the strip |
| Screen Row Capture | Samples a horizontal row from a monitor |
| Image Row Capture | Scans rows from a single image or image folder |

Scenes are reusable templates. Each device or strip can reference a scene independently, and the client composites multiple assignments into one frame per device.

## Quick Start

### 1. Build and flash firmware

```bash
cd Server
# Edit src/credentials.h with WiFi credentials
# Select the target environment in platformio.ini
pio run -e seeed_xiao_esp32s3_desk -t upload
```

After boot, open the device IP in a browser, or connect to the fallback AP (`Visualedizer`) if WiFi setup fails. Details: [Server/README.md](Server/README.md).

### 2. Choose a Windows client

For **Studio**, follow the [build and run instructions](Client.Studio/README.md#build-and-run). The demo can be previewed before adding a controller under **Configuration → Devices**.

For the **original client**, run from the repository root:

```powershell
dotnet run --project Client/Visualedizer/Visualedizer.csproj
```

Add a device using its IP address. The client queries `/get-conf` to discover strip count and LED totals, then saves configuration to `config.json`. Details: [Client/README.md](Client/README.md).

## Repository Layout

```
Visualedizer/
├── Client/                 # Original Windows WinForms client (.NET 10)
│   └── Visualedizer/       # Application source
├── Client.Studio/          # Studio editor, media player, and shared libraries
├── Server/                 # ESP32 firmware (PlatformIO / Arduino)
│   ├── src/                # C++ source
│   └── data/               # SPIFFS web UI assets
└── Res/                    # Shared image resources
```

## Development

- **Original client scene effects:** see [Client/Visualedizer/SKILL.md](Client/Visualedizer/SKILL.md) for the integration checklist when adding a scene type.
- **New device profile:** add a build flag block in `Server/src/devices.h` and a matching `[env:...]` entry in `Server/platformio.ini`.

## License

See repository license files where applicable. Image assets under `Res/Images/` include separate license terms.
