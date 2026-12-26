using System.Text;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.Tools;

namespace OpenCode.Agents.AI.Runs;

/// <summary>Gives the caller the calls that it has to carry out, once and at the end, and hides how the package got them.</summary>
internal sealed class RunCalls(AgentTools tools)
{
    private readonly HashSet<string> _hidden = [with(StringComparer.Ordinal)];
    /// <summary>The text of the last message.</summary>
    private readonly StringBuilder _text = new();
    private string? _messageId;

    /// <summary>The calls of the run's own functions are the package's way to get something, and no tools of the application.</summary>
    public AgentResponseUpdate WithoutOwnCalls(AgentResponseUpdate update)
    {
        for (var index = 0; index < update.Contents.Count; index++)
        {
            var content = update.Contents[index];
            if (content is TextContent text)
            {
                if (_messageId != update.MessageId) { _text.Clear(); }
                _messageId = update.MessageId;
                _text.Append(text.Text);
            }

            var callId = content switch
            {
                FunctionCallContent call when tools.IsRunFunction(call.Name) && _hidden.Add(call.CallId) => call.CallId,
                FunctionResultContent result when _hidden.Contains(result.CallId) => result.CallId,
                _ => null,
            };
            if (callId is not null) { update.Contents[index] = new AIContent { RawRepresentation = content.RawRepresentation }; }
        }

        return update;
    }

    /// <summary>The calls, after the reason for a handover as text, unless the model has just written the same.</summary>
    public IReadOnlyList<AIContent> Take()
    {
        var calls = tools.CallsForCaller.ToArray();
        var written = _text.ToString().TrimEnd();
        var reasons = calls.Select(CallerFunction.HandoverReason).OfType<string>().Where(reason => !written.EndsWith(reason, StringComparison.Ordinal)).ToArray();
        if (reasons.Length == 0) { return calls; }
        return [new TextContent((written.Length == 0 ? "" : "\n\n") + string.Join('\n', reasons)), .. calls];
    }
}
