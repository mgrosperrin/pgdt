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

    /// <summary>Where the first invalid sequence starts in the file.</summary>
    public long ByteOffset { get; }
}
