# Notes: theme, icon and first-run polish

What each step of the [plan](2026-12-11-finish.md) learned that later steps need.

## Step 1: The theme

- **Colors** (in `AppTheme.cs`): the plan's table as it was, apart from Secondary `#94a0ad`, Warning `#ff8a50` (orange, so the questions stay apart from the amber; MudBlazor's `#ffa800` was almost the same color) and Error `#ff7a87` (MudBlazor's `#f64e62` is 4.39:1 on the background). Success and Info are MudBlazor's. Contrast on Background / Surface / BackgroundGray: text 11.65 / 10.13 / 12.72, secondary text 6.07 / 5.28 / 6.63, Primary 6.78 / 5.90 / 7.40, Warning 6.40 / 5.56 / 6.98, Error 5.96 / 5.18 / 6.50, Success 5.94 / 5.17 / 6.49. Dark `#1f2023` on Primary 7.40, on Error 6.50; the badge's `#000` on Warning 9.0.
- **Surprises**: MudBlazor uses the `*Darken` shade as the text of an alert and as the hover background of a filled button, which isn't readable on dark grays, so `WarningDarken`, `ErrorDarken`, `SuccessDarken` and `InfoDarken` are set lighter. Filled Error, Success and Info buttons and snackbars have dark text, because white on them is about 3:1. `ActionDisabledBackground`, the background of the chosen chat and process, is `rgba(255,255,255,0.08)` instead of 0.118, so that secondary text and the process states stay above 4.5:1 on it. `Info` is 4.41:1 on Surface, but is only used for the spinner there.
- **Checking the UI**: a script that walks every text node, composites the backgrounds and lists ratios under 4.5 found the cases above; all views of the step now pass. A second copy started while one runs shows the "already open" page on the same debug port, as a second page in `/json`. `CloseMainWindow()` returned false once while a background process ran; after stopping it, it closed normally.
- **For later**: `DeleteDialog` uses the class `question`, so the global `.question` in `app.css` gives its text the warning border and the margins of a question. That was already so, but it now shows as an orange box.

## Step 2: The icon

- **Files**: the source is `Raccacodey.App/Icon/raccacodey.svg` (viewBox 256, colors from the theme: grays, `#1f2023` mask, `#e6e3dd` muzzle and brow, `#e0a43a` eyes). Step 3 copies it to `wwwroot/raccacodey.svg` as it is. One SVG serves every size; no simpler one for 16 pixels was needed.
- **The script**: `python tools/make-icon.py` from the repository's root, or `--edge <path>` for another Edge or Chrome. It writes `Raccacodey.App/Icon/raccacodey.ico` (16 to 256, nine sizes) and `raccacodey.png` (256), and stops if a corner isn't transparent.
- **Edge**: `--default-background-color=00000000` gives a transparent background, with no margin, so Pillow needs no trimming. Each size is drawn in the top left of a 400-pixel page, because the headless window has a minimum size, and cut out.
- **Output**: the project copies both files next to the exe, as `raccacodey.ico` and `raccacodey.png` in `bin/...` and the publish folder. `Program.cs` sets the window's icon from there, and skips it if the file is missing; that was checked by renaming the `.ico`. Explorer, the taskbar and Alt+Tab haven't been looked at yet, so step 4 does that with the publish.
