#:sdk Microsoft.NET.Sdk.Web
#:property PublishAot=false

// A stand-in for an OpenAI-compatible server, for checking the UI without a model. It isn't part of
// the solution, and only answers this computer.
//
//   dotnet run tools/fake-server.cs                          listens on http://localhost:8099
//   dotnet run tools/fake-server.cs -- 8100 --api-key secret another port, and an API key to ask for
//   dotnet run tools/fake-server.cs -- --context 16000       the context size that it reports, in place of 32768. It
//                                                            then refuses a longer prompt, as llama.cpp does
//   dotnet run tools/fake-server.cs -- --no-context-size     reports none, like many servers. With --context too, it
//                                                            still refuses a longer prompt
//   dotnet run tools/fake-server.cs -- --save-requests <dir> writes the messages of each request for a reply to
//                                                            that folder, as 0001.json and on, to compare them
//   dotnet run tools/fake-server.cs -- --no-vision           says in /props that the model can't take images, and
//                                                            refuses a request with images with status 400, as
//                                                            llama.cpp does without an mmproj. Without it, /props
//                                                            says the model can
//   dotnet run tools/fake-server.cs -- --efforts low,high    the reasoning efforts that /props reports, lowest
//                                                            first. It then refuses any other with status 400,
//                                                            apart from none, which llama.cpp takes with any
//                                                            model. With only none, /props says that the
//                                                            template uses no level. Without the option, it says
//                                                            nothing about them, and any is taken
//
// The log has the reasoning effort of each request for a reply, or "not sent".
//
// A request for a summary of the chat gets a few lines, a word at a time for about 5 seconds. They have the number of
// tool calls since the message that the model is working on, which "loop" goes on counting from. In the request,
// these words count in any user message:
//
//   summary tool   a call of list_directory in place of the summary, if the request has tools. The app then asks
//                  for the short form, without tools
//   summary error  half a sentence, then an error, as for "error"
//
// Otherwise, the first of these words found in the last user message decides the reply. After a summary, only the
// message after "[The message you are working on, word for word:]" counts, if there is one, or else the message
// that follows the summary and the facts:
//
//   delegate   a call of run_subagent, with everything after the word as the prompt, so that "delegate command"
//              makes the subagent run a command. Then an answer that quotes its result
//   cancel     a call of stop_subagent, then an answer that quotes the result. Also looked for in the result
//              of run_subagent that has an interrupting message, where no other word counts
//   images     says how many images the last user message has, and their types, such as
//              "2 images: image/png, image/jpeg"
//   markdown   long Markdown, about 18,000 characters in 6 seconds
//   reason     reasoning for 3 seconds, then an answer
//   loop       105 calls of list_directory without delays, one per reply, then an answer. Reaches the
//              default limit of round trips, and gets to the end after Continue
//   twice      two calls of write_file, one per reply, for two files in the folder of "outside", then an
//              answer
//   unknown    a call of a tool that doesn't exist, then an answer that quotes the error
//   invalid    a call with arguments that aren't valid JSON, then an answer that quotes the error
//   tool       a call of list_directory with ".", then an answer that quotes its result
//   write      a call of write_file that writes notes.txt, with new content each time
//   edit       a call of edit_file that changes a line of that notes.txt, as often as you like
//   delete     a call of delete_file that deletes notes.txt
//   outside    a call of write_file for raccacodey-fake/notes.txt in the temporary folder, which is
//              outside the chat's folders. Each of these four ends with an answer that quotes the result
//   error      half a sentence, then an error. The same every time, so trying again fails too
//   slow       a word every half second, for 20 seconds
//   compound   a call of run_command with several parts, and a suggested prefix for only one of them
//   redirect   a command that writes command.txt in the working folder
//   fail       a command that ends with the exit code 3, and a broad prefix
//   output     a command with more than 12,000 characters of output
//   wait       a command that writes a line every second, for 15 seconds
//   crash      a call of start_process for a process that ends with the exit code 3 after 10 seconds
//   window     one that opens a window, with winver. Only on Windows, elsewhere it is like (none)
//   processes  a call of get_process_output without a name
//   log        a call of get_process_output for the process of "server"
//   halt       a call of stop_process for it
//   server     a call of start_process for a process that writes a line every second without end, after an
//              unfinished line on the error stream
//   command    a command with a pipe to a built-in filter, and a prefix that fits. Each of these twelve
//              fits the shell that the app says it uses, and ends with an answer that quotes the result
//   (none)     a short plain reply that quotes the message. Also for "summary tool" and "summary error"
//
// A subagent gets the same replies, apart from "delegate". In place of the answer after a tool, it calls
// subagent_result with that text, and after the reminder too.
//
// Words in the notes that the app puts before a message don't count, nor do those in the result of a subagent.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

