# Visualedizer Studio

Visualedizer Studio is a Windows desktop client for designing and previewing LED looks, reacting to audio or screen capture, and cueing lighting against local media. The WinForms app works in preview mode without a controller. **Start LEDs** sends the current preview to configured [Visualedizer controllers](../Server/README.md).

## Build and run

Use Windows 11 x64 and the .NET 10 SDK. The embedded media player requires the Microsoft Edge WebView2 Runtime. The first restore needs access to the NuGet packages for WebView2 and NAudio WASAPI unless they are already cached.

Run from the repository root in PowerShell:

```powershell
dotnet restore Client.Studio/Visualedizer.Studio.slnx
dotnet build Client.Studio/Visualedizer.Studio.slnx -c Release --no-restore
dotnet run --project Client.Studio/Visualedizer.WinForms.csproj -c Release --no-build
```

For Visual Studio, open [Visualedizer.Studio.slnx](Visualedizer.Studio.slnx) with the **.NET desktop development** workload, set **Visualedizer.WinForms** as the startup project, and press **F5**. To edit the form visually, open **StudioForm.cs → View Designer** (**Shift+F7**). The designer shows the workspace and a video placeholder. The library, preview, and embedded player are populated at runtime.

## Try the workspace

Studio opens in **Live Input**. Select a look to preview it immediately. On first launch, switch to **Player** and press **Play / Pause** to see the look change at the cue markers in the 60-second demo. On later launches, Studio attempts to reopen the last project. Hardware output starts only when you choose **Start LEDs**.

Drag the dividers to resize panes. Drag a pane header to stack, split, or float it. **View → Reset Layout** restores the default workspace. Use **Themes** to switch between Light and Dark. Layout and theme preferences are stored per user.

## Build a look

A **look** is an ordered collection of scenes. A **scene** contains layers. Each layer targets one strip and can reference a shared **effect**. Editing the shared effect updates every layer that uses it. Linking a scene into multiple looks also shares its layers across those looks.

1. Choose **+ Look**, then **+ Scene**. Select the look and choose **Edit scenes** in **Editor** or in the look's right-click menu. Link available scenes, unlink scenes from the look, or use **Move up** and **Move down** to change the order. The last scene renders over earlier scenes. Choose **Apply** to save the relationship changes as one undoable edit. Unlinked scenes stay in the Library.
2. Choose **+ Effect**, then set its name and type in **Editor**. Open the **Effect** tab for its live preview and controls. If the tab is hidden, restore it with **View → Effect**. Right-click a layer and choose **Edit Effect** to select its shared effect in the Library and open the Effect view.
3. With the scene selected for editing, select a strip heading or one of its layers. Select an effect in the Library and use **+ Layer** to add it at the top of that strip's group. To move a layer to another group, select its row and change **LED strip** in **Editor**.
4. Use the layer arrows to change the order within a strip. Studio draws the top layer over the layers below it. Each layer has an enabled state, a zero-based **StartLed**, a **LedCount** of zero to extend to the end of the strip, opacity from 0 to 1, and Normal, Add, Multiply, or Screen blending.

Drag a Library effect onto a strip heading in **Scene** to add it at the top, or drop it above or below a row to place it there. Drag a Scene row to reorder it or move it to another strip. The row keeps its settings, and each drop is undoable.

The project format and renderer also support ordered brightness, saturation, and hue filters. Editing those filter parameters currently requires editing the project JSON.

### Manage Library items

Select a look, scene, effect, controller, or strip in the **Library**, or select a layer or strip heading in **Scene**. **Editor** opens a form for common fields, and **Inspector** shows the same object's properties in a grid. Changes in either view update both. Stop LED output before editing hardware settings.

Right-click the **Looks**, **Scenes**, or **Effects** group to add an item to that group.

Right-click a look, scene, or effect for **Rename**, **Duplicate**, or **Delete**. With the row selected, **F2** edits its name in place. Press **Enter** to save the name or **Esc** to cancel. **Delete** opens the deletion confirmation.

A copied look shares the original scenes. In Live Input, click its row or press **Enter** to preview it. A copied scene has its own layers, which use the original effects and strips. Delete a linked scene to remove it from every look that uses it. To delete an effect in use, reassign or remove its layers first. Deleting a look hides its timeline cues. Undo restores the look and its cues.

## Player and timeline

In **Player**, use **Open media** inside the video pane to load a local audio or video file. Actual format support depends on its codecs and the WebView2 Runtime. When media is loaded, its playhead drives the timeline and effect timing. The 60-second demo transport is available without a media file.

- Click the ruler to seek. Select a look, position the playhead, then choose **+ Cue** to place a marker.
- Drag a cue diamond to change its time. Select a diamond and use **Remove cue** to delete it.
- Studio uses the latest cue at or before the playhead, including after a backward seek. Before the first cue, it uses the project's active look. Effect time starts at the active cue.
- A layer with **Use video row** enabled gets its colors from the middle row of the video. **Audio brightness** scales the layer by media Volume, Bass, Mid, or Treble.

The player supports local files and manually placed cues. Automatic music analysis, generated cues, and look-ahead rules are outside the current workflow.

