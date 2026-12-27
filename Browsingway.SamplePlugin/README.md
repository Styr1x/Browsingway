# Browsingway.SamplePlugin

A small Dalamud plugin that shows how **your own plugin** can use Browsingway to display web content: websites, or your own interface made with HTML, CSS and JavaScript.

It is made to be read and copied. It is not a part of Browsingway: it only gets built in debug builds and is never shipped to users.

![The tab "Own interface" of the sample](../docs/images/plugin-api.png)

## Examples

Every tab of the window is one file in [`Examples`](Examples) and stands on its own:

| Tab           | File                                                  | Shows                                                                                                       |
|---------------|-------------------------------------------------------|-------------------------------------------------------------------------------------------------------------|
| Website       | [`WebsiteExample.cs`](Examples/WebsiteExample.cs)     | A website in your ImGui window, with one call per frame. Address, loading errors, back, forward and reload. |
| Own interface | [`InterfaceExample.cs`](Examples/InterfaceExample.cs) | Your own files from the [`web`](web) directory as an interface. Messages from C# to JavaScript and back.    |
| Free drawing  | [`TextureExample.cs`](Examples/TextureExample.cs)     | Web content as a texture: rotated in a window, and as a clock without any window. You send the mouse on your own. |
| Window        | [`WindowExample.cs`](Examples/WindowExample.cs)       | A window that Browsingway manages for you, and an overlay that you suggest to the user.                     |

[`Plugin.cs`](Plugin.cs) contains the few lines that every plugin needs. [`SampleWindow.cs`](SampleWindow.cs) shows when to create the first web content, and what to tell the user as long as Browsingway is missing or not allowed.

## Try it

**Without the game**: start `Browsingway.Dev.Host`, it loads Browsingway and this plugin. Click **Open sample**.

**In the game**:

1. Build it with `dotnet build -c Debug`.
2. Add the full path of `Browsingway.SamplePlugin\bin\x64\Debug\Browsingway.SamplePlugin.dll` to the dev plugin locations of Dalamud (`/xlsettings`, **Experimental**).
3. Enable **Browsingway Sample** in the plugin installer. Browsingway 2.0 has to be installed as well.
4. Enter `/bwsample`. Browsingway asks once whether the plugin may show web content.

## Use it in your own plugin

1. Copy [`BrowsingwayClient.cs`](BrowsingwayClient.cs) into your project. It has no dependencies, and your plugin doesn't need a reference to Browsingway.
2. Create the client in the constructor of your plugin, it doesn't matter which plugin gets loaded first:

   ```csharp
   _client = new BrowsingwayClient(pluginInterface, framework, log);
   ```

3. Create a web content when the user opens your window, and draw it:

   ```csharp
   _content ??= _client.CreateWebContent(new WebContentOptions { Url = "https://dalamud.dev" });

   // Every frame, inside of your ImGui window
   _content.Draw(ImGui.GetContentRegionAvail());
   ```

4. Dispose the client together with your plugin.

Your plugin should still work without Browsingway, not everybody has it installed. `_client.IsAvailable` and `_client.Permission` tell you what to expect.

Everything else is in the [API documentation](../IPC_API.md).
