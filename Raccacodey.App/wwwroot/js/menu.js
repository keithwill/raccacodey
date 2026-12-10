window.raccacodeyMenu = {
    // The right-click menu of the page itself offers Refresh, which would lose the chat on screen and
    // any unsent text. Text fields, links and selected text have menus of their own without it.
    removePageMenu: function () {
        document.addEventListener("contextmenu", event => {
            const hasOwnMenu = event.target.closest(":read-write, a[href]") || !getSelection().isCollapsed;
            if (!hasOwnMenu) event.preventDefault();
        });
    },
};
