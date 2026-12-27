# Browsingway IPC API

> **API version 1, part of Browsingway 2.0.**

With this API other Dalamud plugins can render web content with Browsingway: inside of their own ImGui windows, freely on the screen, or in a window managed by Browsingway.

## Quick start

Copy [`BrowsingwayClient.cs`](Browsingway.SamplePlugin/BrowsingwayClient.cs) into your plugin, it wraps everything below. Your web contents then also survive an update of Browsingway:

```csharp
client = new BrowsingwayClient(PluginInterface, Framework, Log);
content = client.CreateWebContent(new WebContentOptions { Url = "https://dalamud.dev" });

// Every frame, inside of your ImGui window
content.Draw(new Vector2(800, 600));
```

[`Browsingway.SamplePlugin`](Browsingway.SamplePlugin) is a complete plugin with an example for everything.

Without the client file, the same looks like this:

```csharp
var create = PluginInterface.GetIpcSubscriber<string, string>("Browsingway.WebContent.Create");
var draw = PluginInterface.GetIpcSubscriber<string, string>("Browsingway.WebContent.Draw");

// Once
JsonNode result = JsonNode.Parse(create.InvokeFunc("""{ "url": "https://dalamud.dev" }"""))!;
string webContent = (string)result["webContent"]!;

// Every frame, inside of your ImGui window
draw.InvokeFunc($$"""{ "webContent": "{{webContent}}", "width": 800, "height": 600 }""");
```

## Basics

### Web contents

A **web content** belongs to your plugin and shows a website or your own files, like a tab of a browser. It stays the same when it loads another page. There are three ways to show it, you can also combine them:

