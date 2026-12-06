# Visualedizer Studio: WinUI 3 client redesign

## 1. Summary and technology choices

Create a separate `Client.WinUI/` solution using C#, .NET 10, WinUI 3, and MVVM. Deliver a self-contained Windows 11 x64 portable application, including its analysis dependencies.

Preserve the existing client and server, including current uncommitted changes. Use a fresh configuration format without a legacy importer.

The new client will include:

- All existing effects, screen/image capture, laser DMX, auxiliary strobe, shortcuts, and automatic collection cycling.
- Editable scenes and collections using live references.
- Layered effects and audio-driven filters.
- Video playback with audio, preprocessing, editable synchronization cues, and file-based look-ahead.
- Embedded video preview and a detachable fullscreen player.

**Recommended libraries**

| Purpose | Choice |
|---|---|
| UI | WinUI 3, CommunityToolkit.Mvvm |
| Playback | Windows `MediaPlayer` and WinUI `MediaPlayerElement` |
| Media preparation | FFmpeg/ffprobe for audio extraction and playback-compatible conversion |
| Live audio capture | NAudio/WASAPI |
| Live DSP | NWaves |
| Offline music analysis | Bundled Python worker using librosa, NumPy, and SciPy |
| Persistence | Versioned JSON using System.Text.Json |