// As the app writes them.
const string SummaryRequest = "Stop here, and don't use any tools. Don't answer or carry out anything from the messages above.";
const string SummaryHeading = "[Summary of this chat so far.";
const string TurnMessageHeading = "[The message you are working on, word for word:]";
const string FactsHeading = "[Added by the app:\n";
const string SummaryEnd = "That is the end of the summary.";

var apiKey = GetOption("--api-key");
var refusesLongPrompts = int.TryParse(GetOption("--context"), out var tokens);
var contextSize = refusesLongPrompts ? tokens : 32768;
var reportsContextSize = !args.Contains("--no-context-size");
var port = args.Length > 0 && int.TryParse(args[0], out var number) ? number : 8099;
var saveRequestsTo = GetOption("--save-requests");
var hasVision = !args.Contains("--no-vision");
var efforts = GetOption("--efforts")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
var savedRequests = 0;
if (saveRequestsTo is not null) Directory.CreateDirectory(saveRequestsTo);

// The arguments aren't passed on, so that nothing can change the address it listens on.
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.ListenLocalhost(port);
    // Images go in the request, and the app takes up to 40 MB each.
    kestrel.Limits.MaxRequestBodySize = null;
});
var app = builder.Build();

app.Use(async (context, next) =>
{
    var allowed = apiKey is null || context.Request.Headers.Authorization == $"Bearer {apiKey}";
    if (allowed)
    {
        await next(context);
    }
    else
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = new { message = "Invalid API key." } });
    }
    Log($"{context.Request.Method} {context.Request.Path} {context.Response.StatusCode}");
});

app.MapGet("/v1/models", () => new
{
    @object = "list",
    data = new[] { "fake-small", "fake-large", "fake-coder" }.Select(id => new { id, @object = "model" }),
});

// As llama.cpp has it. This is where the app finds the context size, whether the model takes images, and its reasoning
// efforts.
app.MapGet("/props", () =>
{
    if (!reportsContextSize && efforts is null) return Results.NotFound();

    var props = new Dictionary<string, object>
    {
        ["modalities"] = new { vision = hasVision, video = false, audio = false },
    };
    if (reportsContextSize) props["default_generation_settings"] = new { n_ctx = contextSize };
    if (efforts is not null)
    {
        props["chat_template_caps"] = new
        {
            supports_reasoning_effort = efforts.Any(level => level != "none"),
            reasoning_effort_levels = efforts,
        };
    }
    return Results.Json(props);
});

