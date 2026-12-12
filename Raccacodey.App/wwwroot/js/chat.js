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

    // The component decides whether blank text can be sent, because it knows whether there are images.
    async function send(textarea, composer) {
        const text = textarea.value;
        if (!await composer.invokeMethodAsync("Send", text)) return;
        // Keeps what was typed in the meantime.
        textarea.value = textarea.value.startsWith(text) ? textarea.value.slice(text.length) : "";
        textarea.dispatchEvent(new Event("input", { bubbles: true }));
    }

    function readBase64(file) {
        return new Promise((resolve, reject) => {
            const reader = new FileReader();
            // A data: URI, of which only the part after the comma is the base64.
            reader.onload = () => resolve(reader.result.slice(reader.result.indexOf(",") + 1));
            reader.onerror = () => reject(reader.error);
            reader.readAsDataURL(file);
        });
    }

    function formatSize(bytes) {
        // Up, so that a file just over the limit doesn't seem to be at it.
        return `${Math.ceil(bytes / (1024 * 1024))} MB`;
    }

    // Checks what it can before reading a file, so that a file that is refused isn't read, and then hands the
    // images to the component one at a time. The component checks them again, and shows the refusals.
    async function addFiles(files, composer, limits) {
        const refusals = [];
        let room = await composer.invokeMethodAsync("GetRoomForImages");
        for (const file of files) {
            const name = file.name || "The image";
            if (!limits.types.includes(file.type)) {
                refusals.push(`${name} isn't a PNG, JPEG, GIF or WebP image.`);
            } else if (file.size > limits.maxBytes) {
                refusals.push(`${name} is ${formatSize(file.size)}, and an image can be at most ${formatSize(limits.maxBytes)}.`);
            } else if (room <= 0) {
                refusals.push(`${name} wasn't added, because a message can have at most ${limits.maxCount} images.`);
            } else {
                // The component frees the URL when it is done with the image.
                const url = URL.createObjectURL(file);
                try {
                    const refusal = await composer.invokeMethodAsync("AddImage", file.type, await readBase64(file), url);
                    if (refusal) {
                        refusals.push(refusal);
                        URL.revokeObjectURL(url);
                    } else {
                        room--;
                    }
                } catch {
                    refusals.push(`${name} couldn't be read.`);
                    URL.revokeObjectURL(url);
                }
            }
        }
        await composer.invokeMethodAsync("ShowRefusals", refusals);
    }

    function hasFiles(dataTransfer) {
        return dataTransfer?.types.includes("Files") ?? false;
    }

    return {
        // Called after each render. Scrolls to the end unless the user has scrolled up.
        follow: function (scroller, always) {
            if (!scroller) return;
            const state = states.get(scroller) ?? attach(scroller);
            if (always) state.follow = true;
            if (state.follow) scrollToEnd(scroller, state);
        },

        // The box takes pasted and dropped images, and the limits say which.
        initComposer: function (textarea, composer, box, limits) {
            if (!textarea) return;

            // A paste with files takes the images and refuses the rest, and lets nothing in as text, such as the
            // HTML that comes with an image copied from a page. A paste of only text is left alone.
            box.addEventListener("paste", event => {
                const files = [...(event.clipboardData?.files ?? [])];
                if (files.length === 0) return;
                event.preventDefault();
                addFiles(files, composer, limits);
            });

            // Only drags with files are taken here. Dragged text is left to the text box.
            box.addEventListener("dragover", event => {
                if (!hasFiles(event.dataTransfer)) return;
                event.preventDefault();
                event.dataTransfer.dropEffect = "copy";
                box.classList.add("dropping");
            });
            box.addEventListener("dragleave", event => {
                if (!box.contains(event.relatedTarget)) box.classList.remove("dropping");
            });
            box.addEventListener("drop", event => {
                box.classList.remove("dropping");
                if (!hasFiles(event.dataTransfer)) return;
                // Otherwise the page would open the file, or a text file would go into the text.
                event.preventDefault();
                addFiles([...event.dataTransfer.files], composer, limits);
                textarea.focus();
            });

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
