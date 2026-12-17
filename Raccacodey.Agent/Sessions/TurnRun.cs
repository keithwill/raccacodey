using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Sessions;

/// <summary>What a run of a chat and the subagents in it share.</summary>
/// <param name="Turn">The turn of the chat.</param>
internal sealed record TurnRun(ChatTurn Turn, string WorkingFolder, Shell Shell, IChatCompletionClient Client);
