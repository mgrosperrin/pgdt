using PGDT.VisualStudio.Editor;

namespace PGDT.VisualStudio.Tests;

[UnitTest]
public sealed class ServerTextTests
{
    [Theory]
    [InlineData("file:///C%3A/a%20b/%C3%A9%23.sql", @"C:\a b\é#.sql")]
    [InlineData("file:///c:/a/b.sql", @"c:\a\b.sql")]
    [InlineData("file://server/share/b.sql", @"\\server\share\b.sql")]
    [InlineData("pgdt-package:/shop/a.sql", "pgdt-package:/shop/a.sql")]
    public void An_address_of_the_server_becomes_a_path_of_Windows(string uri, string path) => ServerText.PathOf(uri).Should().Be(path);

    [Fact]
    public void The_message_of_an_exception_stays_hidden()
    {
        string[] lines =
        [
            "Failed to load the library.",
            "Unhandled exception. System.AggregateException: One error with 'my secret'",
            "of two lines",
            " ---> System.FormatException: the text 'my secret'",
            "   at PGDT.LanguageServer.Session.Read() in Session.cs:line 3",
            "   --- End of inner exception stack trace ---",
        ];
        var isAfterException = false;

        lines.Select(line => ServerText.Safe(line, ref isAfterException)).OfType<string>().Should().Equal(
            "Failed to load the library.", "Unhandled exception. System.AggregateException", " ---> System.FormatException", "   at PGDT.LanguageServer.Session.Read() in Session.cs:line 3");
    }
}