Microsoft provides a native WinUI playback control; actual format support depends on the container and codecs. Probe files and convert unsupported inputs to a cached H.264/AAC MP4 rather than assuming every AVI or WebM file plays natively. Preserve the source file and its audio/video timing. ([WinUI playback](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/media-playback), [Media Foundation formats](https://learn.microsoft.com/windows/win32/medfound/supported-media-formats-in-media-foundation))

Librosa provides beat/tempo and audio-feature analysis under the ISC license. NWaves supplies managed DSP primitives. Essentia is another capable option, but its licensing and native integration make librosa preferable here. ([Librosa](https://github.com/librosa/librosa), [Beat analysis](https://librosa.org/doc/0.11.0/beat.html), [NWaves](https://github.com/ar1st0crat/NWaves), [Essentia licensing](https://essentia.upf.edu/licensing_information.html))

## 2. Object model and runtime architecture

Separate the solution into `App`, `Core`, `Engine`, `Infrastructure`, and `Tests` projects, plus an `AnalysisWorker` directory. Core contains no UI, hardware, or media-framework dependencies.

### Main objects

| Object | Responsibility and relationships |
|---|---|
| **Project** | Owns devices, effects, scenes, collections, media, rules, and timelines. |
| **Device** | Connection settings, discovered hardware layout, strips, and auxiliary outputs. |
| **LedStrip** | Stable identity, device reference, hardware index/count, logical direction, enabled state. |
| **EffectDefinition** | Reusable typed effect settings, identified by ID. |
| **EffectInstance** | Places an effect on a strip or strip range; references its definition and stores optional parameter overrides. Runtime animation state belongs to the instance. |
| **FilterDefinition / FilterInstance** | Reusable processing settings and their placement in an ordered filter chain. |
| **Scene** | A complete arrangement of strip layers and auxiliary-output assignments. |
| **Collection** | An ordered set of scene references activated together as one look; supports toggle, hold, and automatic cycling. |
| **MediaAsset** | Original file, selected audio track, prepared playback file, and analysis-cache identity. |
| **AnalysisResult** | Timestamped feature curves, detected beats, accents, regions, and analysis metadata. |
| **Cue** | Editable time, duration, target, action, transition, and assignment; references existing entities. |
| **Rule** | Maps a detected feature/event to an action, with threshold, sensitivity, cooldown, and duration. |

```mermaid
flowchart LR
    Project --> Devices["Devices → strips / auxiliary outputs"]
    Project --> Collections["Collections → scenes"]
    Collections --> Layers["Strip effect instances → filters"]
    Media["Video playback clock"] --> Scheduler
    Analysis["Offline analysis / look-ahead"] --> Scheduler
    Live["Live audio features"] --> Layers
    Scheduler --> Layers
    Layers --> Renderer["Compositor"]
    Renderer --> Transport["Per-device WebSocket output"]
```

### Live editing and composition

- Store relationships by stable IDs; collections never contain cloned scenes or device snapshots.
- Editing a shared definition updates all references. An explicit **Make independent** action creates a new definition.
- Provide undo/redo, reference usage indicators, and replacement/removal handling when deleting referenced entities.
- Apply validated edits at frame boundaries through an engine command queue. Internal immutable render plans are permitted for thread safety; they are not saved collection snapshots.
- Preserve animation state for ordinary parameter edits. Reset only affected instances when their type, source, or topology changes.
- Composite layers in explicit order with opacity and Normal, Add, Multiply, and Screen blending. Apply layer filters before blending and strip filters afterward.
- Filters process incoming pixels. A filter-only layer transforms the accumulated lower layers, allowing audio modulation over any existing effect.
- Scene ordering within a collection determines overlapping layer order. Auxiliary outputs use the last enabled assignment because they are channel values rather than pixels.

### Runtime interfaces and transport

Define boundaries for `IEffectRenderer`, `IFrameFilter`, `IAudioFeatureSource`, `IMediaTransport`, `IAnalysisService`, `IEventScheduler`, `IDeviceTransport`, and `IProjectStore`.

- One render clock and shared audio-feature service feed all devices.
- Default output rate: 50 FPS, configurable.
- Each device has a persistent connection and a bounded latest-frame queue; a slow device cannot stall other devices or accumulate stale frames.
- Preserve `/get-conf` discovery, port 81 RGB streaming, exact device frame lengths, firmware strip ordering, and existing VAUX auxiliary messages.
- Maintain independent reconnect state per device. Reconnect sends current output rather than replaying missed frames.
- Stop sends black LED frames and auxiliary-off messages before disconnecting.
- No firmware changes or new wire protocol are required.

## 3. Music analysis, cues, and filters

### Preprocessing workflow

**Open video → select audio track → Analyze → Generate cues → Preview/edit → Play**

Extract timestamp-aligned PCM and run the analysis worker outside the UI/render process. Use a versioned job protocol with progress, cancellation, structured failures, and result files. Python is bundled; users do not install it.

Analyze:

- Tempo estimates and beat positions.
- Onsets and strong transient accents.
- RMS energy and quiet/loud regions.
- Bass, midrange, and treble energy.
- Spectral changes and candidate section boundaries.
- Dominant pitches/pitch classes and tonal changes, where sufficiently reliable.

Treat tonal results as descriptive features, not guaranteed polyphonic note transcription. Allow manual BPM correction and suppress unreliable detections.

Cache analysis by media fingerprint, audio-track selection, analyzer version, and settings. Store dense feature curves separately from editable cues so changing assignments never requires reanalysis.

### Automatic assignment

Default to **sections plus accents**:

- Structural and sustained energy changes select scenes from a user-editable palette.
- Selected strong accents activate short effect layers.
- Beats primarily drive pulse/filter envelopes rather than creating one cue per beat.
- Tone changes can influence hue or select tagged effects.
- Seeded assignment makes regeneration reproducible.

Expose cue density, sensitivity, minimum scene duration, and accent cooldown. Initial defaults: eight-second minimum automatic scene spacing and one-second accent cooldown, with nearby detections merged.

Generated cues remain ordinary editable objects. Users can move, disable, replace, resize, or lock them. Regeneration replaces only unlocked generated cues and preserves manual cues.

### Look-ahead mode

Analyze a rolling window of **file audio**, initially five seconds ahead, using the same feature/event contracts and a lighter managed DSP pipeline.

- Fill the initial analysis window before synchronized playback begins.
- Provide simple rules such as “strong bass onset → pulse,” “quiet region → dim scene,” and “energy rise → enable saturation filter.”
- Use onset, energy, band-energy, and spectral-change rules; full-track structural analysis remains the preprocessing mode.
- On seek, discard obsolete buffered analysis and refill at the new position.
- If analysis falls behind, show synchronization buffering and pause playback until the required window is available.
- Live device audio remains immediate and reactive; it cannot anticipate future audio.

### Filter controls

Each modulation exposes source, frequency range, normalization, response curve, attack/release, amount, and output limits.

Starter mappings:

- Bass magnitude → brightness.
- Midrange magnitude → hue offset.
- Treble magnitude → saturation.
- Beat envelope → pulse intensity.
- Quiet-region state → dimming.

Sources can be a selected audio device or the media audio features. Timeline cues can enable filters, set their strength, or activate them for a duration. Unavailable live sources decay to neutral rather than retaining stale peaks.

### Timing and overrides

- Media playback position is authoritative during video playback; ordinary live operation uses a monotonic clock.
- Pause and buffering freeze timeline-driven lighting. Seek reconstructs state at the destination without firing skipped transient events.
- Loops start a new cue iteration and reset transient state.
- Support playback-rate changes and configurable per-device synchronization offsets.
- Manual collection activation temporarily overrides timeline output; reset or hold-release restores the state appropriate to the current playhead.
- Use deterministic instance seeds and bounded checkpoints for stateful effects so seek results are reproducible.
- The existing firmware has no presentation timestamps, so offsets compensate measured latency; exact simultaneous physical output across devices is not guaranteed.

## 4. Compact studio interface and persistence

Use one shared editor with **Live**, **Timeline**, and **Devices** views.

- **Left:** searchable library of effects, filters, scenes, collections, and media.
- **Center:** strip previews and ordered layer stacks; video preview and waveform/event tracks in Timeline.
- **Right:** compact property inspector with collapsible groups, numeric entry beside sliders, parameter search, multi-selection editing, and visible modulation bindings.
- **Bottom:** transport, audio meters, connection status, output timing, and master stop.
- **Live:** collection launch buttons, toggle/hold shortcuts, cycling, and live source selection.
- **Timeline:** zoom, waveform, section/beat markers, cue dragging/resizing, optional beat snapping, rule editor, and locked/manual cue indicators.
- **Devices:** hardware discovery, strip order/count, routing, connection state, and synchronization offset.

Use resizable panes, virtualized lists, keyboard navigation, and dark/light themes. Advanced properties expand within the inspector rather than opening separate effect dialogs.

A detachable player shares the same playback session. Transfer the video presentation between embedded and detached views; never create a second audible playback stream.

Save projects as versioned JSON with relative media references where possible. Keep analysis and conversion caches outside the project document. Include atomic saves, Save As, recovery autosave, missing-media relinking, and a clear dirty-state indicator. Saving does not persist transient running/paused states or automatically start hardware output on launch.

**YouTube is deferred from the first release.** Its downloader and maintenance requirements add a separate dependency surface. Keep media import extensible so a later download-first provider can feed the existing local-file workflow.

## 5. Delivery order and acceptance tests

Implement in this order:

1. Solution skeleton, project model, persistence, transport, and a solid-color vertical slice.
2. Shared studio editor, live references, compositor, filters, and all existing effect/output features.
3. Video playback, detachable player, timeline clock, seeking, and conversion fallback.
4. Offline analysis, automatic assignments, cue editing, and look-ahead rules.
5. Portable distribution, diagnostics, documentation, and end-to-end verification.

Acceptance coverage:

- **Protocol:** byte-exact RGB and VAUX fixtures, unequal strip lengths, disabled targets, auxiliary-off behavior, disconnect/reconnect, and slow-device isolation.
- **Live model:** changes propagate through multiple collections without restart; overrides, duplication, deletion, and undo/redo behave predictably.
- **Effects:** all current effect types and controls have parity; filter ordering, blending, clamping, hue wrapping, and smoothing are verified.
- **Analysis:** synthetic clicks, tones, silence, and energy transitions produce expected features; varied music fixtures validate useful cue density and editable assignments.
- **Synchronization:** pause/resume, forward/backward seek, loops, rate changes, audio-track changes, and look-ahead starvation produce no duplicate or skipped-state errors.
- **Media:** test MP4, AVI, and WebM fixtures, including a conversion-required file, silent video, corrupt input, and canceled preparation.
- **Persistence:** save/reload retains references and edits; recovery and missing-media relinking work.
- **Distribution/UI:** run on a clean Windows 11 x64 machine without installed .NET or Python; verify compact layouts, DPI scaling, keyboard use, and second-monitor fullscreen.
- **Performance:** measure a documented multi-device workload at 50 FPS; target cue dispatch within one render interval and separately report physical LED latency and jitter.

Record dependency versions and redistribution notices in the release. Completion means a working portable client with full agreed functionality, not only an architectural scaffold.
