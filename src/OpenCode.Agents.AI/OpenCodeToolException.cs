namespace OpenCode.Agents.AI;

/// <summary>Refuses a tool call in a hook. The model reads the message, so it must not contain a secret.</summary>
public sealed class OpenCodeToolException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="OpenCodeToolException"/> class.</summary>
    public OpenCodeToolException()
        : base("The application refused the call.")
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpenCodeToolException"/> class.</summary>
    /// <param name="message">What the model reads.</param>
    public OpenCodeToolException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OpenCodeToolException"/> class.</summary>
    /// <param name="message">What the model reads.</param>
    /// <param name="innerException">The reason, which the model does not read.</param>
    public OpenCodeToolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
