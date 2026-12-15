# Local themes and wallpapers

In **Appearance**, choose **Import wallpaper** to add a PNG or JPEG from your device. Select it in the library to preview it. Use **Import theme** for a ZIP that contains CSS and may also include wallpaper.

Importing an existing theme ID keeps the saved copy. Select it in the library or give the new theme a different ID. If the import succeeds but the list fails to reload, choose **Refresh library**.

Save your work and fully quit ChatGPT. **Enable in-app themes** starts ChatGPT immediately with your current profile and applies the selected theme. The local debugger allows other processes on your computer to connect without authentication. Choose **Apply selected theme** or **Restore official appearance** to change the appearance without restarting ChatGPT. You can apply a theme again after restoring if the debugger is still connected. [Debugger and recovery](SECURITY.md)

If ChatGPT is already running, quit it from its tray menu and retry. Alternatively, save your work and confirm **Force close ChatGPT** in Appearance. Unsaved work can be lost. The manager waits for verified processes to exit, then starts ChatGPT with the current profile and applies the selected theme automatically. Canceling leaves the session unchanged. If verification fails, the manager stays open and explains how to retry.

Close the manager window during a session to keep your wallpaper running. Click the manager's system tray icon to reopen it. To exit the manager, fully quit ChatGPT first, then choose **Exit** in the manager's tray menu. If ChatGPT is unresponsive, save your work before confirming **Force close ChatGPT and exit**. Unsaved work may be lost.

**Pause theme** temporarily removes the theme. **Resume theme** reapplies it. Both work in the same ChatGPT session and keep the debugger warning visible.

The wallpaper image is written on the root element and the readability tint on the body, because Chromium discards a single declaration that mixes `var()` with a multi-megabyte data URL. Structural panes stay transparent so they share one wallpaper tint. Menus and controls retain their own styling.

**Wallpaper transparency** sets how much of the image stays visible, from 0% (the surface stays opaque) to 100%, and defaults to 30%. Each theme keeps its own value, and **Reset to default** removes the stored value again. The tint lives in its own small stylesheet, so moving the slider never repeats the multi-megabyte transfer or the image decode.

Before applying or checking a wallpaper, the manager waits up to one second while trying to bring ChatGPT forward so a minimized or tray-hidden window can render. Slider changes keep focus in the manager. Reapplying the same wallpaper checks the current page before reusing the image, including when the transparency changes.
If the transparency was saved and ChatGPT stays connected after a failed live update, select that wallpaper and choose **Apply selected theme** to retry.

## Create a theme ZIP

Save this example as `theme/manifest.json` in UTF-8 without a byte-order mark.

```json
{
  "schemaVersion": 1,
  "id": "selection-blue",
  "name": "Blue selection",
  "css": "body ::selection { color: #fff; background-color: #264d73; }"
}
```

- Use a unique `id` of 1–64 lowercase ASCII letters, digits, or hyphens. Start it with a letter or digit.
- Set `name` to a nonblank display name of up to 80 characters without control characters.
- To bundle an image, add `"wallpaper": "assets/wallpaper.png"` and place the image at `theme/assets/wallpaper.png`. Use a lowercase asset name with the same naming rules as the ID and a `.png`, `.jpg`, or `.jpeg` extension.
- Set `css` to an empty string for a wallpaper-only theme. Include only the documented manifest keys.

Put `manifest.json` at the ZIP root. For a theme with wallpaper, include the image as a file entry under `assets/`. Run the command for your layout from the `theme` folder. Use a new output filename if you want to keep an earlier ZIP. [bsdtar manual](https://github.com/libarchive/libarchive/blob/master/tar/bsdtar.1)

```powershell
# CSS only
tar.exe -a -cf ../selection-blue.zip --options zip:compression=store manifest.json

# CSS with wallpaper
tar.exe -a -cf ../selection-blue-wallpaper.zip --options zip:compression=store manifest.json assets/wallpaper.png
```

## Supported CSS and file limits

CSS accepts up to 8,192 ASCII characters. Use `body` or `body ::selection` as the selector. Both accept `color` and `background-color` with three- or six-digit hex colors. The `body` selector also accepts `font-family` with `system-ui`, `sans-serif`, `serif`, or `monospace`. Use each property at most once per rule.

- The manifest can use up to 32 KiB.
- A wallpaper can use up to 10 MiB. Use a single-frame PNG or JPEG of up to 16,384 pixels per side and 50,000,000 pixels total.
- The ZIP parser caps input at 32 MiB, 32 entries, and 64 MiB expanded. Each entry can expand to at most 200 times its compressed size. Version 1 accepts only the manifest and its optional wallpaper.
