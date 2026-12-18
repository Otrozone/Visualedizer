# Visualedizer Studio

Visualedizer Studio is a Windows desktop client for designing and previewing LED scenes, reacting to audio or screen capture, and cueing lighting against local media. The WinForms app works in preview mode without a controller. **Start LEDs** sends the current preview to configured [Visualedizer controllers](../Server/README.md).

## Build and run

Use Windows 11 x64 and the .NET 10 SDK. The embedded media player requires the Microsoft Edge WebView2 Runtime. The first restore needs access to the NuGet packages for WebView2 and NAudio WASAPI unless they are already cached.

Run from the repository root in PowerShell:

```powershell
dotnet restore Client.Studio/Visualedizer.Studio.slnx
dotnet build Client.Studio/Visualedizer.Studio.slnx -c Release --no-restore
dotnet run --project Client.Studio/Visualedizer.WinForms.csproj -c Release --no-build
```

For Visual Studio, open [Visualedizer.Studio.slnx](Visualedizer.Studio.slnx) with the **.NET desktop development** workload, set **Visualedizer.WinForms** as the startup project, and press **F5**. To edit the form visually, open **StudioForm.cs → View Designer** (**Shift+F7**). The designer shows the workspace and a video placeholder. The library, preview, and embedded player are populated at runtime.

## Windows x64 portable ZIP

Run **Studio portable ZIP** from the repository’s **Actions** tab and download the **Visualedizer-Studio-win-x64** artifact. Extract `Visualedizer-Studio-win-x64.zip` and launch `Visualedizer.WinForms.exe`. The ZIP includes the .NET runtime, FFmpeg, and ffprobe. Video preview uses the installed Microsoft Edge WebView2 Runtime.

To package locally, run the first command on Linux with MinGW-w64 and NASM installed. Then run the second command on Windows with the resulting FFmpeg build directory available.

```sh
bash Client.Studio/scripts/build-ffmpeg-win-x64.sh ffmpeg-win-x64
```

```powershell
./Client.Studio/scripts/New-PortableZip.ps1 -FfmpegBuildDirectory ./ffmpeg-win-x64
```

The Windows packaging command tests audio track discovery and decoding before writing the ZIP to `Client.Studio/bin/portable`. The corresponding FFmpeg source, LGPL license text, and build script are in `ThirdParty/FFmpeg` inside the ZIP.

## Try the workspace

Studio opens in **Live Input**. Select a scene to preview it immediately. On first launch, switch to **Player** and press **Play / Pause** to see the scene change at the cue markers in the 60-second demo. On later launches, Studio attempts to reopen the last project. Hardware output starts only when you choose **Start LEDs**.

Drag the dividers to resize panes. Drag a pane header to stack, split, or float it. **View → Reset Layout** restores the default workspace. Use **Themes** to switch between Light and Dark. Layout and theme preferences are stored per user.

## Build a scene

A **scene** contains layers that can cover several strips. Each layer targets one strip and can reference a shared **effect**. Editing a shared effect updates every layer that uses it.

1. Choose **+ Scene** and name it in **Editor**.
2. Choose **+ Effect** and pick a type from **Color & Pattern**, **Motion**, **Audio Response**, or **Image & Video**. Set its name in **Editor**. Open the **Effect** tab for its live preview and controls. If the tab is hidden, restore it with **View → Effect**. Right-click a layer and choose **Edit Effect** to select its shared effect in the Library and open the Effect view.
3. With the scene selected for editing, select a strip heading or one of its layers. Select an effect in the Library and use **+ Layer** to add it at the top of that strip's group. To move a layer to another group, select its row and change **LED strip** in **Editor**.
4. Use the layer arrows to change the order within a strip. Studio draws the top layer over the layers below it. Each layer has an enabled state, a zero-based **StartLed**, a **LedCount** of zero to extend to the end of the strip, opacity from 0 to 1, and Normal, Add, Multiply, or Screen blending.

