// For PageFrame.
window.raccacodeyPage = {
    // Escape presses the close button, wherever the focus is, until that button is gone.
    closeOnEscape: function (closeButton) {
        if (!closeButton) return;

        document.addEventListener("keydown", function onKeyDown(event) {
            if (!closeButton.isConnected) {
                document.removeEventListener("keydown", onKeyDown);
                return;
            }
            if (event.key !== "Escape" || event.repeat || event.isComposing) return;
            // A dialog, a menu and the list of models close on their own, and so does a field that says so.
            const isForOther = event.target.closest?.("[data-own-escape]")
                || document.querySelector(".mud-dialog, .mud-popover-open:not(.mud-tooltip)");
            if (!isForOther) closeButton.click();
        });
    },
};
