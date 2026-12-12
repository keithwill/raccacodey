# Pasted images: sending pictures with a message

At the end of this plan, a user can paste an image into the message box, or drop an image file on it, and send it with the message to a model that can see images. The images show in the user's message, stay with the chat when it is saved, and go to the model again when the chat goes on. A model that can't take images is warned about, and a turn that failed because of them can be tried again without them.

It comes after [the releases](2026-12-11-releases.md), and works like yamca's paste. Anything the steps here learn that later steps need goes in `2026-12-11-pasted-images-notes.md` beside this file.

## Decisions

Made by the user on 2026-12-11:

- **Paste and drop.** Ctrl+V of an image in the message box, and dropping image files on it. There is no attach button or file picker.
- **Images are saved as files beside `chat.json`.** Each is written once to an `images` folder in the chat's folder, and `chat.json` names the file. `chat.json` is rewritten after every tool result, and base64 in it would be rewritten each time.
- **Images are sent as they are, with no scaling.** Scaling large ones down can be added later if they turn out to cost too much context. yamca doesn't scale either.
- **A model that can't take images is warned about, and a failed turn can be tried again without them.** The warning comes from llama.cpp's `/props` when it says so. Other servers only show their error, and the retry without images is the way out.

Chosen while planning, and easy to change:

- **PNG, JPEG, GIF and WebP.** Other image types, and files that aren't images, are refused with a message under the box. Dropping text files doesn't put them in the message.
- **At most 8 images per message, and 40 MB per image.** More is refused with a message. 40 MB is above even an uncompressed 4K screenshot, at 33 MB, with room for slightly larger 4K resolutions such as 4096×2160, so no screenshot is refused. The limits only guard against a mistake, such as dropping a huge file, and aren't what a model takes.
- **A message can be only images.** The send button works when the text is blank and there are images.
- **No images with a message that pauses a subagent.** That message reaches the main model as the result of `run_subagent`, which is text. While a subagent works, the box keeps its images and says that they go with the next message after it.
- **The file name is the SHA-256 of the bytes** and the type's extension, such as `images/3f2a….png`. The same image pasted twice is stored once. Deleting the chat deletes its folder, and so its images.
- **A missing image file doesn't stop a chat from loading.** The message is loaded without it, and its place in the user's message says "Image missing".
- **The schema version stays 1.** The image fields are new and optional, so older files still read, and older versions of the app would only fail on chats that have images.
- **Thumbnails in the box and in the message are 96 px high.** Clicking one in a message shows it full size in a dialog. Images the user sent are shown, unlike images in replies, which stay links as `design.md` says: they come from the user's own clipboard, as `data:` URIs, and can't send anything anywhere.

Not in this plan: an attach button, text or PDF attachments, images in replies, images from tools (such as a tool that reads an image file), scaling, cropping or editing, and pasting images into the subagent's prompt.

## What is known

At 43d72b1, with 933 unit tests.

### The engine already takes images

- `ChatImage(MimeType, Base64Data)` and `ChatMessage.Images` are in `Llm/ChatTypes.cs`. `OpenAIChatCompletionClient.BuildContent` sends a message with images as content parts: the text, then an `image_url` part with a `data:` URI for each. Messages without images stay a plain string. A unit test covers it.
- `ChatSession.AppendUser(content, images)` keeps them. Right after a summary, the message is merged into the summary's and takes its images. `EstimateTokens` counts 1000 characters per image.
- `HistoryCut` drops an image with the message it came with.
- `ContextSummarizer` sends the history as it is, images included.
- Nothing in `Raccacodey.App` passes images, so they are always null.

### Turns and saving

- `LiveChat.SendAsync(string text)` calls `Start(message)`, which makes a `ChatTurn(message)`, adds notes in front of the message, and runs `RunAsync`, which calls `_session.AppendUser(message)`. `Interrupt(string text)` hands the text to the subagent's run and adds a `UserMessageItem` to the turn.
- `ChatTurn.UserMessage` is the text the user typed, without the notes. It has no images.
- `SavedChat` has the model's `Messages` as `ChatMessage` records, serialized as they are, and the `Turns` as `SavedTurn`. Both are needed. Images passed today would go into `chat.json` as base64.
- `ChatStore.WriteChat` writes `chat.json` with `AtomicFile`. `LiveChat.Save` is called after the message is added, after each tool result, after a summary and at the end of a turn.
- `AppPaths` has `SessionFolder`, `ChatFile`, `ScratchFolder` and `BackupsFolder`. No other class works out paths. `ChatStore.Delete` removes the whole chat folder.
- A failed turn shows "Try again", which calls `ContinueAsync`. It resends the history as it is.

