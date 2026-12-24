namespace PGDT.Text;

/// <summary>A file is not valid in the encoding it claims, or that it has by default (UTF-8).</summary>
public sealed class InvalidSourceEncodingException : Exception
{
    internal InvalidSourceEncodingException(string encodingName, long byteOffset, Exception innerException)
        : base($"The source is not valid {encodingName}.", innerException)
    {
        EncodingName = encodingName;
        ByteOffset = byteOffset;
    }

    /// <summary>The encoding that was tried, for example <c>utf-8</c>.</summary>
    public string EncodingName { get; }

    /// <summary>
    /// Where the first invalid sequence is in the file: its start in UTF-8, its start or its end in UTF-16.
    /// </summary>
    public long ByteOffset { get; }
}
