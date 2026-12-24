using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace PGDT.TestKit;

/// <summary>
/// Compares text, byte for byte, with an accepted copy stored in the <c>Snapshots</c> folder next to the test file.
/// </summary>
/// <remarks>
/// When they differ, the test fails and the new text is written beside the accepted copy as <c>*.received.*</c>.
/// Set <see cref="AcceptEnvironmentVariable"/> to <c>1</c> to accept the new text instead, then review the change
/// in the Git diff.
/// </remarks>
public static class Snapshot
{
    /// <summary>Set to <c>1</c> to overwrite the accepted copies with what the tests produce.</summary>
    public const string AcceptEnvironmentVariable = "PGDT_ACCEPT_SNAPSHOTS";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Several cases of a theory can share a snapshot: a case that passes must not delete what a failed one left.
    private static readonly ConcurrentDictionary<string, bool> ReceivedInThisRun = new(StringComparer.Ordinal);

    /// <summary>Compares SQL with <c>Class.Method[.variant].verified.sql</c>.</summary>
    /// <param name="sql">The text produced by the test.</param>
    /// <param name="variant">Tells apart several snapshots of one test method.</param>
    /// <param name="sourceFile">Filled by the compiler.</param>
    public static void Sql(string sql, string? variant = null, [CallerFilePath] string sourceFile = "") =>
        Match(sql, "sql", variant, sourceFile);

    /// <summary>Compares JSON, without reformatting it, with <c>Class.Method[.variant].verified.json</c>.</summary>
    /// <inheritdoc cref="Sql" path="/param"/>
    public static void Json(string json, string? variant = null, [CallerFilePath] string sourceFile = "") =>
        Match(json, "json", variant, sourceFile);

    /// <summary>Compares plain text with <c>Class.Method[.variant].verified.txt</c>.</summary>
    /// <inheritdoc cref="Sql" path="/param"/>
    public static void Text(string text, string? variant = null, [CallerFilePath] string sourceFile = "") =>
        Match(text, "txt", variant, sourceFile);

    private static void Match(string content, string extension, string? variant, string sourceFile)
    {
        ArgumentNullException.ThrowIfNull(content);

        var test = TestContext.Current.TestMethod
            ?? throw new InvalidOperationException("A snapshot can only be compared inside a running test.");
        var name = $"{test.TestClass.TestClassSimpleName}.{test.MethodName}{(variant is null ? "" : "." + variant)}";
        var folder = Path.Combine(Path.GetDirectoryName(sourceFile)!, "Snapshots");
        var accept = Environment.GetEnvironmentVariable(AcceptEnvironmentVariable) == "1";

        if (Compare(content, folder, name, extension, accept) is { } failure)
        {
            Assert.Fail(failure);
        }
    }

    /// <summary>Returns why the content does not match, or <see langword="null"/> when it does.</summary>
    internal static string? Compare(string content, string folder, string name, string extension, bool accept)
    {
        var verifiedPath = Path.Combine(folder, $"{name}.verified.{extension}");
        var receivedPath = Path.Combine(folder, $"{name}.received.{extension}");
        var bytes = Utf8.GetBytes(content);

        if (File.Exists(verifiedPath) && File.ReadAllBytes(verifiedPath).AsSpan().SequenceEqual(bytes))
        {
            if (!ReceivedInThisRun.ContainsKey(receivedPath))
            {
                File.Delete(receivedPath);
            }

            return null;
        }

        Directory.CreateDirectory(folder);
        if (accept)
        {
            File.WriteAllBytes(verifiedPath, bytes);
            File.Delete(receivedPath);
            return null;
        }

        ReceivedInThisRun[receivedPath] = true;
        File.WriteAllBytes(receivedPath, bytes);
        var reason = File.Exists(verifiedPath)
            ? DescribeFirstDifference(File.ReadAllText(verifiedPath, Utf8), content)
            : "There is no accepted snapshot yet.";
        return $"""
            Snapshot mismatch: {reason}
            Accepted: {verifiedPath}
            Received: {receivedPath}
            Run the test again with {AcceptEnvironmentVariable}=1 to accept the received text.
            """;
    }

    private static string DescribeFirstDifference(string expected, string actual)
    {
        var expectedLines = expected.Split('\n');
        var actualLines = actual.Split('\n');
        var index = 0;
        while (index < expectedLines.Length && index < actualLines.Length
            && string.Equals(expectedLines[index], actualLines[index], StringComparison.Ordinal))
        {
            index++;
        }

        return $"""
            first difference at line {index + 1}.
              expected: {Show(expectedLines, index)}
              actual:   {Show(actualLines, index)}
            """;
    }

    private static string Show(string[] lines, int index) =>
        index < lines.Length
            ? $"'{lines[index].Replace("\r", "\\r", StringComparison.Ordinal).Replace("\uFEFF", "\\uFEFF", StringComparison.Ordinal)}'"
            : "(end of text)";
}