### The page

- `ChatComposer.razor` has a plain `<textarea>`. The page holds the text, and `chat.js`'s `initComposer` sends on Enter by calling the component's `[JSInvokable] Send(text)`, which returns whether the text can be cleared.
- `UserMessageView.razor` shows the text with a copy button. `ChatTurnView` shows it for `Turn.UserMessage`.
- `index.html` has no content security policy, so `data:` images load.
- The page talks to .NET through Photino's WebView channel, within the machine and not over SignalR, so yamca's raised SignalR limit doesn't apply. A large image is only a large string copied between WebView2's process and the app's.

### Servers

- `ServerProbe.GetContextSizeAsync` reads llama.cpp's `/props` (`n_ctx`), and is called by `LiveChat.FindContextSizeAsync` at the start of each run. A server that doesn't answer is normal and never stops a chat.
- Recent llama.cpp builds put `"modalities": { "vision": true|false, … }` in `/props`. Step 4 checks the name against a real build, or llama.cpp's source, before relying on it.
- `tools/fake-server.cs` already reads content that is a list of parts (`TextOf`). It has no reply about images.

## Design

### Engine

- `ChatTurn` gets `Images`, an `IReadOnlyList<ChatImage>`, empty when there are none, set by its constructor.
- `LiveChat.SendAsync(string text, IReadOnlyList<ChatImage>? images = null)`. Blank text is ignored only when there are no images. The images go to the turn and to `_session.AppendUser`. `Interrupt` stays text only.
- `ChatImage` is a record, so the turn and the message share the same objects.

### Saving

- `AppPaths.ImagesFolder(id)` is `<session>/images`.
- In `chat.json`, an image is `{ "mimeType": "image/png", "file": "3f2a….png" }`, in `messages[].images` and in `turns[].images`. `ChatStore` maps between that and `ChatImage`. `ChatMessage` and `ChatImage` don't change, and the client never sees a file name.
- `ChatStore` writes an image file only if it isn't there yet, and through `AtomicFile`, before the `chat.json` that names it. It remembers which `ChatImage` objects it has written, so each is hashed once and not on every save.
- Reading loads each named file. A missing or unreadable one is left out of the message and the turn, and the turn counts it in `MissingImages`, so that the page can say so.

### Adding images in the page

- `chat.js` gets a `paste` and a `drop` listener on the box in `initComposer`. A paste with image files takes them and lets nothing else through. A paste with only text is left alone. A drop takes the image files and refuses the rest. `dragover` shows that the box takes the drop.
- Each image is read as a blob, as yamca does, and its base64 is sent to the component's `[JSInvokable] AddImage(mimeType, base64)`, one at a time, with the blob's type.
- `ChatComposer` holds the pending images. They show as a row of thumbnails above the text, each with a remove button. Refusals show as a line under the box, which goes with the next change.
- `Send(text)` sends the text and the pending images, and clears them when it returns true. While a subagent works, `Send` only interrupts with the text, as now, and the images stay, with the line "Images go with the next message after the subagent."

### Showing them

- `UserMessageView` gets `Images` and `MissingImages`. The thumbnails come before the text. A click opens a MudBlazor dialog with the image at full size, up to the window's size. Missing ones show as a gray box with "Image missing".
- The copy button copies the text only.

### Models without vision

- `ServerProbe.GetVisionAsync(server)` returns `true`, `false` or null, from `/props` `modalities.vision`. Null when the server doesn't say.
- `LiveChat.CheckImagesAsync()` asks once per server and model, kept in `ChatManager`, and the composer calls it when the first image is added. When it is false, the box says "This model can't take images, as far as the server says." Sending still works, because the server may be wrong.
- A failed turn whose message has images shows "Try again without images" next to "Try again". It calls `LiveChat.ContinueWithoutImagesAsync()`, which removes the images from that turn's user message in the history and on the turn, saves, and continues. Images in earlier messages that worked stay.

