# Browsingway

Browsingway is a Dalamud plugin for FFXIV. It renders web content with Chromium inside of the game: overlays (e.g. for ACT or IINACT), a browser window with tabs, and web content of other plugins.

## Architecture

```
Game process
  Browsingway.dll (Dalamud plugin)  <-- IPC --> other Dalamud plugins
        ^
        | RPC (FlatBuffers over shared memory), textures are shared through Direct3D.
        | Where that doesn't work (Wine): raw pixels in shared memory (`SharedFrameBuffer`), never through the RPC
        v
Browsingway.Renderer.exe (CefSharp, starts the processes of Chromium)
```

| Project                    | Content                                                                            |
|----------------------------|------------------------------------------------------------------------------------|
| `Browsingway`              | The plugin: settings, windows, visibility rules, API for other plugins             |
| `Browsingway.Renderer`     | Separate process that hosts Chromium, so a crash doesn't take the game down        |
| `Browsingway.Common`       | Everything both of them need, mainly the RPC. The schemas are in `FlatBuffers/`    |
| `Browsingway.SamplePlugin` | Example for the API, with `BrowsingwayClient.cs` that other plugins copy to use it |
| `Browsingway.Tests`        | Tests, most of them use the real renderer                                          |
| `Browsingway.Dev.Host`     | Runs the plugin and the sample plugin in a normal window, without the game         |
| `Browsingway.Dev.Support`  | Stand-ins for Dalamud, used by the tests and the dev host                          |

Release builds only contain the first three.

Good places to start: `Browsingway/Plugin.cs`, `Browsingway/Services/OverlayManager.cs`, `Browsingway/Services/RenderProcessManager.cs`, `Browsingway.Renderer/Program.cs` and `Browsingway.Renderer/WebContent.cs`.

## Terms

Use these words in code, comments and documentation:

- **Web content**: something that shows web pages, like a tab of a browser. In the renderer it is always a `WebContent`, its `WebContentKind` says who shows it:
  - **Overlay**: configured by the user, has its own window
  - **Browser tab**: part of the browser window
  - **Plugin web content**: belongs to another plugin (`PluginWebContent`)
- **Page**: only what is currently loaded in a web content. Following a link opens another page in the same web content.
- **Frame**: one complete painted state of a web content, as the game shows it
- **Layers**: what Chromium paints, the view with the page and a popup on top (e.g. an open dropdown). Together they become a frame.
- **Frame data**: the pixels of the frames. The **frame transport** is the way they get from the renderer to the plugin, as a shared texture or through shared memory.
- **RPC**: messages between the plugin and the renderer
- **IPC**: functions for other plugins, everything about it is in `Browsingway/Services/PluginIpc`

## Build and test

```
dotnet build -c Debug
dotnet test Browsingway.Tests -p:Platform=x64
```

- An installed Dalamud is needed, the tests also use the Chromium files of the installed plugin.
- The output is in `out/`. The game may be using these files. Build in a copy of the repository if they are locked.
- FlatSharp generates the code for the schemas during the build.
- `DependencyManager._cefVersion` has to match the version of the CefSharp package.
- Some tests depend on the real state of the keyboard, typing meanwhile can let them fail.
- `BROWSINGWAY_TEST_TRANSPORT=SharedMemory` runs all tests with the frame data in shared memory, do that after changes to textures or painting.

## Rules

- **Settings** (`Browsingway/Configuration.cs`): the version is 1 and stays 1 until 2.0 is released, change the migration 0 -> 1 instead. After the release, new versions need a new migration. Enums are stored by name, so never rename a value after the release.
- **API for other plugins** (`IPC_API.md`): after the release of 2.0 things may only be added within an API version. `PluginIpcContractV1Tests` checks that. Changes have to be made in `IPC_API.md`, `BrowsingwayClient.cs` and the sample plugin as well.
- **Security**: websites are untrusted. The renderer runs with reduced rights (`ReducedRights.cs`), remote debugging is only available in debug builds.
- The plugin sends the complete state of all web contents to the renderer (`SyncWebContents`). Only things the user or another plugin does once are separate messages, e.g. reload.
- Never wait for the renderer in the thread of the game.
- The renderer is not trusted either: check everything the plugin reads from shared memory (`SharedFrameReader`).

## Code style

- Tabs, CRLF, braces on a new line
- Private and internal fields start with an underscore (`_camelCase`), constants as well
- Explicit types instead of `var`
- Comments are short and explain why, not what
