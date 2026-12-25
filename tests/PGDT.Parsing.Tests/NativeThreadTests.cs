using System.Runtime.InteropServices;
using PGDT.Text;

namespace PGDT.Parsing.Tests;

[UnitTest]
public class NativeThreadTests
{
    private delegate int CreateKey(out uint key, nint destructor);

    private delegate int DeleteKey(uint key);

    [Fact]
    public void Any_number_of_threads_can_parse()
    {
        // libpg_query takes a key for each thread that runs it, for ever. A process has 1,024 on Linux, for all its libraries.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The library does not do it elsewhere.");
        const int Threads = 300;
        var first = NextKey();
        for (var number = 0; number < Threads; number++)
        {
            var thread = new Thread(() =>
            {
                var script = PostgresSqlParser.Instance.ParseScript(SourceText.From("CREATE FUNCTION f() RETURNS void LANGUAGE plpgsql AS $$ BEGIN END $$"));
                PostgresSqlParser.Instance.Deparse(script.Statements[0].Node);
                PostgresSqlParser.Instance.ParsePlpgsql(script.Statements[0]);
                _ = script.Tokens.Count;
            });
            thread.Start();
            thread.Join();
        }

        NextKey().Should().BeLessThan(first + Threads);
    }

    /// <summary>The system gives the first free number.</summary>
    private static uint NextKey()
    {
        var library = NativeLibrary.Load("libc.so.6");
        Marshal.GetDelegateForFunctionPointer<CreateKey>(NativeLibrary.GetExport(library, "pthread_key_create"))(out var key, 0).Should().Be(0);
        Marshal.GetDelegateForFunctionPointer<DeleteKey>(NativeLibrary.GetExport(library, "pthread_key_delete"))(key);
        return key;
    }
}
