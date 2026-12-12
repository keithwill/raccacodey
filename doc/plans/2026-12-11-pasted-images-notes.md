# Pasted images: notes

## Step 1

- `chat.json` is mapped by JSON converters in `ChatStore` (`SerializeChat`, `DeserializeChat`), not by separate saved records: `SavedChat` still holds `ChatMessage`s, and `SavedTurn` gained `Images` (`ChatImage`s) and `MissingImages`. Each image is written as `{ "mimeType", "file" }`. Unknown types get `.bin`.
- `MissingImages` is saved too (left out when 0), so "Image missing" survives the chat being saved again after a file went missing. A turn and its message share each image object after reading, as they do while sending.
- A message of only images made the chat's title blank, so `LiveChat.GetTitle` now falls back to "New chat" when the first line is empty.
- `SendAsync` can't be unit tested, because a `LiveChat` writes its folder; its tests are integration tests in `Sessions/ChatImagesTests.cs`. `Interrupt` wasn't touched, and the existing subagent tests (trigger 3) cover it.
- `AtomicFile.WriteAllBytes` is new. A file name in `chat.json` that isn't a plain name in the images folder is treated as missing.

## Step 2

- The thumbnails in the box use `blob:` URLs that `chat.js` makes, not `data:` URIs: a `data:` URI went back to the page in a render as large as the image, and a 15 MB image took 0.9 s to add, against 0.3 s now. `ChatComposer` revokes them on remove, send and dispose. Step 3 has no blob for saved images, so it needs `data:` URIs, made once per image and not on every render.
- The limits are unchanged: 8 images, and 40 MB as 40 × 1024 × 1024 bytes, checked in `chat.js` before a file is read and again in `ChatComposer.AddImage`. They live as constants in `ChatComposer` and are passed to `initComposer`.
- Any paste with files is taken, so non-image files on the clipboard are refused rather than pasted as text. The subagent's line shows whenever there are images while a subagent works, not only after a send.
- The fake server needed `MaxRequestBodySize = null`, or Kestrel's 30 MB default refused a 4K screenshot. Its token count is the request's length / 4, base64 included, so the box shows millions of tokens after an image there; real servers count images their own way.
- An image-only message shows as an empty bubble until step 3.

## Step 3

- `UserMessageView` takes `Images` and `MissingImages` from `ChatTurnView`. It makes each image's `data:` URI once, when the `Images` list changes by reference, and its `ShouldRender` skips renders while the turn's reply arrives, so a large image isn't sent to the page again. Step 4's `ContinueWithoutImagesAsync` must give the turn a new `Images` list, not change the old one in place, or the message keeps showing them.
- The full-size view is `ImageDialog`, with no header, closed by Escape, a click outside or its Close button. The image is shown at its own size, scaled down to fit in the window.
- A message of only images has no text and no copy button. Interruptions (`UserMessageItem`) are still text only.
- The fake server counts base64 in its tokens, so a chat with images reports far more tokens than its context there; after a restart the app's own estimate (1000 characters per image) shows instead.

## Step 4

- The vision field is `"modalities": { "vision": bool, "video": bool, "audio": bool }` at the top level of `/props`, beside `default_generation_settings`, as `get_res_props` in llama.cpp's `tools/server/server-context.cpp` (master, 2026-12-11) writes it. Anything else, or no `/props`, is "doesn't say" and gives no warning.
- `ChatManager` keeps only true and false answers, by server and model (not the entered context size), so a server that didn't answer is asked again. A false answer stays until the app restarts, even if the server is restarted with an `mmproj`; sending still works.
- "Try again without images" only shows for a failed turn (not after the round trip limit). It takes the images out of the turn and its message in `chat.json`, but their files stay in the `images` folder until the chat is deleted.
- The fake server's `--no-vision` says `vision: false` in `/props` and refuses any request with images with status 400; without it `/props` says `vision: true`. For step 5: the warning's text is "This model can't take images, as far as the server says."

## Step 5

- `design.md` has a section "Images the user sends", and `images/` in its storage tree. The README's list of what the app does has a line on images. No limit changed in step 2, so the docs give 8 images and 40 MB. The checks for the user are still open.