app.MapPost("/v1/chat/completions", async (HttpContext context) =>
{
    var request = await JsonNode.ParseAsync(context.Request.Body);
    var messages = request!["messages"]!.AsArray();
    if (saveRequestsTo is not null)
    {
        var file = Path.Combine(saveRequestsTo, $"{Interlocked.Increment(ref savedRequests):D4}.json");
        await File.WriteAllTextAsync(file, messages.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    var last = messages[^1]!;
    var lastUserText = messages.Where(m => (string?)m!["role"] == "user").Select(TextOf).LastOrDefault() ?? "";
    var userText = AfterSummary(lastUserText);

    var hasImages = messages.Any(m => m!["content"] is JsonArray parts && parts.Any(part => (string?)part!["type"] == "image_url"));
    if (hasImages && !hasVision)
    {
        Log("Refused: the request has images, and the model can't take them.");
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                code = 400,
                message = "image input is not supported - hint: if this is unexpected, you may need to provide the mmproj",
                type = "invalid_request_error",
            },
        });
        return;
    }

    var effort = request["reasoning_effort"]?.ToString();
    if (efforts is not null && effort is not null and not "none" && !efforts.Contains(effort))
    {
        var known = string.Join(", ", efforts);
        Log($"Refused: the reasoning effort {effort} isn't one of: {known}.");
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                code = 400,
                message = $"reasoning_effort '{effort}' is not supported by this model, which has: {known}",
                type = "invalid_request_error",
            },
        });
        return;
    }

    var promptTokens = request.ToJsonString().Length / 4;
    if (refusesLongPrompts && promptTokens > contextSize)
    {
        Log($"Refused: the prompt has {promptTokens:N0} tokens, and the context {contextSize:N0}.");
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                code = 400,
                message = "the request exceeds the available context size, try increasing it",
                type = "exceed_context_size_error",
                n_prompt_tokens = promptTokens,
                n_ctx = contextSize,
            },
        });
        return;
    }

    context.Response.ContentType = "text/event-stream";
    var reply = new Reply(context, promptTokens);
    var hasTools = request["tools"]?.AsArray().Count > 0;

    var isSubagent = request["tools"]?.AsArray().Any(tool => (string?)tool!["function"]!["name"] == "subagent_result") ?? false;
    var isReminder = isSubagent && userText.StartsWith("You ended without calling subagent_result", StringComparison.Ordinal);
    // What the main model gets after a pause, once the subagent has ended.
    var isSubagentEnd = userText.StartsWith("[Note: The subagent has finished. Its result follows.]\n", StringComparison.Ordinal);

    // A note about an added folder says "write", and a folder can have any name. A note can have several lines, if it
    // is the result of a subagent, but there is always an empty line after the last one.
    var typedText = isSubagentEnd || isReminder ? ""
        : userText.StartsWith("[Note: ", StringComparison.Ordinal) ? userText[(userText.LastIndexOf("]\n\n", StringComparison.Ordinal) + 3)..]
        : userText;
    var delegateAt = isSubagent ? -1 : typedText.IndexOf("delegate", StringComparison.OrdinalIgnoreCase);

    // How many calls have been answered since the last user message, and before it if that is a summary in place of
    // the message that the model is working on.
    var toolResults = messages.Reverse().TakeWhile(m => (string?)m!["role"] != "user").Count(m => (string?)m!["role"] == "tool")
        + CallsInSummary(lastUserText);

    // The request is at the end of the last message, which can be the copy of a user message or of a tool result.
    var isSummaryRequest = TextOf(last).Contains(SummaryRequest, StringComparison.Ordinal);
    bool AnyUserMessageHas(string words) => messages.Any(m =>
        (string?)m!["role"] == "user" && TextOf(m).Contains(words, StringComparison.OrdinalIgnoreCase));

    // The message of the user that interrupts a subagent comes in the result of run_subagent.
    var isTool = (string?)last["role"] == "tool";
    var interrupts = isTool && TextOf(last).StartsWith("The subagent is paused, because the user sent this message:", StringComparison.Ordinal);

    string name;
    Func<Task> send;
    if (isSummaryRequest && hasTools && AnyUserMessageHas("summary tool"))
        (name, send) = ("a tool call in place of a summary", () => CallToolAsync(reply));
    else if (isSummaryRequest && AnyUserMessageHas("summary error"))
        (name, send) = ("an error in place of a summary", () => FailAsync(reply));
    else if (isSummaryRequest)
        (name, send) = (hasTools ? "summary" : "summary in the short form", () => SummarizeAsync(reply, toolResults, hasTools));
    else if (interrupts && TextOf(last).Contains("cancel", StringComparison.OrdinalIgnoreCase))
        (name, send) = ("cancel", () => CallToolAsync(reply, tool: "stop_subagent", arguments: ["{}"]));
    else if (delegateAt >= 0 && !isTool)
        (name, send) = ("delegate", () => CallToolAsync(
            reply, tool: "run_subagent", arguments: InPieces(new { prompt = typedText[(delegateAt + "delegate".Length)..].Trim() })));
    else if (isSubagentEnd)
        (name, send) = ("answer after a subagent", () => AnswerAsync(reply, "The subagent has ended. This message", userText));
    else if (Has("loop") && toolResults < 105)
        (name, send) = ($"loop {toolResults + 1}", () => CallToolAsync(reply, text: null, delay: 0));
    else if (Has("twice") && toolResults < 2)
        (name, send) = ($"twice {toolResults + 1}", () => CallToolAsync(
            reply, tool: "write_file", arguments: WriteArguments(OutsidePath($"twice-{toolResults + 1}.txt"))));
    else if (isSubagent && (isTool || isReminder))
        (name, send) = ("subagent_result", () => CallToolAsync(
            reply, tool: "subagent_result", arguments: InPieces(new { result = isTool
                ? $"The tool gave me this:\n{FirstLines(TextOf(last), 5)}"
                : $"I wrote this before:\n{FirstLines(TextOf(messages.Last(m => (string?)m!["role"] == "assistant")), 5)}" })));
    else if (isTool)
        (name, send) = ("answer after a tool", () => AnswerAsync(reply, "The tool has answered. Its result", TextOf(last)));
    // They are for the request for a summary.
    else if (Has("summary tool") || Has("summary error"))
        (name, send) = ("plain", () => PlainAsync(reply, messages.Count, userText));
    else if (Has("cancel"))
        (name, send) = ("cancel", () => CallToolAsync(reply, tool: "stop_subagent", arguments: ["{}"]));
    else if (Has("images"))
        (name, send) = ("images", () => ImagesAsync(reply, messages.Last(m => (string?)m!["role"] == "user")));
    else if (Has("markdown"))
        (name, send) = ("markdown", () => MarkdownAsync(reply));
    else if (Has("reason"))
        (name, send) = ("reason", () => ReasonAsync(reply));
    else if (Has("unknown"))
        (name, send) = ("unknown", () => CallToolAsync(reply, tool: "make_coffee", arguments: ["{\"cups\": ", "2}"]));
    else if (Has("invalid"))
        (name, send) = ("invalid", () => CallToolAsync(reply, arguments: ["{\"path\": ", "\"src"]));
    else if (Has("tool"))
        (name, send) = ("tool", () => CallToolAsync(reply));
    else if (Has("write"))
        (name, send) = ("write", () => CallToolAsync(reply, tool: "write_file", arguments: WriteArguments("notes.txt")));
    else if (Has("edit"))
        (name, send) = ("edit", () => CallToolAsync(reply, tool: "edit_file", arguments: EditArguments("notes.txt")));
    else if (Has("delete"))
        (name, send) = ("delete", () => CallToolAsync(reply, tool: "delete_file", arguments: InPieces(new { path = "notes.txt" })));
    else if (Has("outside"))
        (name, send) = ("outside", () => CallToolAsync(reply, tool: "write_file", arguments: WriteArguments(OutsidePath("notes.txt"))));
    else if (Has("error"))
        (name, send) = ("error", () => FailAsync(reply));
    else if (Has("slow"))
        (name, send) = ("slow", () => SlowAsync(reply));
    else if (Has("compound"))
        (name, send) = ("compound", () => RunCommandAsync("git --version; dotnet --version; hostname", "dotnet --version"));
    else if (Has("redirect"))
        (name, send) = ("redirect", () => RunCommandAsync("echo hello > command.txt", "echo"));
    else if (Has("fail"))
        (name, send) = ("fail", () => OperatingSystem.IsWindows() && UsesPowerShell()
            ? RunCommandAsync("cmd /c \"echo This fails on purpose& exit 3\"", "cmd /c")
            : RunCommandAsync("sh -c \"echo This fails on purpose; exit 3\"", "sh -c"));
    else if (Has("output"))
        (name, send) = ("output", () => UsesPowerShell()
            ? RunCommandAsync("1..3000 | ForEach-Object { \"Line $_\" }", "ForEach-Object")
            : RunCommandAsync("seq -f 'Line %g' 1 3000", "seq"));
    else if (Has("wait"))
        (name, send) = ("wait", () => UsesPowerShell()
            ? RunCommandAsync("1..15 | ForEach-Object { \"Line $_\"; Start-Sleep 1 }", "ForEach-Object")
            : RunCommandAsync("for i in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15; do echo \"Line $i\"; sleep 1; done", "echo"));
    else if (Has("crash"))
        (name, send) = ("crash", () => StartProcessAsync("crash", UsesPowerShell()
            ? "\"This fails in 10 seconds\"; Start-Sleep 10; exit 3"
            : "echo This fails in 10 seconds; sleep 10; exit 3"));
    else if (Has("window") && OperatingSystem.IsWindows())
        (name, send) = ("window", () => StartProcessAsync("window", "winver", "winver"));
    else if (Has("processes"))
        (name, send) = ("processes", () => CallToolAsync(reply, tool: "get_process_output", arguments: ["{}"]));
    else if (Has("log"))
        (name, send) = ("log", () => CallToolAsync(reply, tool: "get_process_output", arguments: InPieces(new { name = "server" })));
    else if (Has("halt"))
        (name, send) = ("halt", () => CallToolAsync(reply, tool: "stop_process", arguments: InPieces(new { name = "server" })));
    // After those, because a message can say "the log of the server".
    else if (Has("server"))
        (name, send) = ("server", () => StartProcessAsync("server", UsesPowerShell()
            ? "[Console]::Error.Write(\"Open the browser? (y/n) \"); for ($i = 1; ; $i++) { \"Request $i\"; Start-Sleep 1 }"
            : "printf 'Open the browser? (y/n) ' >&2; i=0; while true; do i=$((i+1)); echo \"Request $i\"; sleep 1; done"));
    // Last, because a message can say "a command that fails".
    else if (Has("command"))
        (name, send) = ("command", () => RunCommandAsync(
            $"dotnet --info 2>&1 | {(UsesPowerShell() ? "Select-String" : "grep")} Version", "dotnet --info"));
    else
        (name, send) = ("plain", () => PlainAsync(reply, messages.Count, userText));

    Log($"Reply: {name}. Model: {request["model"]}. Effort: {effort ?? "not sent"}. Messages: {messages.Count}.");
    try
    {
        await send();
    }
    catch (OperationCanceledException)
    {
        Log($"Reply: {name}. The client stopped it.");
    }

    // The words after "delegate" are for the subagent.
    bool Has(string word) => delegateAt < 0 && typedText.Contains(word, StringComparison.OrdinalIgnoreCase);

    Task RunCommandAsync(string command, params string[] prefixes) =>
        CallToolAsync(reply, tool: "run_command", arguments: InPieces(new { command, prefixes }));

    Task StartProcessAsync(string process, string command, params string[] prefixes) =>
        CallToolAsync(reply, tool: "start_process", arguments: InPieces(new { name = process, command, prefixes }));

    // The system prompt names the shell, and a note in a later message does if it has changed.
    bool UsesPowerShell() => messages.SelectMany(m => Regex.Matches(TextOf(m), "Commands (now )?run in:? .*"))
        .LastOrDefault()?.Value.Contains("PowerShell", StringComparison.Ordinal) ?? OperatingSystem.IsWindows();
});

