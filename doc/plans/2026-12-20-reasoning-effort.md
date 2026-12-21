# Reasoning effort

At the end of this plan, the user can choose how much a model reasons: a default for the model in the server settings, and another level for a single chat from a button beside YOLO in the composer. The level goes to the server as `reasoning_effort` with each request.

Anything the steps learn that later steps need goes in `2026-12-20-reasoning-effort-notes.md` beside this file.

## Decisions

Made by the user on 2026-12-20:

- **There are two layers.** The model's default is saved with the server settings. It is "Default" when a model is selected, which sends nothing and leaves it to the server. Each chat has its own choice, which is "Default" (the one from the settings) or a level.
- **When the server doesn't report the levels, common ones are offered**, chosen from a survey of what is in use, including xhigh and max. Off is always one of them.

Chosen while planning, and easy to change:

- **The levels come from the server when it reports them.** There is no table of model names in the app: it would always be behind, and local models are renamed freely.
- **The common levels are Off, Minimal, Low, Medium, High, Extra high and Max.** See the [survey](#survey-of-levels).
- **A chat's level belongs to the server and model it was chosen for.** With another model the chat is at Default, and it has its level again when that model comes back. So a level chosen for one model is never sent to another, without having to ask the server before a request.
- **Selecting another model in the form sets its default to Default.** Only the current model's default is kept, not one for every model that was ever used.
- **A level counts for a whole run**, like the server and the shell. A change while a chat works counts from the next message, Continue or Try again.
- **Subagents and summaries use the level of their run.** Some templates write the level near the start of the prompt, so another level for a summary would make a local server read the whole chat again.
- **A refused level isn't corrected silently.** The turn fails with the server's error, and the user can choose another level and press Try again.

Not in this step: token budgets for reasoning, a separate level for subagents, a slash command or shortcut, and typing a level that isn't in the list.

## What is known

### Raccacodey

At 1918a9a:

- `OpenAIChatCompletionClient.BuildRequest` makes the request. Its JSON leaves out nulls and uses snake case, so a nullable `ReasoningEffort` in `ChatRequestDto` becomes `reasoning_effort`, or nothing.
- `ChatDependencies.CreateClient` gets a `ServerSettings`. `LiveChat` calls it in two places: for a turn, and in `RunSummaryAsync` for the button. Subagents and summaries within a turn use `TurnRun.Client`. If the level is in `ServerSettings`, no signature has to change, and `TestChats.ServersUsed` already shows which level a run used.
- **`ServerSettings` is compared in places where the level must not count**: `IsSameServer`, and the key in `ChatManager.GetVisionAsync`. Both only take out `ContextSize` now.
- `ServerEntry` decides everything in the server form. `Entered` and `MarkSaved` have to carry the level, and `ShowsSaved` compares whole records. `Connected` is what the server is asked about, so it stays without a level.
- `ServerProbe.TryReadAsync` only does GET, and only returns structs.
- `SavedSession` has optional fields that were added without a new `SchemaVersion`. A chat isn't on disk before its first message, so `Rename` only saves if `HasStarted`.
- `SettingsStore` sets the whole file aside if a value has the wrong type, so the level is a string and not an enum.
- `YoloToggle` has the size and padding of the buttons. Tooltips and menus in the composer have to open upward.

### What servers report

Read in their source, documentation or live answers on 2026-12-20:

| Server | Where | What |
|---|---|---|
| llama.cpp | `GET /props`: `chat_template_caps.reasoning_effort_levels` | The levels that the template renders differently, lowest first. Since 2026-10-27. `supports_reasoning_effort` beside it says whether the template uses a level at all |
| OpenRouter | `GET models`: `reasoning.supported_efforts` and `default_effort` | Highest first. `null` means all, and a missing one means none can be chosen. `supported_parameters` has `reasoning_effort` for each of the 267 models with a list |
| Ollama | `POST /api/show` with `{"model": …}`: `thinking.values` and `default` | Names, or `true` and `false` for a model that is only on or off. No `thinking` means unknown |
| LM Studio | `GET /api/v1/models`: `capabilities.reasoning.allowed_options` and `default` | `off`, `on`, `low`, `medium`, `high`. No `reasoning` means none can be chosen |
| vLLM, OpenAI, older llama.cpp | | Nothing |

- **`reasoning_effort` at the top level works on all of them**, with `none` for off. OpenRouter documents only `reasoning.effort`, but lists the other among its parameters. LM Studio has it since 0.4.8.
- **llama.cpp turns reasoning off for `none` even if it isn't among the levels.** It leaves out the lower names of levels that render the same, so a list can have `max` and not `high`.
- **llama.cpp before 2026-08-14 seems to ignore the field**, going by its history and a bug report. The choice then does nothing, without an error.
- **In llama.cpp's router mode**, `/props` needs `?model=`, and loads that model unless `autoload=false` is there too. Opening a menu must not load a model.
- **For a model that is only on or off, `medium` turns it on.** Ollama's code turns any known level into `true`, and refuses or misreads the word `on`. Other clients report that LM Studio answers `on` and `off` with 400, and send `medium` and `none`.

### Survey of levels

OpenRouter's list on 2026-12-20 has 267 models with levels:

| Level | Models | |
|---|---|---|
| `high` | 260 | 97% |
| `low` | 239 | 90% |
| `medium` | 194 | 73% |
| `xhigh` | 147 | 55% |
| `max` | 146 | 55% |
| `none` | 131 | 49% |
| `minimal` | 48 | 18% |

There are no others. The same seven are what llama.cpp tries on a template, and what vLLM's API documents. `minimal` is the rarest, but is kept because all of them know it. 136 of the 267 models always reason, and none of those lists `none`, so Off can fail on a server that doesn't report levels.

## Design

### Levels

`ReasoningLevels` in `Raccacodey.Agent/Llm` is what a server says about a model:

- `Levels`: the values to send, lowest first. Empty when the model has none to choose.
- `Default`: the level the model uses when nothing is sent, or null if the server doesn't say.
- `IsSwitch`: the model is only on or off. Its levels are `none` and `medium`, shown as Off and On.

A null `ReasoningLevels` means that the server doesn't say. `ReasoningLevels.Common` has the seven.

The rules for reading an answer:

- `off` and `false` become `none`. `on` and `true` become a switch, unless there are named levels too, in which case they are left out.
- Known levels are sorted in the order of `Common`. Names that aren't known come after them, in the server's order, and are shown as they are.
- llama.cpp always gets `none` first. If `supports_reasoning_effort` is false, `none` is the only level. If it is true and the list is empty, its test of the template failed, which counts as unknown.
- OpenRouter's `null` gives the common levels without `none` if `mandatory` is true. A model whose `supported_parameters` lacks `reasoning_effort` has no levels.

Names on screen: Off, Minimal, Low, Medium, High, Extra high, Max.

### Asking the server

`ServerProbe.GetReasoningLevelsAsync(server)` tries these in order and stops at the first that says something. Like the others, it never throws unless cancelled, and each request has the usual limit of 10 seconds:

1. `GET /props`, with `?model=…&autoload=false` if there is a model
2. `GET models`, for OpenRouter's fields
3. `POST /api/show`, if there is a model
4. `GET /api/v1/models`, if there is a model

`ChatManager` keeps the last answer for each server and model, as for images. Unlike there, each opening of the menu asks again, because a local server can be restarted with another model at the same address. The kept answer shows meanwhile. The first time, the menu says "Asking the server…" with Default already there to choose. No request to the model ever waits for this.

### What is saved

- **`settings.json`**: `server.reasoningEffort`, a string. Null means Default, and blank counts as null.
- **`session.json`**: `reasoningEffort`, with `level`, `url` and `model`. Null means Default.

`LiveChat` works out the level at the start of a run: the chat's, if its URL and model are those of the server, or else the server's, or else none. It passes `server with { ReasoningEffort = level }` to `CreateClient`.

### The button in the composer

`EffortMenu.razor`, left of `YoloToggle`, is an icon button with a `MudMenu` that opens upward. It is a single list of choices, so Tab closing the menu does no harm here.

- **Icon**: `Icons.Material.Filled.Lightbulb`, which the reasoning card already uses. It has the primary color when the chat has a level of its own, and the default color otherwise.
- **Tooltip**: "Reasoning effort: High, for this chat", "Reasoning effort: Default (High)", or "Reasoning effort: Default". The button's `aria-label` says the same. While the chat works, it adds "A change counts from your next message."
- **Default** is first, with what it comes to: "Default (High)" from the settings, or else "Default (Medium)" if the server reports its own.
- **The levels** follow, lowest first, with a check mark at the chosen one. If the chosen level isn't in the list, it is shown at the end with "not listed by the server".
- **Without a report**, a line at the end says "The server doesn't say which levels this model has. It may refuse or ignore some."
- **With no levels**, there is only Default, and the line "This model has no levels to choose."

A chat at Default always follows the settings. If the settings say High, a chat can't go back to the server's own default, only to a level by name.

### The server form

A `MudSelect` "Reasoning effort" below the model, with Default first and the same levels and names. The help says "Used by chats that don't have a level of their own." Without a connection it has the common levels.

- Selecting another model, or connecting to another URL, sets it to Default. Going back to the saved URL and model brings the saved level back, so that typing in the model field doesn't lose it.
- The levels are asked for with the context size, after Connect and when another model is selected. A late answer for another model is ignored.

## Implementation

Each step is one commit, with the unit tests passing and no warnings.

- [ ] **1. Send a level.** Add `ReasoningEffort` to `ServerSettings`, and take it out in `IsSameServer` and in the key of `ChatManager.GetVisionAsync`, best through one method that both use. Give it to `OpenAIChatCompletionClient` through `ServerClientFactory`, and add `reasoning_effort` to the request. Tests: the field is in the body, and absent for null and blank. Another level is the same server for the context size and images. Old `settings.json` files still load.
- [ ] **2. Know the levels.** Add `ReasoningLevels` with the names, the common levels and the rules for reading, and `ServerProbe.GetReasoningLevelsAsync`. `TryReadAsync` needs a form for POST and for classes. Tests: a real answer of each server, on and off only, `null` and missing lists, unknown names, nonsense JSON, the order of the requests, and `autoload=false` with an escaped model name.
- [ ] **3. A level for each chat.** Add the choice to `SavedSession` and `LiveChat`, with a method to set it that saves as `Rename` does. Use the level at both calls of `CreateClient`. Add `GetReasoningLevels` to `ChatDependencies` and `TestChats`, and the kept answers to `ChatManager`. Tests: the chat's level wins over the settings. Another model puts it at Default and the old one brings it back. It survives a reload. A change during a run counts from the next one, and Try again uses it. A subagent and both kinds of summary use the run's level.
- [ ] **4. The fake server.** Add `--efforts <list>` for `/props`, which refuses other levels with 400, and print the level of each request in the log line. Without the option it reports nothing. Update the comment at its top.
- [ ] **5. The button.** Add `EffortMenu` to the composer. What it shows (the rows, the tooltip and the note) is worked out in a class in the engine with unit tests, as `ServerEntry` does for the form. Check in the running app: opening upward in a small window, the keyboard, a change while a chat works, a refused level followed by Try again, and a server that is off.
- [ ] **6. The server form.** Add the level to `ServerEntry` and the select to `ServerForm`. Tests: what resets it, what brings it back, late answers, and `ShowsSaved`. Check in the running app that a chat at Default follows a change at once.
- [ ] **7. Documents.** README: the button, the setting, and that some servers ignore a level. `doc/`: a new `reasoning-effort.md`, linked from the table in `design.md`, with the table of servers, the survey and the reasons, and the new fields under Storage. Then delete this plan and its notes.

Before the next release, run the integration tests as usual. This plan needs no new ones.

## Checks for the user

The fake server can't show that a real model reasons less. With each server you have:

- [ ] A current llama.cpp with a model that has levels, such as gpt-oss: the menu matches `/props`, and Low gives clearly less reasoning than High.
- [ ] A model that is only on or off, such as Qwen3: Off gives no reasoning card.
- [ ] Ollama or LM Studio: the menu has the model's levels, and On and Off work.

## Open risks

- **A server can ignore the level without saying so**, as older llama.cpp builds seem to. The app can't tell, so the note in the menu and the README say it.
- **Changing the level in a long chat can be slow once**, because a template that writes it at the start of the prompt makes the server read everything again.
- **The fields are young.** llama.cpp's is two months old. If one is renamed, the menu falls back to the common levels, and nothing else breaks.
- **LM Studio's handling of `medium` as On** is known only from other projects. If the check fails, leave out its on/off models and keep the ones with named levels.
- **A blank model name** can't tell two models at the same address apart, so a chat's level stays when the server is restarted with another model.
