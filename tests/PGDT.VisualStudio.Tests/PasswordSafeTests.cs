using System.Diagnostics;
using PGDT.VisualStudio.Database;

namespace PGDT.VisualStudio.Tests;

/// <summary>Uses the real safe of Windows, with a key that nobody has.</summary>
[UnitTest]
public sealed class PasswordSafeTests
{
    [Fact]
    public async Task A_password_is_in_the_Credential_Manager_until_it_is_removed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has this safe");
        var (safe, key) = (new PasswordSafe(), "test-" + Guid.NewGuid().ToString("N"));
        safe.Get(key).Should().BeNull();
        safe.Remove(key);
        try
        {
            safe.Set(key, "one");
            safe.Set(key, "pâss \"wörd\" 🔑");

            new PasswordSafe().Get(key).Should().Be("pâss \"wörd\" 🔑");
            // The same list that a person has.
            (await ListAsync()).Should().Contain("PGDT:" + key);
        }
        finally
        {
            safe.Remove(key);
        }

        safe.Get(key).Should().BeNull();
        (await ListAsync()).Should().NotContain(key);
    }

    private static async Task<string> ListAsync()
    {
        using var list = Process.Start(new ProcessStartInfo("cmdkey.exe", "/list") { RedirectStandardOutput = true })!;
        return await list.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
    }
}