| Way                                                               | Use it for                                                                         |
|-------------------------------------------------------------------|------------------------------------------------------------------------------------|
| [`WebContent.Draw`](#webcontentdraw)                              | Inside of your ImGui window. Mouse and keyboard just work.                         |
| [`WebContent.GetTexture`](#webcontentgettexture)                  | Full control: any shape, any place, several times. You send the input.             |
| [`WebContent.Create`](#webcontentcreate) with [`window`](#window) | A window managed by Browsingway, like the overlays of the user. No drawing needed. |

### Pixels

All sizes and positions are real pixels of the screen, like in ImGui. Web contents follow the scale of Windows on top of that: with 150%, one with a width of 900 pixels has 600 CSS pixels. Use `zoom` if you want something else.

### Calling functions

- Every function takes one JSON object as a string and returns one as a string: `GetIpcSubscriber<string, string>`. Send `{}` if you have nothing to say.
- Call them from the framework or the draw thread. They return immediately, results of slow things arrive as [events](#events).
- `GetInfo` can be called from every thread, so you can use it in the constructor of your plugin.
- If Browsingway is not installed, not loaded or still downloads Chromium, Dalamud throws `IpcNotReadyError`.

### Answers

```json
{ "success": true, "ignoredFields": ["rotation"] }
```

```json
{ "success": false, "error": "invalid_value", "message": "width has to be between 1 and 8192", "field": "width" }
```

- `error` is a fixed code for your code, `message` a text for humans.
- `ignoredFields` is only there if you sent fields this version of Browsingway doesn't know.

| Error                 | Meaning                                                         |
|-----------------------|-----------------------------------------------------------------|
| `invalid_json`        | The request is not a JSON object.                               |
| `missing_field`       | A required field is missing, see `field`.                       |
| `invalid_value`       | A field has the wrong type or an impossible value, see `field`. |
| `unknown_web_content` | It doesn't exist (anymore) or belongs to another plugin.        |
| `unknown_action`      | `WebContent.Action` doesn't know this action.                   |
| `permission_denied`   | The user doesn't allow your plugin to show web content.         |
| `limit_reached`       | Too many web contents. The limit is 20 per plugin.              |
| `wrong_thread`        | Called from another thread than the framework or draw thread.   |
| `not_drawing`         | `WebContent.Draw` was called while ImGui doesn't draw.          |
| `internal_error`      | A bug in Browsingway, the details are in the log of Dalamud.    |

### Permission

The user is asked once per plugin whether it may show web content, and can change the answer in the settings. You don't have to do anything for it:

- The question appears when you create the first web content.
- Until it is answered your web contents exist, but stay empty. You can already use all functions.
- You get a `permission` event with the answer. If the user says no, your web contents are removed and all functions return `permission_denied`.
- The user can also remove the answer. You get `denied` for that as well, but the next web content you create asks again.

Use [`RequestPermission`](#requestpermission) if you want to ask at a better moment. If the user closes the question without an answer, only `RequestPermission` asks again before the next start of the game.

### Lifetime

- Web contents live until you remove them or your plugin unloads. Browsingway cleans up after you.
- Browsingway can be loaded, updated or unloaded at any time. Listen to these two channels (`GetIpcSubscriber<string, object>`):

| Channel                 | Meaning                                                    |
|-------------------------|------------------------------------------------------------|
| `Browsingway.Ready`     | Browsingway was loaded. Create your web contents now.      |
| `Browsingway.Disposing` | Browsingway gets unloaded. All your web contents are gone. |

At the start of your plugin, call `GetInfo` once: if it works, Browsingway is already there and `Ready` won't come. `Ready` arrives on the framework thread, `Disposing` can arrive on another one.

### Separation

Cookies, logins and storage are shared between your own web contents, but not with other plugins, the overlays or the browser of the user.

Your web contents may connect to programs on the same PC and in the local network, e.g. `http://localhost:8080`. For `fetch` the program has to allow it with CORS headers, as usual. Chromium blocks this for websites with `http://`, only ACT and IINACT work there. Pages with `https://`, `html` or `folder` are not affected.

## Compatibility

- Within an API version things are only added. New fields are optional, leaving them out keeps the old behavior.
- Ignore fields and events you don't know, both sides do that.
- Check `features` from `GetInfo` instead of a version number if you need something that was added later.
- Breaking changes get a new API version with new names (`Browsingway.V2...`). The old one keeps working next to it for a while.

## Functions

### GetInfo

`Browsingway.GetInfo` - works without permission.

```json
{
  "success": true,
  "apiVersion": 1,
  "pluginVersion": "2.0.0",
  "features": ["webContent.draw", "webContent.texture", "webContent.input", "webContent.html", "webContent.folder", "webContent.window", "overlay.suggest"],
  "permission": "undecided"
}
```

`permission` is `undecided`, `granted` or `denied`.

### RequestPermission

`Browsingway.RequestPermission` - asks the user, if they haven't decided yet. Returns the current `permission`, the answer arrives as a `Browsingway.Permission.{your internal name}` event: `{ "permission": "granted" }`.

### WebContent.Create

`Browsingway.WebContent.Create` - creates a web content and returns its ID.

You need exactly one of these:

| Field    | Type   | Description                                                                                          |
|----------|--------|------------------------------------------------------------------------------------------------------|
| `url`    | string | An `http` or `https` address.                                                                        |
| `html`   | string | The content itself, up to 10 MB.                                                                     |
| `folder` | string | A directory with your own files, starts with its `index.html`. The page can't read anything outside. |

Everything else is optional:

| Field             | Type   | Default | Description                                                                                   |
|-------------------|--------|---------|-----------------------------------------------------------------------------------------------|
| `name`            | string |         | Identifies the web content. The position of its window is only remembered with a unique name. |
| `width`, `height` | int    | 800x600 | Size in pixels, 1 to 8192. `WebContent.Draw` and `window` set it, a visible window wins.      |
| `zoom`            | float  | 100     | Zoom in percent, 10 to 500.                                                                   |
| `framerate`       | int    | 60      | Maximum frames per second, 1 to 144.                                                          |
| `muted`           | bool   | false   | Mutes it.                                                                                     |
| `transparent`     | bool   | true    | Without it, pages that don't set a background are white, like in a normal browser.            |
| `paused`          | bool   | false   | Stops painting. The page keeps running and can still play sound.                              |
| `css`             | string |         | Added to every page that gets loaded.                                                         |
| `js`              | string |         | Executed after every page was loaded.                                                         |
| `window`          | object |         | Shows it in a window of Browsingway, see below.                                               |

**Answer:** `{ "success": true, "webContent": "5f0c..." }`

#### window

| Field             | Type   | Default  | Description                                                                                                                   |
|-------------------|--------|----------|-------------------------------------------------------------------------------------------------------------------------------|
| `placement`       | string | `free`   | `free`: the user can move and resize it. `anchored`: at a fixed place. `fullscreen`: the whole screen.                        |
| `anchor`          | string | `center` | For `anchored`: `topLeft`, `top`, `topRight`, `left`, `center`, `right`, `bottomLeft`, `bottom`, `bottomRight`.               |
| `x`, `y`          | float  | 0        | `free`: first position in pixels. `anchored`: distance from the anchor in percent of the screen.                              |
| `width`, `height` | float  |          | `free`: first size in pixels, default is the size of the web content. `anchored`: 1 to 100 percent of the screen, default 50. |
| `visible`         | bool   | true     | Hides the window. The page keeps running.                                                                                     |
| `opacity`         | float  | 100      | 0 to 100.                                                                                                                     |
| `locked`          | bool   | false    | The user can't move or resize it.                                                                                             |
| `clickThrough`    | bool   | false    | Mouse and keyboard go to the game.                                                                                            |
| `typeThrough`     | bool   | false    | Only the keyboard goes to the game.                                                                                           |

### WebContent.Update

`Browsingway.WebContent.Update` - changes a web content. Takes `webContent` and any field of `WebContent.Create`, fields you leave out stay as they are. `"window": null` removes the window.

```json
{ "webContent": "5f0c...", "url": "https://example.com", "muted": true, "window": { "visible": false } }
```

A `url` that you have already set does nothing, even if the user has followed a link since then. Use the `navigate` action to go back to it.

### WebContent.Action

`Browsingway.WebContent.Action` - does something once.

| `action`       | More fields       | Description                                                            |
|----------------|-------------------|------------------------------------------------------------------------|
| `navigate`     | `url`             | Opens an address, like entering it in a browser.                       |
| `reload`       | `ignoreCache`     | Loads the page again.                                                  |
| `back`         |                   | Goes back in the history.                                              |
| `forward`      |                   | Goes forward in the history.                                           |
| `executeJs`    | `js`              | Executes JavaScript. Use messages if you need a result.                |
| `postMessage`  | `message`         | Sends any JSON value to the page, see [messages](#messages).           |
| `openDevTools` |                   | Opens the developer tools of Chromium.                                 |

```json
{ "webContent": "5f0c...", "action": "postMessage", "message": { "hp": 12345, "job": "WHM" } }
```

### WebContent.Draw

`Browsingway.WebContent.Draw` - draws it at the cursor of the current ImGui window. Call it every frame while your window is visible.

| Field             | Type   | Required | Default | Description                              |
|-------------------|--------|----------|---------|------------------------------------------|
| `webContent`      | string | Yes      |         |                                          |
| `width`, `height` | float  | Yes      |         | Size in pixels. It is resized to that.   |
| `opacity`         | float  | No       | 100     | 0 to 100.                                |
| `input`           | bool   | No       | true    | Forwards mouse and keyboard to the page. |

**Answer:** `{ "success": true, "drawn": true, "hovered": false, "focused": false }`

- It always takes up its size in your layout, like `ImGui.Image`. `drawn` is false while there is no picture yet.
- After a click into the page the keyboard goes to the page, until the user clicks somewhere else.
- If you stop calling it, the web content is not painted anymore, but keeps running. Messages still arrive immediately, but Chromium slows timers (`setInterval`, `setTimeout`) down to about one per second or less.

### WebContent.GetTexture

`Browsingway.WebContent.GetTexture` - returns the current picture.

**Answer:** `{ "success": true, "texture": 140234567890, "width": 800, "height": 600 }`

- `texture` is a pointer to an `ID3D11ShaderResourceView` of the game's device, which is also an `ImTextureID`. It is 0 while there is no picture yet.
- **It is only valid for the current frame.** Ask again in the next one, never store it.
- The format is BGRA with straight alpha, `ImGui.Image` and the draw list display it correctly.

```csharp
var texture = new ImTextureID((nint)(long)answer["texture"]!);
ImGui.GetForegroundDrawList().AddImageQuad(texture, topLeft, topRight, bottomRight, bottomLeft);
```

### WebContent.Input

`Browsingway.WebContent.Input` - sends input if you draw it on your own with `GetTexture`.

| `type`       | More fields                                   | Description                                                                 |
|--------------|-----------------------------------------------|-----------------------------------------------------------------------------|
| `mouseMove`  | `x`, `y`                                      | Position in pixels of the texture.                                          |
| `mouseDown`  | `x`, `y`, `button`, `clicks`                  | `button`: `left` (default), `right`, `middle`. `clicks`: 2 for the second click of a double click. |
| `mouseUp`    | `x`, `y`, `button`                            |                                                                             |
| `mouseWheel` | `x`, `y`, `deltaX`, `deltaY`                  | 1 is one step of the wheel.                                                 |
| `mouseLeave` |                                               | The mouse is not over the page anymore.                                     |
| `focus`      | `focused`                                     | The keyboard goes to the page while it is true.                             |
| `text`       | `text`                                        | Types a text.                                                               |

Held modifier keys are added automatically.

### WebContent.Remove

`Browsingway.WebContent.Remove` - removes a web content. Takes `webContent`.

### Overlay.Suggest

`Browsingway.Overlay.Suggest` - suggests a permanent overlay to the user. Opens the settings with the new overlay filled in. The user can change it, and nothing is stored unless they save it. That's why it also works before the user has answered the question for the permission.

| Field                                               | Type     | Required | Description                                                                  |
|-----------------------------------------------------|----------|----------|------------------------------------------------------------------------------|
| `name`                                              | string   | Yes      | Name of the overlay.                                                         |
| `url`                                               | string   | Yes      | An `http` or `https` address.                                                |
| `zoom`, `framerate`, `muted`, `css`, `js`, `window` |          | No       | Same as for `WebContent.Create`. Position and size only work for `anchored`. |
| `visibility`                                        | string   | No       | `visible` (default), `hidden` or `disabled`, before the rules are applied.   |
| `visibilityRules`                                   | object[] | No       | Evaluated in order, later rules win. See below.                              |

| Field of a rule | Type   | Required | Default | Description                                  |
|-----------------|--------|----------|---------|----------------------------------------------|
| `trigger`       | string | Yes      |         | `actAvailable`, `inCombat`, `inPvp`, `inDuty` or `loggedIn`. |
| `action`        | string | Yes      |         | `show`, `hide`, `enable` or `disable`. `hide` doesn't start a disabled overlay, `enable` doesn't show a hidden one. |
| `enabled`       | bool   | No       | true    |                                              |
| `negated`       | bool   | No       | false   | Applies if the trigger is **not** the case.  |
| `delay`         | int    | No       | 0       | Seconds until the rule applies.              |

The overlay belongs to the user afterwards, your plugin can't change or remove it.

## Events

Every web content has its own channel `Browsingway.WebContent.Event.{webContent}`. Events arrive on the framework thread.

```csharp
var events = PluginInterface.GetIpcSubscriber<string, object>($"Browsingway.WebContent.Event.{webContent}");
events.Subscribe(json => { /* { "event": "message", ... } */ });
```

| `event`      | More fields                   | Description                                                                             |
|--------------|-------------------------------|-----------------------------------------------------------------------------------------|
| `loaded`     | `url`, `status`               | A page was loaded completely. `status` is the HTTP status.                              |
| `loadFailed` | `url`, `reason`               | A page couldn't be loaded, e.g. `ERR_NAME_NOT_RESOLVED`.                                |
| `address`    | `url`                         | The address changed.                                                                    |
| `title`      | `title`                       | The title changed.                                                                      |
| `cursor`     | `cursor`                      | The page wants another mouse cursor, as in CSS. Only needed with `GetTexture`.          |
| `openWindow` | `url`                         | The user clicked a link that opens a new window. Nothing happens unless you handle it.  |
| `message`    | `message`, `url`              | The page has sent a message.                                                            |
| `restarted`  |                               | The render process has crashed. The page is loaded again, its state is lost.            |
| `permission` | `permission`                  | The user has answered the question.                                                     |

## Messages

Pages and plugins can send each other any JSON value, up to 1 MB.

```js
// Page -> plugin, arrives as the "message" event
browsingway.postMessage({ clicked: "teleport", id: 42 });

// Plugin -> page, sent with the "postMessage" action
window.addEventListener("browsingway", e => console.log(e.detail));
```

- Wait for `loaded` before you send the first message.
- Only the page itself can send messages, embedded frames can't.
- **Check `url` if your page can navigate to other websites:** they can send messages as well. Never execute something from a message without checking it.

## Version history

### API version 1

- Initial release
