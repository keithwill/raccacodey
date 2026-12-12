# Pasted images: notes

## Step 1

- `chat.json` is mapped by JSON converters in `ChatStore` (`SerializeChat`, `DeserializeChat`), not by separate saved records: `SavedChat` still holds `ChatMessage`s, and `SavedTurn` gained `Images` (`ChatImage`s) and `MissingImages`. Each image is written as `{ "mimeType", "file" }`. Unknown types get `.bin`.
- `MissingImages` is saved too (left out when 0), so "Image missing" survives the chat being saved again after a file went missing. A turn and its message share each image object after reading, as they do while sending.
- A message of only images made the chat's title blank, so `LiveChat.GetTitle` now falls back to "New chat" when the first line is empty.
- `SendAsync` can't be unit tested, because a `LiveChat` writes its folder; its tests are integration tests in `Sessions/ChatImagesTests.cs`. `Interrupt` wasn't touched, and the existing subagent tests (trigger 3) cover it.
- `AtomicFile.WriteAllBytes` is new. A file name in `chat.json` that isn't a plain name in the images folder is treated as missing.