await app.StartAsync();
Log($"Listening on http://localhost:{port}{(apiKey is null ? "" : ", with an API key")}. Ctrl+C stops it.");
await app.WaitForShutdownAsync();

string? GetOption(string name) =>
    Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;

static void Log(string text) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {text}");

// The content is a string, or a list of parts when there are images.
static string TextOf(JsonNode? message) => message!["content"] switch
{
    JsonArray parts => string.Concat(parts.Select(part => (string?)part!["text"])),
    var content => (string?)content ?? "",
};

// The part of a user message that the user wrote, if it begins with a summary: the message that the model is working
// on, or else the message that the app joined to the end. That follows the facts, or else the summary.
static string AfterSummary(string text)
{
    if (!text.StartsWith(SummaryHeading, StringComparison.Ordinal)) return text;

    var turnMessage = text.IndexOf(TurnMessageHeading, StringComparison.Ordinal);
    if (turnMessage >= 0) return text[(turnMessage + TurnMessageHeading.Length)..].TrimStart('\n');

    var facts = text.IndexOf(FactsHeading, StringComparison.Ordinal);
    var end = facts >= 0 ? text.IndexOf("]\n\n", facts, StringComparison.Ordinal) : -1;
    if (end >= 0) return text[(end + 3)..];
    if (facts >= 0) return "";

    end = text.IndexOf(SummaryEnd, StringComparison.Ordinal);
    return end >= 0 ? text[(end + SummaryEnd.Length)..].TrimStart('\n') : "";
}