## Live audio and screen input

Switch to **Live Input** and select a look. The demo's **Audio + video input** look routes the screen row and audio brightness to separate strips so you can see both at once.

| Control | What it does |
| --- | --- |
| **Capture audio** | Captures audio playing through the default or selected Windows playback device using WASAPI loopback. The meters show RMS, Bass, Mid, and Treble. |
| **Use system volume** | Checked by default. Uses standard loopback on the selected playback device. Clear it to capture audio from other apps across all playback devices before Windows applies playback-device volume or mute. |
| **Low % / Max %** | Set the measured levels where each band reaches zero and full brightness. **Input %** shows the measured signal, and **Output %** shows the level sent to effects after applying the range. Studio saves these ranges with the project. |
| **Capture row** | Reads a horizontal row of colors from the selected display. **Y %** moves the row vertically. **From %** and **To %** set the horizontal extent, and **Reverse** flips its direction. |
| **Use video row** | On the selected layer, maps the captured row to the layer's LED range. |
| **Audio brightness** | On the selected layer, uses Volume (RMS), Bass, Mid, or Treble to scale brightness. Choose **None** for constant brightness. |

The **Audio Level** effect fills the layer's LED range using the selected RMS, Bass, Mid, or Treble **Output %**. Choose a fill direction, a solid, gradient, or rainbow foreground, and a background color. The same **Low % / Max %** settings also control this effect when it uses media audio in Player.

If the meters move but the LEDs do not react in preview, check that the active look includes the scene and that the layer uses **Audio Level** or has **Audio brightness** configured. A row-based layer needs video in Player or an enabled screen capture in Live Input to receive colors.

## Connect LED controllers

1. Stop output if it is running, then open **Configuration → Devices → Add**.
2. Enter the controller's hostname or IP address without a scheme, path, or port. Set the HTTP port (default **80**) and WebSocket port (default **81**), then choose **Discover**. Studio reads `/get-conf` from the HTTP endpoint and adds the strips in the controller's hardware order.
3. Select a controller to edit its name or endpoint. Select a strip to edit its name, count, enabled state, or base color. Use the arrows to change hardware order only when the project needs to match a different order on the controller. **Apply** commits the device edits as one undoable change in the project. Removing a controller or strip prompts before deleting dependent layers.
4. Choose **Start LEDs**. Every project controller needs a configured host and at least one LED. The demo includes unconfigured hardware. Studio checks the controller's strip counts before connecting, so the project's order and counts must match the firmware.
5. Choose **Stop LEDs** before editing devices. Studio tries to send black RGB and the legacy VAUX auxiliary-off message before closing the connection.

Studio sends raw RGB over WebSocket in hardware strip order. Disabled strips keep their full byte length and send black. Each controller has an independent sender that replaces older unsent frames with the latest preview. If discovery succeeds and output fails, check that the WebSocket port is reachable and that the configured counts still match the controller.

Project limits are **32 controllers**, **8 strips per controller**, **16,384 LEDs per strip**, and **65,536 LEDs per controller**. The project frame cap is **1–50 FPS**, with a default of **50 FPS**.

## Projects and persistence

**File → Save** (**Ctrl+S**) updates the current project file or asks for a filename on the first save. **File → Save As** (**Ctrl+Shift+S**) asks for a filename and makes that file the current project. **File → Open project** (**Ctrl+O**) opens a Studio JSON file.

Projects save in format version 3. Studio opens version 1 and 2 files and fills in missing Live Input settings, using your previous audio ranges if available. Projects include device settings, strips, effects, scenes, looks, layer input bindings, and Live Input capture settings. Timeline cues, loaded media, and playhead position belong to the current session. Opening another project clears the timeline cues and stops LED output.

**Edit → Undo** (**Ctrl+Z**) and **Redo** (**Ctrl+Y**) apply to project edits. The project title shows an asterisk when there are unsaved changes.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| The video pane reports that preview is unavailable | Check that the WebView2 Runtime is installed. The demo transport can still preview effects. |
| A local file opens but cannot play | Try a file encoded with codecs supported by the installed WebView2 Runtime. Studio plays the file as provided. |
| Live audio meters stay at zero | Select the playback device that is receiving audio, enable **Capture audio**, and play audio through that device. |
| A look appears black | Verify that it contains the scene, that the layer and target strip are enabled, and that bound audio or video inputs have a signal. |
| Discovery fails | Check the controller address and HTTP port. If discovery works but LEDs stay dark, check the WebSocket port and compare the project strip counts with the controller. |

## Source layout

| Area | Responsibility |
| --- | --- |
| [WinForms app](Visualedizer.WinForms.csproj) | Dockable workspace, library, layer inspector, timeline, media player, and capture controls. |
| [Core](Core/Visualedizer.Core.csproj) | Project entities, shared references, validation, and device interfaces. |
| [Engine](Engine/Visualedizer.Engine.csproj) | Effect rendering, layer compositing, input modulation, and per-controller output. |
| [Infrastructure](Infrastructure/Visualedizer.Infrastructure.csproj) | JSON project storage, HTTP discovery, and the legacy WebSocket adapter. |
