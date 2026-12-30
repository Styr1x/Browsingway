<div align="center">

<img src="Browsingway/images/icon.png" width="128" alt="Browsingway">

# Browsingway

**Web pages inside of Final Fantasy XIV: ACT and IINACT overlays, videos, guides, or any other website.**

A [Dalamud](https://github.com/goatcorp/Dalamud) plugin. Play in real fullscreen (with G-SYNC) and still see everything you need.

[Getting started](#getting-started) | [IINACT and ACT](#iinact-and-act) | [Visibility rules](#visibility-rules) | [What's new in 2.0](#whats-new-in-20) | [Security](#security) | [Troubleshooting](#troubleshooting) | [For developers](#for-developers)

![Raid timeline, browser and damage meter on top of the game](docs/images/overview.png)

<sub>All pictures show the development app with sample data.</sub>

</div>

## Features

- **Overlays**: any website as part of the game, with its own size, position, zoom, opacity and framerate
- **Fixed positions**: attach overlays to a corner or side of the screen, they adapt to its size
- **Browser window**: a small browser with tabs, right in the game
- **Visibility rules**: show, hide or stop overlays in combat, in duties, in PvP or while ACT or IINACT is running
- **Click-through**: overlays only get in the way if you want them to
- **Custom CSS and JavaScript** for every overlay
- **Made for ACT and IINACT**: overlays can start and stop together with them
- **Current Chromium** with GPU acceleration, in its own process
- **API** for other plugins that want to show web content

## Getting started

1. Open the plugin installer with `/xlplugins`, search for **Browsingway** and install it.
2. Browsingway asks to download Chromium once, about 200 MB. Click **Install missing dependencies** and wait until it is done.
3. Open the settings with `/bw config` and select the **Overlays** tab.
4. Click **+**, enter a name and the URL of the website, and click **Save**.
5. Move the overlay to its place. Turn on **Click Through** as soon as everything fits, then it doesn't catch your mouse anymore.

If you want to use the overlay with the mouse, turn on **Locked** instead. Clicks on fully transparent parts go to the game then, everything else can still be clicked.

![Settings of an overlay](docs/images/overlay-settings.png)

### Fixed positions

Overlays are normal windows by default, you move and resize them with the mouse. If you want them to stay in exactly the same place, attach them to the screen under **Positioning**:

![Position settings with a preview, and the overlay in the same place on the screen](docs/images/position.png)

- Choose a corner, a side or the center as **Mode**, or click one of the small squares in the preview. **Fullscreen** covers the whole screen.
- Set the distance to that point and the size. The blue area in the **Preview** shows where the overlay is going to be, click **Save** to move it there.
- All values are percentages of the screen. If the size of the game changes, e.g. with another resolution or in window mode, the overlay moves and resizes automatically. An overlay in the bottom right corner stays there.

### Browser window

`/bw browser` opens the browser window. It is independent from your overlays, use it for guides, videos and so on.

![Browser window](docs/images/browser.png)

## IINACT and ACT

Both provide the data for damage meters, timelines and callouts, Browsingway shows them. You only need one of the two.

### IINACT

[IINACT](https://github.com/marzent/IINACT) is a Dalamud plugin as well, so there is no other program to start.

1. Install IINACT, see its [installation guide](https://www.iinact.com/installation/).
2. Enter `/iinact` in the chat.
3. Choose one of the overlays under **Overlay URI generator** and copy the text next to **URI**.
4. In `/bw config`, add an overlay and paste the text as its URL.

The URL looks like this:

```
http://proxy.iinact.com/overlay/cactbot/ui/raidboss/raidboss.html?OVERLAY_WS=ws://127.0.0.1:10501/ws
```

### ACT

1. Install [ACT](https://advancedcombattracker.com/) with the [OverlayPlugin](https://overlayplugin.github.io/docs/setup/).
2. In ACT, open **Plugins** > **OverlayPlugin WSServer** > **Stream/Local Overlay** and click **Start**.
3. Choose an overlay in the **URL Generator** at the bottom and copy the URL.
4. In `/bw config`, add an overlay and paste the URL.

![WSServer of the OverlayPlugin in ACT](https://user-images.githubusercontent.com/569324/148692825-f29e41ae-cec5-4144-974f-394e14ec108a.png)

### Showing them only when you need them

In 1.x these were the "ACT/IINACT optimizations", "Hide out of combat" and so on. They are [visibility rules](#visibility-rules) now. Two rules are enough for most overlays:

- If NOT **Act Available** then **Disable**
- If NOT **In Combat** then **Hide** after 10 sec

The overlay disappears 10 seconds after a fight, and only runs together with ACT or IINACT. Use **In Duty** instead of **In Combat** for timelines and callouts, you want to see them before the fight starts.

### Changing the settings of an overlay page

Many overlays have their own settings. Click the settings button of the overlay, or use **Open in Browser** under **Advanced** if it is click-through. The page opens in a tab that shares its settings with the overlay, you can see its name next to the address. Changes in Ember Overlay for example are visible immediately:

![Settings of Ember Overlay next to the overlay](docs/images/page-settings.png)

For cactbot, open its config page in the same way as an overlay or in the browser window:

```
http://proxy.iinact.com/overlay/cactbot/ui/config/config.html?OVERLAY_WS=ws://127.0.0.1:10501/ws
```

## Visibility rules

Rules change the visibility of an overlay automatically. You find them under **Visibility** in the settings of the overlay. **Add from preset...** contains the most common ones.

### The three states

| State        | You see it | It runs | Good for                                                                                   |
|--------------|------------|---------|--------------------------------------------------------------------------------------------|
| **Visible**  | yes        | yes     |                                                                                            |
| **Hidden**   | no         | yes     | Coming back immediately. The page keeps its content, and you still hear its sound.         |
| **Disabled** | no         | no      | Saving memory and CPU. The page is closed and loads again later, logins and settings are kept. |

### How rules work

Browsingway starts with the **Base Visibility** and goes through the rules from top to bottom. Every rule that applies changes the state, all others are skipped. **The last rule that applies wins**, use the arrows to change the order.

| Action      | Effect                                                              |
|-------------|---------------------------------------------------------------------|
| **Show**    | Always visible, also starts a disabled overlay                      |
| **Hide**    | Hides a visible overlay, a disabled one stays disabled              |
| **Enable**  | Makes a disabled overlay visible, a hidden one stays hidden         |
| **Disable** | Always disabled                                                     |

| Trigger           | Applies                                                                        |
|-------------------|--------------------------------------------------------------------------------|
| **In Combat**     | During a fight                                                                 |
| **In Duty**       | In dungeons, trials, raids and so on, also between the fights                  |
| **In Pvp**        | In PvP areas                                                                   |
| **Act Available** | While ACT or IINACT is running                                                 |
| **Logged In**     | While you play a character, not on the title screen or in the character selection |

**If NOT** turns the trigger around. With **(+delay)** a rule waits until the trigger has been in this state for some seconds.

### Examples

| What you want                          | Base Visibility | Rules                                                                                      |
|----------------------------------------|-----------------|--------------------------------------------------------------------------------------------|
| Only in combat                         | Visible         | If NOT **In Combat** then **Hide**                                                         |
| In a duty **or** in combat             | Hidden          | 1. If **In Duty** then **Show**<br>2. If **In Combat** then **Show**                       |
| In a duty **and** in combat            | Visible         | 1. If NOT **In Duty** then **Hide**<br>2. If NOT **In Combat** then **Hide**               |
| Only in combat, and only with ACT      | Visible         | 1. If NOT **Act Available** then **Disable**<br>2. If NOT **In Combat** then **Hide**      |
| Music, but not on the title screen     | Visible         | If NOT **Logged In** then **Disable**                                                      |

### Common mistakes

- **The overlay runs although it should be disabled**: a **Show** or **Enable** comes after the **Disable**. Move **Disable** below them.
- **The overlay is visible although it should be hidden**: an **Enable** or **Show** comes after the **Hide**. Move **Hide** below them.
- **The overlay never disappears**: a rule does nothing if it doesn't apply, it is not reversed. "If **In Combat** then **Show**" needs **Hidden** as Base Visibility, or use "If NOT **In Combat** then **Hide**".
- **You still hear a hidden overlay**: use **Disable** instead of **Hide**, or turn on **Muted**.
- **The overlay needs a moment to appear**: it was disabled and has to load first. Use **Hide** if it has to be there immediately.
- **A yellow "!"** in front of a rule means that another rule has the same trigger but does the opposite.

Move the mouse over the **?** at the end of a rule to read it as a sentence. In cutscenes and group pose you don't need any rules, Dalamud hides all plugins there unless you have changed that.

## What's new in 2.0

Version 2.0 is an extensive rewrite of nearly everything. It has been tested in the game for months, and with a large number of automatic tests.

**New**

- Browser window with tabs
- [Visibility rules](#visibility-rules) instead of a few fixed options
- [Fixed positions](#fixed-positions) with a preview, they adapt to the size of the screen
- Custom JavaScript
- Web addresses in the chat can be opened with a click (off by default)
- API for other plugins

**Security**

- Updated Chromium to 158
- Chromium runs with reduced rights: it can't access the memory of the game or change your files
- The browser window can be limited to sites that you allow
- Other plugins need your permission to show web content

**Fixed**

- Muted overlays are muted from the start ([#92](https://github.com/Styr1x/Browsingway/issues/92))
- Crash when closing the game or unloading the plugin ([#94](https://github.com/Styr1x/Browsingway/issues/94))
- Click-through works with Windows scaling ([#96](https://github.com/Styr1x/Browsingway/issues/96))
- Several games can run at the same time ([#88](https://github.com/Styr1x/Browsingway/issues/88))
- A hanging browser doesn't freeze the game anymore
- Half transparent overlays have the right colors
- Text can be selected, sliders can be dragged, and fast typing keeps its order

**Updating from 1.x**

Your overlays, their settings and logins are kept. A few things need to be considered:

- **Version 1.x can't read the settings of 2.0.** Browsingway saves your old settings as `Browsingway.1.x.json` in `%AppData%\XIVLauncher\pluginConfigs`. If you want to go back, rename that file to `Browsingway.json` while the game is closed.
- Half transparent overlays look brighter than before. They were too dark, change the opacity if you liked it that way.
- If you run a second game, it has its own logins and page settings.
- The chat command `/bw overlay [name] act` is gone, use a [visibility rule](#visibility-rules) instead. All others still work.

## Security

A browser inside of a game deserves some caution, so this got a lot of attention in 2.0:

- **Reduced rights**: Chromium runs in its own processes with low integrity. Windows then denies access to the memory of the game and changes to anything but the cache of the browser.
- **Only open allowed sites**: if you enable it, the browser window asks before it opens any other site, including links and redirects.
- **Separate storage**: every overlay and every plugin has its own cookies, logins and settings.
- **No access to your PC**: websites in the browser window can't connect to programs on your PC or in your network. The only exceptions are ACT, IINACT and local addresses that you have entered in the URL of an overlay.
- **Links from chat** are off by default, they come from strangers.

![Question before opening a site that is not allowed](docs/images/blocked-site.png)

Your normal browser is still better protected: Chromium's own sandbox isn't available here, and security updates only come with new versions of Browsingway. Use your normal browser for websites you don't trust.

> [!WARNING]
> **Never run the game as administrator.** Chromium loses a part of its protection then, and this is not only about Browsingway: every plugin you have installed gets full control over your PC as well. A single bug or a harmful plugin is enough to do serious damage. Neither the game nor Dalamud needs these rights.

## Commands

| Command                                 | Effect                                       |
|-----------------------------------------|----------------------------------------------|
| `/bw config`                            | Opens the settings                           |
| `/bw browser`                           | Opens the browser window                     |
| `/bw overlay [name] [setting] [value]`  | Changes an overlay, e.g. in a macro          |

The name of the overlay is written without spaces. These settings are available:

| Setting                                                     | Value                             |
|-------------------------------------------------------------|-----------------------------------|
| `url`                                                       | address of the website            |
| `visibility`                                                | `visible`, `hidden`, `disabled`   |
| `hidden`, `disabled`, `muted`, `locked`, `typethrough`, `clickthrough`, `fullscreen` | `on`, `off`, `toggle` |
| `reload`                                                    | none, loads the page again        |

For example `/bw overlay DPS clickthrough toggle`.

## Troubleshooting

**The overlay is there, but shows no data**
- IINACT: `/iinact` has to show "Listening on 127.0.0.1:10501" next to **WebSocket Server**.
- ACT: the status of the WSServer has to be **Running**.
- Click **Reload** in the settings of the overlay, it may have been faster than ACT.

**A cactbot page stays empty**
- cactbot has to download several megabytes, and the server is sometimes very slow. Wait a moment, then click **Reload**.

**I can't click or move an overlay**
- Turn off **Click Through** and **Locked** in its settings, and check that the mode under **Positioning** is **System**.

**Something else**
- Open the log with `/xllog`, filter it by "Browsingway" and create an [issue](https://github.com/Styr1x/Browsingway/issues).

## Linux

Browsingway works on Linux, but this is experimental and *not supported*.

- Newer versions of Dalamud and XIVLauncher.Core include the necessary .NET dependencies. Don't install your own into the Wine/Proton prefix, they can conflict and cause crashes.
- If the performance is bad, try a more recent version of Proton. Proton-GE 10.27 works well, but others may also. You may need a custom fork of XIVLauncher to change the version.
- If it stops working after you have changed the Wine/Proton version, delete the contents of `~/.xlcore/pluginConfigs/Browsingway`. Chromium gets installed again with the next start. This also deletes logins and settings of the pages, but not your overlays.
- If that doesn't help, clear your Wine or Proton prefix in the `Wine` tab of the XIVLauncher settings.
- Not every version of Wine or Proton lets the game use the textures of Browsingway's render process. Browsingway notices that and copies the frame data through shared memory instead, the log then says so. This works everywhere, but costs some performance, more with large overlays that change a lot.
- If overlays stay empty anyway, set **Frame transport** in the settings to **Shared memory**.

## For developers

### Web content in your own plugin

![Web page as the interface of another plugin](docs/images/plugin-api.png)

Other Dalamud plugins can use Browsingway to show websites or their own HTML interface: inside of an ImGui window, as a texture, or in a window managed by Browsingway. Copy one file into your plugin and start:

```csharp
client = new BrowsingwayClient(PluginInterface, Framework, Log);
content = client.CreateWebContent(new WebContentOptions { Url = "https://dalamud.dev" });

// Every frame, inside of your ImGui window
content.Draw(new Vector2(800, 600));
```

See the [API documentation](IPC_API.md) and the [sample plugin](Browsingway.SamplePlugin), it has an example for everything.

### Building Browsingway

You need an installed Dalamud. Tests and the development app also need the Chromium files of the installed plugin.

```
dotnet build -c Debug
```

- `Browsingway.Dev.Host` runs Browsingway and the sample plugin in a normal window, without the game. Both can be unloaded and loaded again. It uses its own config and browser cache in `%LocalAppData%\Browsingway.Dev.Host`.
- `dotnet test Browsingway.Tests -p:Platform=x64` runs the tests, most of them with the real renderer. Set the environment variable `BROWSINGWAY_TEST_TRANSPORT` to `SharedMemory` to run them like on a system that can't share textures.
- `Browsingway.Dev.Support` contains the stand-ins for Dalamud that the tests and the dev app use.
- `Browsingway.SamplePlugin` shows how to use the API, its [README](Browsingway.SamplePlugin/README.md) explains how to try it in the game.
- Pages of debug builds can be inspected at `http://localhost:9223` or with `chrome://inspect`.
- `/bw dev restart` restarts the renderer of debug builds, `/bw dev restart wait` holds it until a debugger is attached.

## Credits

Browsingway started as a fork of [BrowserHost](https://github.com/ackwell/BrowserHost) by ackwell. Thanks to everyone who has contributed code, reports and ideas since then.