Drag a Library effect onto a strip heading in **Scene** to add it at the top, or drop it above or below a row to place it there. Drag a Scene row to reorder it or move it to another strip. The row keeps its settings, and each drop is undoable.

Right-click a Scene layer and choose **Apply Effect to All Layers** to assign its shared effect to the other layers in that scene. The command replaces video-row sources and keeps each layer's placement, filters, and other settings. One Undo restores the previous assignments.

The project format and renderer also support ordered brightness, saturation, and hue filters. Editing those filter parameters currently requires editing the project JSON.

For **Chase**, choose **Start to End** or **End to Start** to loop in either direction. **Bounce** turns around at each end. Set **Trail fade (ms)** to control how long a passed LED takes to fade from the chase color to the background color. A value of **0** turns the trail off.

### Manage Library items

Select a scene, effect, controller, or strip in the **Library**, or select a layer or strip heading in **Scene**. **Editor** opens a form for common fields, and **Inspector** shows the same object's properties in a grid. Changes in either view update both. Stop LED output before editing hardware settings.

Right-click the **Scenes** or **Effects** group to add an item to that group.

Right-click a scene or effect for **Rename**, **Duplicate**, or **Delete**. With the row selected, **F2** edits its name in place. Press **Enter** to save the name or **Esc** to cancel. **Delete** opens the deletion confirmation.

A copied scene has its own layers, which use the original effects and strips. In Live Input, click the scene or press **Enter** to preview it. To delete an effect in use, first reassign or remove the layers and Timeline cues that reference it. Deleting a scene removes its Timeline cues. Undo restores the scene and its cues.

## Player and timeline

Use **View → Playlist** to show the queue. **Add Files** and **Open media** in Video Preview append local audio or video files. **Open media** also loads the first new track paused. To import files for later use, right-click **Media** in Library and choose **Import Media**. Right-click a file and choose **Add to Playlist** to append another occurrence.

Select a track to see its details in **Editor** and **Inspector**. Double-click it or press **Enter** to load it paused in Video Preview. Use **Move Up**, **Move Down**, or **Remove** to edit the queue. Each occurrence of a file has its own cues. Playback follows the playlist order and stops at the last track or at a file that cannot play. Use **Relink** on the track or its Library source to recover a moved file. Format support depends on the codecs and WebView2 Runtime. The demo transport is available when the playlist is empty.

- Use **Rows → Add Row** to choose an LED strip. Each playlist occurrence and the demo have their own rows. You can add multiple rows for one strip, move them up or down, and set each row's **Blend** to Normal, Add, Multiply, or Screen. The top row is composited last.
- Click the ruler to seek. On a strip row, choose **+ Effect** and pick a Library Effect to place a five-second box at the playhead. **+ Cue** places a point cue with an Effect. You can also drag an Effect from the Library to a strip row to place a box at the drop time. Boxes are shortened at the end of loaded media.
- On the **All Strips** lane, select a Scene in the Library and choose **+ Cue** or **+ Duration Cue**. Scene cues play across their configured strips and supply the base beneath the strip rows.
- Drag a cue diamond to change its time. Drag a box by the middle to move it or either edge to resize it. To move an Effect box to another strip row, drag its middle onto that row. Hold **Ctrl** when dropping to copy the box. Scroll while dragging to reach more rows. Select a cue to reassign its source in **Editor**. For an Effect box, you can also edit **Start (s)** and **End (s)** there. Press **Del** while the Timeline has focus or choose **Remove cue** to delete the selected cue.
- Drag from empty space in the cue lanes to select every duration box the selection rectangle touches. **Shift-click** adds or removes individual boxes. Drag any selected box to move the group, or drag an edge to resize that edge on all selected boxes. Moving across strip rows preserves the spacing between rows. **Ctrl** copies the group when you drop it, and **Del** removes the group. Each operation takes one Undo.
- Turn on **Snap** to align cue edits to the playhead or another cue’s start or end. Moving a duration cue snaps the nearer edge and keeps its length.
- Turn on **Snap to beats** to align new cues, dragged cues, and resized cue edges to nearby detected or filled beats.
- Middle-drag the timeline to pan. Scroll over the ruler or cue lane to zoom around the pointer. Scroll over the row headings, hold **Shift** while scrolling, or use the scrollbar to reach more rows and analysis lanes. **Zoom in** and **Zoom out** use the center of the visible range, and **Fit** shows the full duration.
- Turn on **Follow playhead** to keep the playhead visible during playback and after seeking. It starts off so you can inspect any part of the timeline while playback continues.
- Each row uses its active cue with the latest start. Point cues stay active from their start, and duration cues stay active until their end. When a duration cue ends, an earlier cue can resume. The LEDs stay off when no cue is active. Effect time is measured from the cue's start.
- A layer with **Use video row** enabled gets its colors from the middle row of the video. **Audio brightness** scales the layer by media Volume, Bass, Mid, or Treble.

