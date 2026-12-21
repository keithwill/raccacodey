# MudBlazor

Part of the [design](design.md). What MudBlazor's components do that surprised us. The colors are in [Theme and icon](theme.md).

## Dialogs

- **`DefaultFocus` in the options given to `ShowAsync` is ignored**, so it is set on `<MudDialog>`. Without it, the focus goes to the dialog, and `AutoFocus` on a field does nothing.
- **Escape doesn't close a dialog** unless `CloseOnEscapeKey` is set in its options. The server dialog leaves it off, because Escape in the open list of models would close the dialog too.
- **Waiting for a dialog's result** is what makes the page render settings that the dialog saved, since the settings have no event for the page.

## Menus

- **Tab closes a `MudMenu`**, so the keyboard can't reach buttons in a row inside it. The folder menu is the browser's own popover instead, which is drawn above MudBlazor's messages and dialogs, so its errors are shown inside the menu.
- **A menu opened with the mouse needs Escape twice** to close.
- **`ActivatorContent` adds a second tab stop**, and the focus is lost when the menu closes. The menu for the [reasoning effort](reasoning-effort.md#the-button-in-the-composer) uses `Icon` and `AriaLabel` instead.
- **An open menu that grows is placed wrongly**, because MudBlazor measures it in its old place, where the window's edge can make it narrower. The content of that menu has `width: max-content`, since the server's answer can make it larger while it is open.

## Fields

- **`MudSelect` shows a chosen item's content as it was at the render before**, so the field for the reasoning effort has a `ToStringFunc`. Otherwise it would show Medium when the server has just said that the level is On.
- **The arrow keys choose in a `MudSelect` at once**, so Enter changes nothing, and the list then stays on screen. Handling `OpenChanged`, even with nothing to do, renders the form again and closes it.
- **`MudAutocomplete` isn't done with a chosen value until `ValueChanged` is**, and then writes its text into the field again. The server form waits for the context size there, so choosing two models quickly on a slow server can briefly show the first name again. It doesn't wait for the reasoning efforts, which can take much longer.

## Buttons

- **MudBlazor makes every `button` a centered `inline-flex`**, so one that cuts its text with an ellipsis needs `display: block`.

## The theme's shades

- **`*Darken` is used both as the text of text and outlined alerts and as the hover background of a filled button**, so one value can't suit both on dark grays. `WarningDarken`, `ErrorDarken`, `SuccessDarken` and `InfoDarken` keep darker shades, so that hover darkens. The light shades are in `*Lighten`, and `app.css` uses `-lighten` for the text of those alerts.
- **Filled Error, Success and Info buttons and snackbars have dark text**, because white on them is about 3:1.
- **`ActionDisabledBackground`** is also the background of the chosen chat and process. It is `rgba(255,255,255,0.08)` instead of MudBlazor's 0.118, so that secondary text and the process states stay above 4.5:1 on it.
- MudBlazor's own Warning `#ffa800` is almost the amber of Primary, and its Error `#f64e62` is 4.39:1 on the background, so both are replaced.

## Styles

- Each component has styles of its own. Styles that several share, such as the frame and buttons of a question (`.question` and `.answers`) and the cards, are in `app.css`. A dialog that isn't a question must not use the class `question`, or it gets the question's warning border.
