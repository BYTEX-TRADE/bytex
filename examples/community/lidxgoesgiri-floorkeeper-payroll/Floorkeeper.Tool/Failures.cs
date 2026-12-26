namespace Floorkeeper.Tool;

/// <summary>The command was asked for something it cannot do: exit code 1, with the message and no stack trace.</summary>
internal sealed class UsageException : Exception
{
    public UsageException(string message)
        : base(message)
    {
    }
}

/// <summary>The data or a result is not what it has to be: exit code 2.</summary>
internal sealed class CheckFailedException : Exception
{
    public CheckFailedException(string message)
        : base(message)
    {
    }
}
