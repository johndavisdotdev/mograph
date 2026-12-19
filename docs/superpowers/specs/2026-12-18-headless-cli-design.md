# Headless rendering and project editing: design

Approved 2026-12-18. John chose approach A: "Go ahead and build A."

## Intent

Render frames and films, run solves, and inspect or edit projects without opening a window. On the Mac this covers
all of it. On Linux hosts (the dev box at 172.16.1.100 now, a farm server later) it covers project editing and solves.
Today every offline path (`--capture`, `--render-film`, `--bake-offline`) opens the full app window and waits on fixed
delays, and the app exits 0 even when a capture fails.

## Goals

- A console app, `mograph`, with these commands:
  - `render`: one frame to PNG;
  - `film`: frames to H.264 or ProRes through ffmpeg;
  - `solve`: a spacetime solve, saved;
  - `project`: show, set, add-layer, remove-layer, key, hide/show, camera.
- The app and the console app run the same code: one project reader, one animation, one dynamics/solve path, and one
  frame renderer.
- For the same project, time and settings, the console app's frame matches the app's `--capture --final` frame to
  within 2/255 per channel. The target is bit-identical, since the GPU kernel and uniforms are the same.
- Failures give a nonzero exit code and say why.

## Non-goals

- Rendering on Linux. There is no Metal there, and a Vulkan backend is approach B, not chosen.
- Avalonia.Headless. The preview draws through the compositor's Metal surface, so it would not render.
- Moving the files that are already free of the UI (the layer model, the solver bridge, Metal interop) into a new
  assembly.

## Approaches

| | Approach | Status |
|---|---|---|
| **A** | Console app on a shared core, Mac renders headless, Linux edits and solves | **Chosen** |
| B | A plus a second GPU backend (shaders in Slang, compiled to Metal and Vulkan) | Deferred until a Linux machine with a real GPU joins |
| — | Headless mode of the existing app | Dropped: it cannot render |

## Design

The shared core lives in `Mograph.Controls`, which already holds the renderer, layers and solver bridge. Code there
that runs headless must not touch an Avalonia platform. Avalonia value types such as `Color` and `Color.Parse` are
fine.

1. **`IRenderScene`.** An interface over the scene state the renderer and animation read and write: camera, time,
   exposure, grade, guides, light speed (with its clamp), numerical/field settings, layers, spacetime, and the motion
   callbacks.
   - `KerrPreview` implements it with its existing properties.
   - `HeadlessScene` implements it with plain properties.
2. **`FrameRenderer`.** The non-UI half of `KerrPreview.OnFrame`: `GravityFor`, `CompileAsync`, `Carried`,
   `Uniforms`, the solved-light fetch, a synchronous shader build, and an IOSurface texture read back as BGRA.
   - `KerrPreview` calls it for compile and uniforms, and keeps its frame loop and compositor backend.
3. **Shared code moved into `Mograph.Controls`:**
   - `SceneAnimation`, retargeted from `KerrPreview` to `IRenderScene`;
   - `Timecode`;
   - `FilmProject.ReadCamera`, `Fps` and `Duration`.
4. **`ProjectFile`.** Project read/write, used by `MainWindow`, which adds the UI follow-ups: music, curve editor,
   selection.
5. **`SceneSimulation`.** Dynamics and the solve core from `MainWindow.Dynamics.cs`. `MainWindow` keeps the status
   text, progress bar and button.
6. **`PngWriter`.** A PNG encoder on `ZLibStream`, plus a box downscale for supersampling. This replaces the
   Avalonia-only `Bitmap.Save` path.
7. **Environment maps.** `SceneCompiler.LdrImage` decodes through `TextureDecoder` (ImageIO), not Avalonia's `Bitmap`.
   This fixes the silent sky-gradient fallback.
8. **`Mograph.Cli`.** A new project, assembly name `mograph`, that references `Mograph.Controls`.
   - On non-macOS, `render` and `film` refuse, saying why.
   - On Linux, `solve` needs the solver library built there.

## What is left to the builder

The internal names of helpers, file splits inside `Mograph.Controls`, and the CLI's help text.