Use **Analysis track** in Video Preview to choose an audio stream from the loaded file. **Analyze** runs a background scan and reports decoded duration, mono RMS, peak, and estimated tempo when available. **Cancel** stops the scan. Playback controls remain available during the scan, and loading another file cancels the previous job. The track selector applies to analysis. WebView2 handles audible playback.

Timeline shows detected beats as small blue ticks. Short gaps that match the estimated tempo are filled with shorter, light-blue ticks in the same lane. Strong onsets appear as orange marks. The RMS lane shades quiet regions blue and loud regions orange. The band curves show bass in red, midrange in teal, and treble in purple. Section candidates and confident dominant pitch-class changes have separate lanes. These estimates are available for the current file and selected analysis track.

The portable ZIP includes FFmpeg and ffprobe for multi-track selection and additional formats. For a development build, place [FFmpeg and ffprobe](https://ffmpeg.org/download.html) beside the Studio executable or on `PATH`. Without them, Studio uses the first audio track through the Windows decoder when available. Choose **Retry tracks** after fixing a track discovery error.

## Live audio and screen input

Switch to **Live Input** and select a scene. The demo's **Audio + video input** scene routes the screen row and audio brightness to separate strips so you can see both at once.

| Control | What it does |
| --- | --- |
| **Capture audio** | Captures audio playing through the default or selected Windows playback device using WASAPI loopback. The meters show RMS, Bass, Mid, and Treble. |
| **Use system volume** | Checked by default. Uses standard loopback on the selected playback device. Clear it to capture audio from other apps across all playback devices before Windows applies playback-device volume or mute. |
| **Low % / Max %** | Set the measured levels where each band reaches zero and full brightness. **Input %** shows the measured signal, and **Output %** shows the level sent to effects after applying the range. Studio saves these ranges with the project. |
| **Capture row** | Reads a horizontal row of colors from the selected display. **Y %** moves the row vertically. **From %** and **To %** set the horizontal extent, and **Reverse** flips its direction. |
| **Use video row** | On the selected layer, maps the captured row to the layer's LED range. |
| **Audio brightness** | On the selected layer, uses Volume (RMS), Bass, Mid, or Treble to scale brightness. Choose **None** for constant brightness. |

The **Audio Level** effect fills the layer's LED range using the selected RMS, Bass, Mid, or Treble **Output %**. Choose a fill direction, a solid, gradient, or rainbow foreground, and a background color. The same **Low % / Max %** settings also control this effect when it uses media audio in Player.

**Audio Bands** gives bass, mid, and treble their own sections and colors, each driven by its **Output %**. **Screen & Video Colors** maps the configured capture row in Live Input or the middle row in Player. **Sparkle & Flash** fades seeded clusters over time and can add a full-range flash every twelfth cycle.

If the meters move but the LEDs do not react in preview, select the scene you want to run and check that its layer uses **Audio Level**, **Audio Bands**, or **Audio brightness**. A row-based layer needs video in Player or an enabled screen capture in Live Input to receive colors.

## Connect LED controllers

1. Stop output if it is running, then open **Configuration → Devices → Add**.
2. Enter the controller's hostname or IP address without a scheme, path, or port. Set the HTTP port (default **80**) and WebSocket port (default **81**), then choose **Discover**. Studio reads `/get-conf` from the HTTP endpoint and adds the strips in the controller's hardware order.
3. Select a controller to edit its name or endpoint. Select a strip to edit its name, count, enabled state, or base color. Use the arrows to change hardware order only when the project needs to match a different order on the controller. **Apply** commits the device edits as one undoable change in the project. Removing a controller or strip prompts before deleting dependent layers.
4. Choose **Start LEDs**. Every project controller needs a configured host and at least one LED. The demo includes unconfigured hardware. Studio checks the controller's strip counts before connecting, so the project's order and counts must match the firmware.
5. Choose **Stop LEDs** before editing devices. Studio tries to send black RGB and the legacy VAUX auxiliary-off message before closing the connection.

Studio sends raw RGB over WebSocket in hardware strip order. Disabled strips keep their full byte length and send black. Each controller has an independent sender that replaces older unsent frames with the latest preview. If discovery succeeds and output fails, check that the WebSocket port is reachable and that the configured counts still match the controller.

Set the project render rate under **Configuration → Render rate…**. Studio targets **50 FPS** by default and supports **1–50 FPS**. Each scheduled render updates the LED preview and supplies a fresh frame to active controllers. Save the project to keep the selected rate.

Project limits are **32 controllers**, **8 strips per controller**, **16,384 LEDs per strip**, and **65,536 LEDs per controller**.

## Projects and persistence

**File → Save** (**Ctrl+S**) updates the current project file or asks for a filename on the first save. **File → Save As** (**Ctrl+Shift+S**) asks for a filename and makes that file the current project. **File → Open project** (**Ctrl+O**) opens a Studio JSON file.

Projects save in format version 8. Studio opens versions 1 through 7 with their existing Scene cues on the **All Strips** lane. For versions 1 through 6, Studio moves the previous media link and its cues into the first playlist entry. Cues from projects without a media link move to the demo timeline. Studio turns each saved Look from versions 1 through 3 into a Scene with the Look's name and layer order. A Look that was the sole user of a single Scene takes that Scene's place. Multi-scene Looks get their own layers while effects stay shared. Studio also fills in missing Live Input settings, using your previous audio ranges if available.

The project saves the Media library, playlist order, and each track's cues. Media in the project folder or its subfolders uses a relative path, so you can move those files together. When you reopen the project, the first track loads paused and LED output is stopped.

**Edit → Undo** (**Ctrl+Z**) and **Redo** (**Ctrl+Y**) apply to project edits. The project title shows an asterisk when there are unsaved changes.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| The video pane reports that preview is unavailable | Check that the WebView2 Runtime is installed. The demo transport can still preview effects. |
| A local file opens but cannot play | Try a file encoded with codecs supported by the installed WebView2 Runtime. Studio plays the file as provided. |
| Live audio meters stay at zero | Select the playback device that is receiving audio, enable **Capture audio**, and play audio through that device. |
| A scene appears black | Verify that the scene has layers, that the layer and target strip are enabled, and that bound audio or video inputs have a signal. |
| Discovery fails | Check the controller address and HTTP port. If discovery works but LEDs stay dark, check the WebSocket port and compare the project strip counts with the controller. |

## Source layout

| Area | Responsibility |
| --- | --- |
| [WinForms app](Visualedizer.WinForms.csproj) | Dockable workspace, library, layer inspector, timeline, media player, and capture controls. |
| [Core](Core/Visualedizer.Core.csproj) | Project entities, shared references, validation, and device interfaces. |
| [Engine](Engine/Visualedizer.Engine.csproj) | Effect rendering, layer compositing, input modulation, and per-controller output. |
| [Infrastructure](Infrastructure/Visualedizer.Infrastructure.csproj) | JSON project storage, HTTP discovery, and the legacy WebSocket adapter. |
