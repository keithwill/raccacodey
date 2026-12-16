# Theme and icon

Part of the [design](design.md). The raccoon theme is in the UI only: icon, colors, empty states. Nothing in the prompts or replies.

## Colors

**The theme is dark only**, with no light one and no setting. The surfaces are warm charcoal grays, the sidebar darkest, like the mask, and the accent is amber. One class, `AppTheme`, holds the palette, for the main window and the "already open" one.

| Role | Color |
|---|---|
| Background | `#26272b` |
| Surface | `#303136` |
| BackgroundGray (sidebar) | `#1f2023` |
| Text | `#e6e3dd` |
| Secondary text | `#a8a59e` |
| Primary (amber) | `#e0a43a` |
| Secondary | `#94a0ad` |
| Warning | `#ff8a50` |
| Error | `#ff7a87` |

Success and Info are MudBlazor's. **Warning is orange**, to keep the questions apart from the amber.

**Every text has a contrast of at least 4.5:1 on its background.** On Background, Surface and BackgroundGray: text is 11.65, 10.13 and 12.72, secondary text 6.07, 5.28 and 6.63, and Primary, Warning, Error and Success are each above 5.1. The dark `#1f2023` is 7.40 on Primary and 6.50 on Error. Info is 4.41 on Surface, but is only used for the spinner there. A script that walks every text node, composites the backgrounds and lists ratios under 4.5 found the cases that needed a change. [MudBlazor](mudblazor.md#the-themes-shades) has the shades that had to change for this.

## The icon

The icon is a raccoon face with a dark mask and amber eyes, drawn as an SVG in `Raccacodey.App/Icon/raccacodey.svg`, with a viewBox of 256 and the theme's colors. One SVG serves every size.

- `python tools/make-icon.py`, from the repository's root, makes `raccacodey.ico` (nine sizes from 16 to 256) and `raccacodey.png` (256) beside it. They are checked in, so that building needs neither Python nor Edge. It needs Pillow, and Edge or Chrome to draw the SVG (`--edge <path>` for one at another place). It stops if a corner isn't transparent.
- Edge draws it with `--default-background-color=00000000`, for a transparent background with no margin. Each size is drawn in the top left of a 400-pixel page, because the headless window has a minimum size, and cut out.
- The project copies both files beside the executable. The exe has the icon built in, and [the window](photinox.md#the-window) sets it from those files. On Linux the window's icon is set but hasn't been seen, and macOS gets no icon until there is an app bundle.
- `Raccacodey.App/wwwroot/raccacodey.svg` is a byte-for-byte copy, for the empty chat. Copy it again when the icon changes, because the script doesn't.

## Empty states

- A chat without turns shows the raccoon, faded, with what to do first: choose a folder before the first message, or work in the scratch folder, and what the agent does without asking.
- While there are no chats, the sidebar says that they appear once they have a message.
- The message box has the focus when a chat appears, also after the first run's Save, after New chat and after opening a chat from the sidebar.