// The tool calls that a summary counted, if it stands in for the message that the model is working on. Otherwise
// they were for an earlier message.
static int CallsInSummary(string text)
{
    var turnMessage = text.IndexOf(TurnMessageHeading, StringComparison.Ordinal);
    if (!text.StartsWith(SummaryHeading, StringComparison.Ordinal) || turnMessage < 0) return 0;
    var match = Regex.Match(text[..turnMessage], @"Tool calls so far: (\d+)\.");
    return match.Success ? int.Parse(match.Groups[1].Value) : 0;
}

static async Task SummarizeAsync(Reply reply, int toolCalls, bool hasTools)
{
    var text = new StringBuilder("The fake server wrote this summary, a word at a time, so that it can be watched.\n");
    text.Append($"Tool calls so far: {toolCalls}.\n");
    if (!hasTools) text.Append("It was asked for in the short form, without tools.\n");
    text.Append("A real model would write down what the user wants, what is done and what is left to do.\n");
    text.Append(SummaryEnd);
    await reply.TextAsync(text.ToString(), 150);
    await reply.EndAsync();
}

static async Task PlainAsync(Reply reply, int messageCount, string userText)
{
    await reply.TextAsync($"This is a plain reply. The request had {messageCount} messages, and the last one said: {userText}", 30);
    await reply.EndAsync();
}

