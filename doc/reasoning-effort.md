# Reasoning effort

Part of the [design](design.md). The README's [Reasoning effort](../README.md#reasoning-effort) says what the user sees.

A level is sent as `reasoning_effort` with each request, or the field is left out. There are two layers: the model's default, which is saved with the server, and a chat's own level, which wins over it. "Default" in a chat is the one from the settings, and "Default" in the settings sends nothing and leaves it to the server.

## The reasons

- **The levels come from the server when it reports them.** There is no table of model names in the app: it would always be behind, and local models are renamed freely.
- **When the server doesn't say, the common levels are offered**: Off, Minimal, Low, Medium, High, Extra high and Max. They come from a [survey](#survey-of-levels). Off is always among them, although a model that always reasons can refuse it.
- **A chat's level belongs to the server's URL and the model it was chosen for.** With another model the chat is at Default, and it has its level again when that model comes back. So a level chosen for one model isn't sent to another, without having to ask the server before a request.
- **Only the current model's default is kept**, not one for every model that was ever used. Selecting another model in the form sets it to Default.
- **A level counts for a whole run**, like the server and the shell. A change while a chat works counts from the next message, Continue, Try again or summary. A message that [interrupts a subagent](subagent.md#interrupting) belongs to the run, so it still gets the old level.
- **Subagents and [summaries](long-chats.md) use the level of their run.** Some templates write the level near the start of the prompt, so another level for a summary would make a local server read the whole chat again.
- **A refused level isn't corrected silently.** The turn fails with the server's error, and the user can choose another level and press Try again.
- **A chat at Default always follows the settings.** If they have a level, the chat can't go back to the server's own default, only to a level by name.

There are no token budgets for reasoning, no separate level for subagents, and no way to type a level that isn't in the list.

## What servers report

OpenAI's API has nothing for this, so the app looks for what some servers add. This was read in their source, documentation or live answers on 2026-12-20:

| Server | Where | What |
|---|---|---|
| llama.cpp | `GET /props`: `chat_template_caps.reasoning_effort_levels` | The levels that the template renders differently, lowest first. Since 2026-10-27. `supports_reasoning_effort` beside it says whether the template uses a level at all |
| OpenRouter | `GET models`: `reasoning.supported_efforts` and `default_effort` | Highest first. `null` means all, and a missing one means none can be chosen. `supported_parameters` has `reasoning_effort` for each model with a list |
| Ollama | `POST /api/show` with `{"model": …}`: `thinking.values` and `default` | Names, or `true` and `false` for a model that is only on or off. No `thinking` means unknown |
| LM Studio | `GET /api/v1/models`: `capabilities.reasoning.allowed_options` and `default` | `off`, `on`, `low`, `medium`, `high`. No `reasoning` means none can be chosen |
| vLLM, OpenAI, older llama.cpp | | Nothing |

- **`reasoning_effort` at the top level works on all of them**, with `none` for off. OpenRouter documents only `reasoning.effort`, but lists the other among its parameters. LM Studio has it since 0.4.8.
- **llama.cpp always accepts `none`, but whether it does anything depends on the model.** It sets `enable_thinking` to false, as `--reasoning off` does, and leaves the level out if the template doesn't list `none`. A template that reads `enable_thinking` then turns reasoning off, although `none` isn't among its levels, so Off is always offered there. One that doesn't read it uses its default level. Muse Glimmer 1.5 does that, and its default is its highest level, so there Off reasons as much as Default, and Low is the least it can do. llama.cpp [doesn't count this as a bug](https://github.com/ggml-org/llama.cpp/issues/35211), as the model can't turn reasoning off.
- **llama.cpp's list leaves out some levels.** It leaves out the lower names of levels that render the same, so a list can have `max` and not `high`.
- **For a model that is only on or off, `medium` turns it on.** Ollama's code turns any known level into `true`, and refuses or misreads the word `on`. Other clients report that LM Studio answers `on` and `off` with 400, and send `medium` and `none`.

### Reading an answer

`ReasoningLevels` in `Raccacodey.Agent/Llm` is what a server says about a model: the levels to send, the model's own default, and whether it is only on or off. A null one means that the server doesn't say, and one without levels that there is nothing to choose.

- `off` and `false` become `none`. `on` and `true` make the model a switch, whose levels are `none` and `medium`, shown as Off and On. If there are named levels too, `on` is left out. A model that is always on has nothing to choose.
- Known levels are sorted from lowest to highest. Names that aren't known come after them, in the server's order, and are shown as they are.
- **llama.cpp**: if `supports_reasoning_effort` is false, Off is the only level. If it isn't and the list is empty, its test of the template failed, which counts as unknown.
- **OpenRouter**: `null` gives the common levels, without Off if `mandatory` is true. With `default_enabled: false`, the default is Off, whatever `default_effort` says. A model whose `supported_parameters` lacks `reasoning_effort` has no levels. The routers, such as `openrouter/auto`, take a level but have no `reasoning`, since the levels depend on the model they pick, so they count as unknown.
- A model name that the server doesn't list is unknown.

### Asking

`ServerProbe.GetReasoningLevelsAsync` tries `/props`, `models`, `/api/show` and `/api/v1/models` in that order, and stops at the first that says something. Without a model name, it only asks the first two, and `models` counts if it lists just one.

- **`/props` is asked with `?model=…&autoload=false`**, because llama.cpp's router mode needs the model, and would load it without `autoload=false`. Opening a menu must not load a model.
- **Every opening of the menu asks again**, unlike for [images](design.md#images-the-user-sends), because a local server can be restarted with another model at the same address. `ChatManager` keeps the last answer for each server and model, also that it didn't say, and the menu shows that meanwhile. A server that can't be reached counts as one that doesn't say.
- **No request to the model waits for this**, and neither does the server form. The answer can be slow, see [Risks and limits](#risks-and-limits).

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

## The button in the composer

`EffortMenu` is left of the YOLO button. `EffortChoices` in the engine works out what it shows.

- **The icon** is the light bulb of the reasoning card. It has the primary color when the chat has a level of its own.
- **The tooltip** says the level, and is also the button's name for a screen reader: "Reasoning effort: High, for this chat", "Reasoning effort: Default (High)" or "Reasoning effort: Default". While the chat works, it adds "A change counts from your next message."
- **Default is first**, with the level it comes to, if that is known: the one from the settings, or else the one that the server reports as the model's own.
- **The levels follow**, lowest first, with a check mark at the chosen one. If the server has answered and the chosen one isn't in the list, it is at the end with "not listed by the server".
- **A line at the end** says "Asking the server…" before the first answer, when only Default and the chosen level are there. Later it says that the server doesn't say which levels the model has, or that the model has none to choose.

## The server form

"Reasoning effort" below the model has the same choices, worked out by `ServerEntry`. It has the common levels until the server has answered, so that nothing waits, and no line about a server that doesn't say. The levels are asked for with the [context size](long-chats.md#the-context-size), after Connect and when another model is chosen. A late answer for another model is ignored.

- **Another model, or connecting to another URL, sets it to Default.** Going back to the saved URL and model brings the saved level back, so that typing in the model field doesn't lose it. An unsaved level is lost.
- A level chosen before the first connection stays, and so does one for a blank model when Connect fills in the server's only model.

## What is saved

- **`settings.json`**: `reasoningEffort` in `server`. It is a string and not an enum, so that a level the app doesn't know can't make the [whole file](design.md#storage) invalid. Null or blank is Default.
- **`session.json`**: `reasoningEffort`, with the `level` and the `url` and `model` it was chosen for. Null is Default. Choosing Default while another model is selected leaves the level that was chosen for the first one.

## Risks and limits

- **A server can ignore the level without saying so.** llama.cpp does for Off with [some models](#what-servers-report), also when it reports levels, and the menu doesn't show that. llama.cpp before 2026-08-14 seems to, going by its history and a bug report. The app can't tell, so the menu says it when the server doesn't report levels, and the README does too.
- **Changing the level in a long chat can be slow once**, because a template that writes it at the start of the prompt makes the server read everything again.
- **The answer can be slow when a server is off or hangs**, because up to four requests wait in turn, each for at most 10 seconds. It took about 16 s with a server at `localhost` that was off, and takes 40 s with one that accepts and never answers. Default can be chosen meanwhile.
- **The servers' fields are young.** If one is renamed, the menu falls back to the common levels, and nothing else breaks.
- **LM Studio's handling of `medium` as On** is known only from other projects. If it turns out to be wrong, its models that are only on or off should be left out, and those with named levels kept.
- **A blank model name** can't tell two models at the same address apart, so a chat's level stays when the server is restarted with another model.
