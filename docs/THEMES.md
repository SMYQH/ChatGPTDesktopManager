# Local themes and wallpapers

In **Appearance**, choose **Import wallpaper** to add a PNG or JPEG from your device. Select it in the library to preview it. Use **Import theme** for a ZIP that contains CSS and may also include wallpaper.

To use a theme inside ChatGPT, fully quit ChatGPT and choose **Enable in-app themes**. Select **Use current profile** or **Use wallpaper profile** in the debugger prompt. The wallpaper profile has separate browser data and may require another sign-in. The manager applies the selected theme after connecting. Use **Apply selected theme** to retry after sign-in or apply another theme. To close the session, save your work, fully quit ChatGPT, and choose **Restore official appearance** to return to your usual profile. [Debugger and recovery](SECURITY.md)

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