## Implementation

Each step is one commit. All tests pass at the end of every step, and the build gives no warnings. UI checks set `RACCACODEY_DATA_DIR`, use the fake server, and are driven over the debug port, as `CLAUDE.md` describes.

- [x] **1. Images on turns, saved beside the chat** (5d75396)
  - Add `ChatTurn.Images` and `MissingImages`, `SendAsync` with images, `AppPaths.ImagesFolder`, the saved form of images and `ChatStore`'s writing and reading, as designed.
  - Unit tests: a turn and the session get the images, blank text with images is sent and without them isn't, the saved form maps both ways for messages and turns, and `Interrupt` is unchanged.
  - Integration tests in `Sessions/`: an image is written once and named in `chat.json`, which has no base64; the same image twice is one file; a chat with images reads back equal; a missing file loads the chat without the image and counts it; deleting the chat deletes the images. Run triggers 3 and 4.
  - Done when the tests pass, and a `chat.json` written by the tests has no base64.

- [x] **2. Pasting and dropping into the message box** (94ca434)
  - Add the paste and drop in `chat.js`, and the pending thumbnails with remove buttons, the refusals and the subagent's line in `ChatComposer`, and send the images.
  - Add a reply to the fake server, `images`, that says how many images the last user message has and their types, and list it in the comment at its top.
  - Done when, in the app: a pasted screenshot shows as a thumbnail and can be removed; a 4K one is added as it is; a pasted text still pastes as text; dropping a PNG and a JPEG adds both, and a `.txt` is refused; a ninth image and a file over 40 MB are refused; "images" with two images gets "2 images: image/png, image/jpeg" back; an image alone, with no text, is sent; while the fake server's `delegate wait` runs, a message pauses the subagent and the images stay. A 15 MB image is added without a noticeable wait.

- [x] **3. Images in the user's message** (0f32afa)
  - Show `Images` and `MissingImages` in `UserMessageView`, and the dialog at full size.
  - Done when, in the app: the sent images show in the message, a click shows one full size, and after closing and starting the app again the chat shows them the same. With an image file of a saved chat deleted, the chat loads with "Image missing" in its place. The copy button copies only the text.

- [x] **4. Models that can't take images** (f0b2b3f)
  - Check the name of `/props`' vision field against llama.cpp, and write it in the notes.
  - Add `ServerProbe.GetVisionAsync`, `CheckImagesAsync` and its warning, and "Try again without images" with `ContinueWithoutImagesAsync`.
  - Give the fake server a way to say it has no vision in `/props` and to refuse a request with images with status 400, as the step finds simplest, and list it in its comment.
  - Unit tests for reading `/props` with vision true, false and missing, and for removing the images of the last user message from the history. Run triggers 3 and 5.
  - Done when, against the fake server without vision: adding an image shows the warning; sending fails with the server's error; "Try again without images" sends the text alone and gets an answer; the turn and, after a restart, the saved chat no longer have the images. With vision, there is no warning.

- [x] **5. Docs** (77e1b59)
  - `design.md`: a short section on images the user sends, with a link to this plan: paste and drop, sent full size, stored beside `chat.json`, shown unlike images in replies, and the warning for models without vision.
  - `README.md`: in what the app does, that images can be pasted or dropped into a message for a model that can see them.
  - Done when the docs say what the steps found, including any limit step 2 changed.

## Checks for the user

After step 5:

- [ ] With a real vision model, such as one in llama.cpp with its `mmproj`: paste a screenshot and ask about it. Does the model see it, and does a later message in the same chat still have it?
- [ ] Are 96 px thumbnails a good size, in the box and in the messages?
- [ ] Do full-size screenshots cost too much of your models' context? If so, scaling them down is the next change.

## Open risks

- **Context.** Images are sent full size, and how many tokens that costs depends on the model. An image takes many more tokens than the 1000 characters the estimate counts, so the count in the box can be low, and a chat can fill up sooner than it shows. The server's real count corrects it after each reply.
- **Summaries with images.** The summary request sends them too. A model without vision fails the summary as well, and the retry without images only removes those of the last message.
- **Servers that say nothing about vision** get no warning. Their error, and the retry without images, are all the user has.
- **The vision field in `/props`** may be named differently in some llama.cpp builds, or move. A wrong read only loses the warning.
