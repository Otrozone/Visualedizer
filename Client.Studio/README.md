# Visualedizer Studio WinForms prototype

Open `Visualedizer.Studio.slnx` in Visual Studio 2026 Community with the **.NET desktop development** workload and a compatible .NET SDK. The solution includes the WinForms project and the three shared libraries it references.

In Solution Explorer, right-click **StudioForm.cs → View Designer** (Shift+F7). Edit panes, toolbars, and controls using the design surface and Properties window. The designer displays an empty workspace and a video placeholder. Set **Visualedizer.WinForms** as the startup project in Solution Explorer, then press F5 to load the demo and embedded player.

Or run from the repository root:

```powershell
dotnet run --project Client.WinForms/Visualedizer.WinForms.csproj -c Release
```

The app targets .NET 10 on Windows x64. The video pane uses the Microsoft Edge WebView2 Runtime. It opens local media through the embedded player's **Open media** control. Codec support depends on that runtime and the system.

- Drag the dividers to resize the library, preview panes, layer grid, inspector, and timeline.
- Select an effect in the library or a row in the layer grid to edit it in the inspector. Use the layer toolbar to add, move, or remove layers. To add a layer using a specific shared effect, select that effect first. To route a new layer to a particular strip, select the strip first.
- Press **Play / Pause** to try the 60-second demo. Click the ruler to seek. Select a look and use **+ Cue** to insert it at the playhead. Drag marker diamonds to retime cues.
- In **Player**, open local audio or video. The playhead selects the latest cue at that position, including after a backward seek. Reactive layers can use the media's audio level and the middle row of its video.
- In **Live Input**, choose a look and enable **Capture audio**, **Capture row**, or both. Audio capture follows the default or selected playback endpoint and displays RMS volume and three spectrum bands. Screen capture uses the selected display. **Y %** moves the row from top to bottom. **From %**, **To %**, and **Reverse** set its horizontal extent and direction.
- Select **Audio + video input** in the demo library to try the two inputs together. In the shared layer inspector, **Use video row** replaces the layer's color source with the row, and **Audio brightness** selects Volume, Bass, Mid, or Treble. The two settings can work on the same layer.
- **Configuration → Devices** opens the controller and strip editor. Select a controller to edit its name, host, and ports, or select a strip to edit its name, LED count, enabled state, and base color. Use the strip arrows to change hardware order. **Apply** saves the edits as one undoable change. Removing a strip or controller prompts before removing any layers that target it.
- **Start LEDs** sends the preview frames to configured controllers. **Stop LEDs** stops the controller output and allows device editing. The demo has no configured hosts.
- To add a controller, choose **Configuration → Devices → Add**, enter its hostname or IP, and select **Discover**. Studio reads `/get-conf` on the HTTP port and fills in the controller name and strips in hardware order. Choose **Apply** in the device editor to keep the new controller.
- **Open project** and **Save project** use existing Studio JSON and persist layer input bindings. Timeline cues and live capture selections are session-only. Project undo/redo covers project edits.

The Core, Engine, and Infrastructure projects provide project models, rendering, JSON storage, and device transport.