static async Task ImagesAsync(Reply reply, JsonNode? message)
{
    // Each is a part with a data: URI, which begins with the type.
    var types = message!["content"] is JsonArray parts
        ? parts.Where(part => (string?)part!["type"] == "image_url")
            .Select(part => (string?)part!["image_url"]?["url"] ?? "")
            .Select(url => url.StartsWith("data:", StringComparison.Ordinal) && url.IndexOf(';') is > 5 and var end ? url[5..end] : "?")
            .ToList()
        : [];
    var text = types.Count switch
    {
        0 => "0 images.",
        1 => $"1 image: {types[0]}",
        var count => $"{count} images: {string.Join(", ", types)}",
    };
    await reply.TextAsync(text, 30);
    await reply.EndAsync();
}

static async Task MarkdownAsync(Reply reply)
{
    var text = new StringBuilder("""
        # A long reply

        It has **bold**, *italic*, ~~struck out~~ and `inline code`, a [web link](https://example.com/),
        a [link to a local file](file:///C:/Windows/win.ini), a [script link](javascript:alert(1)), and
        an image: ![a picture](https://example.com/picture.png).

        Raw HTML should show as text: <b>not bold</b> <script>alert(1)</script>

        > A quote,
        > on two lines.

        1. First
        2. Second
           - Nested
           - Nested too

        | Name | Size | Notes |
        |---|---:|---|
        | `Program.cs` | 120 | Where it starts |
        | `Game.cs` | 4,096 | Everything else |

        ---

        """);

    for (var section = 1; section <= 40; section++)
    {
        text.Append($$"""


            ## Section {{section}}

            This paragraph is here to fill the screen, so that scrolling can be checked while the reply is
            still arriving. Section {{section}} of 40 says the same as all the others.

            - A point with `code` in it
            - A point with **bold** text in it

            ```csharp
            // Section {{section}}. This line is long on purpose, so that it has to scroll sideways instead of making the whole window wider.
            public static int Square(int value)
            {
                return value * value;
            }
            ```
            """);
    }

    text.Append("\n\nThis is the end of the long reply.");
    await reply.TextAsync(text.ToString().ReplaceLineEndings("\n"), 10, chunkLength: 50);
    await reply.EndAsync();
}

static async Task ReasonAsync(Reply reply)
{
    await reply.TextAsync(
        "The user wants to see some reasoning. First I look at the question. Then I think about what a good "
        + "answer needs. It should be short, and it should come after this text. That is all, so now I can answer.",
        80, field: "reasoning_content");
    await reply.TextAsync("This is the answer. The reasoning came before it.", 30);
    await reply.EndAsync();
}

