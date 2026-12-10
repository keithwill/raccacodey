window.raccacodeyChat = (function () {
    // How close to the end scrolling down has to come before new text is followed again.
    const NEAR_END_PX = 40;

    // Whether each scroller follows new text, so that chats don't share it.
    const states = new WeakMap();

    function distanceFromEnd(scroller) {
        return scroller.scrollHeight - scroller.clientHeight - scroller.scrollTop;
    }

    function scrollToEnd(scroller, state) {
        scroller.scrollTop = scroller.scrollHeight;
        // So that the scroll event of this isn't taken for the user's.
        state.lastTop = scroller.scrollTop;
    }

    function attach(scroller) {
        const state = { follow: true, lastTop: scroller.scrollTop };
        states.set(scroller, state);

        scroller.addEventListener("scroll", () => {
            const top = scroller.scrollTop;
            const distance = distanceFromEnd(scroller);
            if (top > state.lastTop && distance <= NEAR_END_PX) {
                state.follow = true;
            } else if (top < state.lastTop && distance > 1) {
                // Any distance counts, or the next text would undo a small scroll, or a smooth one that
                // has only begun. With no distance left, it wasn't the user: the content got shorter.
                state.follow = false;
            }
            state.lastTop = top;
        }, { passive: true });

        // The scroller gets smaller when the composer grows.
        new ResizeObserver(() => {
            if (state.follow) scrollToEnd(scroller, state);
        }).observe(scroller);

        return state;
    }

    // Enter while an input method is composing only accepts its text. Some report that with the key
    // code and not with isComposing.
    function isComposing(event) {
        return event.isComposing || event.keyCode === 229;
    }

    async function send(textarea, composer) {
        const text = textarea.value;
        if (!text.trim() || !await composer.invokeMethodAsync("Send", text)) return;
        // Keeps what was typed in the meantime.
        textarea.value = textarea.value.startsWith(text) ? textarea.value.slice(text.length) : "";
        textarea.dispatchEvent(new Event("input", { bubbles: true }));
    }

    return {
        // Called after each render. Scrolls to the end unless the user has scrolled up.
        follow: function (scroller, always) {
            if (!scroller) return;
            const state = states.get(scroller) ?? attach(scroller);
            if (always) state.follow = true;
            if (state.follow) scrollToEnd(scroller, state);
        },

        initComposer: function (textarea, composer) {
            if (!textarea) return;
            textarea.addEventListener("keydown", event => {
                if (event.key !== "Enter" || event.shiftKey || isComposing(event)) return;
                // Here and not in .NET, which would be too late to keep the line break out.
                event.preventDefault();
                if (!event.repeat) send(textarea, composer);
            });
            textarea.focus();
        },

        send: async function (textarea, composer) {
            await send(textarea, composer);
            textarea.focus();
        },

        copyText: async function (text) {
            try {
                await navigator.clipboard.writeText(text);
                return true;
            } catch {
                return false;
            }
        },
    };
})();
