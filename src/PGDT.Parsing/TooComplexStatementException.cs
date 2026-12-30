namespace PGDT.Parsing;

/// <summary>
/// A tree that the parser could read is too deep to be written again. The limits of libpg_query for both are not the same,
/// and depend on the system.
/// </summary>
public sealed class TooComplexStatementException : ArgumentException
{
    /// <summary>Creates the exception.</summary>
    public TooComplexStatementException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What happened.</param>
    public TooComplexStatementException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="innerException">Its cause.</param>
    public TooComplexStatementException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