// The arguments arrive in pieces, as they do from a real server.
static async Task CallToolAsync(
    Reply reply, string? text = "I will use a tool.", string tool = "list_directory", string[]? arguments = null,
    int delay = 100)
{
    if (text is not null) await reply.TextAsync(text, 30);
    await reply.DeltaAsync(new
    {
        tool_calls = new[]
        {
            new { index = 0, id = $"call_{Guid.NewGuid():N}", type = "function", function = new { name = tool, arguments = "" } },
        },
    });
    foreach (var piece in arguments ?? ["{\"pa", "th\": ", "\".\"}"])
    {
        await Task.Delay(delay, reply.Stopped);
        await reply.DeltaAsync(new { tool_calls = new[] { new { index = 0, function = new { arguments = piece } } } });
    }
    await reply.EndAsync("tool_calls");
}

static string OutsidePath(string name) =>
    Path.Combine(Path.GetTempPath(), "raccacodey-fake", name).Replace('\\', '/');

static string[] WriteArguments(string path) => InPieces(new
{
    path,
    content = $"""
        # Notes

        Written: {DateTime.Now:HH:mm:ss.fff}
        Edited: never

        - A line that stays the same
        - Another one

        """.ReplaceLineEndings("\n"),
});

// The old text is still there afterwards, so that the same file can be edited again.
static string[] EditArguments(string path) =>
    InPieces(new { path, old_string = "Edited:", new_string = $"Edited: {DateTime.Now:HH:mm:ss.fff}," });

static string[] InPieces(object arguments) =>
    [.. JsonSerializer.Serialize(arguments).Chunk(40).Select(piece => new string(piece))];

static async Task AnswerAsync(Reply reply, string introduction, string text)
{
    await reply.TextAsync($"{introduction} starts with:\n\n```\n{FirstLines(text, 10)}\n```", 30);
    await reply.EndAsync();
}

static string FirstLines(string text, int count) =>
    string.Join('\n', text.ReplaceLineEndings("\n").Split('\n').Take(count));

static async Task FailAsync(Reply reply)
{
    await reply.TextAsync("This reply will stop in the middle of", 50);
    await reply.SendAsync(new { error = new { code = 500, message = "The fake server failed on purpose.", type = "server_error" } });
}

static async Task SlowAsync(Reply reply)
{
    for (var i = 1; i <= 40; i++)
        await reply.TextAsync(i < 40 ? $"word{i} " : "end.", 500);
    await reply.EndAsync();
}

/// <summary>Writes one reply as a stream of events.</summary>
internal sealed class Reply(HttpContext context, int promptTokens)
{
    private readonly string _id = $"chatcmpl-{Guid.NewGuid():N}";
    private int _pieces;

    /// <summary>Cancelled when the client closes the connection.</summary>
    public CancellationToken Stopped => context.RequestAborted;

    /// <summary>Sends text a word at a time, or in pieces of a fixed length.</summary>
    public async Task TextAsync(string text, int delay, string field = "content", int? chunkLength = null)
    {
        for (var start = 0; start < text.Length;)
        {
            var space = text.IndexOf(' ', start);
            var end = chunkLength is { } length ? Math.Min(start + length, text.Length)
                : space < 0 ? text.Length
                : space + 1;
            await DeltaAsync(new Dictionary<string, string> { [field] = text[start..end] });
            await Task.Delay(delay, Stopped);
            start = end;
        }
    }

    public Task DeltaAsync(object delta)
    {
        _pieces++;
        return SendChoiceAsync(delta, null);
    }

    /// <summary>Sends the finish reason, then the token counts, then the end of the stream.</summary>
    public async Task EndAsync(string finishReason = "stop")
    {
        await SendChoiceAsync(new { }, finishReason);
        await SendAsync(new
        {
            id = _id,
            choices = Array.Empty<object>(),
            usage = new { prompt_tokens = promptTokens, completion_tokens = _pieces, total_tokens = promptTokens + _pieces },
        });
        await WriteAsync("[DONE]");
    }

    public Task SendAsync(object data) => WriteAsync(JsonSerializer.Serialize(data));

    private Task SendChoiceAsync(object delta, string? finishReason) =>
        SendAsync(new { id = _id, choices = new[] { new { index = 0, delta, finish_reason = finishReason } } });

    private async Task WriteAsync(string data)
    {
        await context.Response.WriteAsync($"data: {data}\n\n", Stopped);
        await context.Response.Body.FlushAsync(Stopped);
    }
}
