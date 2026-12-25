# Typed answers

Date: 2026-12-25

`RunAsync<T>` returns the answer as an object of your type:

```csharp
var review = await agent.RunAsync<IReadOnlyList<Finding>>("Review the last commit. List the problems.", session);
foreach (var finding in review.Result) { Console.WriteLine($"{finding.File}:{finding.Line} {finding.Problem}"); }

// At the end of the file.
public sealed record Finding(string File, int Line, string Problem);
```

`review.Text` contains only the JSON of the answer. Any additional text from the model is in the messages, as
`TextReasoningContent`. With `RunStreamingAsync`, set `ResponseFormat` in `AgentRunOptions`; the answer is the last update.

## What can go wrong

- **A valid object can contain a wrong value.** The package validates the response against the schema of your type. It cannot
  know whether the content is right: in our tests, one model returned 90 minutes as `00:01:30`.
- **The model returns no valid answer.** It receives the validation errors and can correct itself, and after its turn it gets one
  reminder. Then the run throws an `InvalidOperationException` that contains the end of the model's text. You can continue the session.
- **The type cannot be validated.** The run throws before it sends anything, and names the unsupported part of the schema. Common
  .NET types work, including types that refer to themselves.
- **`Result` throws a `JsonException`.** Validation follows the schema that .NET generates, and that schema leaves out three rules:
  the range of an `int`, valid Base64 for a `byte[]`, and the names of a `[Flags]` enum. Attributes such as `[EmailAddress]` are not
  validated either, and `Result` does not check them.

## How it works

OpenCode has no response format. The run therefore offers the model a function for the answer and adds a request to your prompt to
call it. The function belongs to the package: your hooks and your permission callback do not see it, subagents cannot call it, and it
is removed after the run. When the session uses Code Mode, the model calls the function from a script, so you see a call to `execute`.
