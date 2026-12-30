using System.Globalization;
using Xunit;

namespace PGDT.TestKit;

/// <summary>Random but repeatable attempts at breaking something.</summary>
/// <remarks>
/// The usual attempts are always the same, so that a build does not fail by chance. <c>PGDT_FUZZ</c> asks for that many
/// times more, which differ on each run. A failure gives the seed that <c>PGDT_FUZZ_SEED</c> tries again, alone.
/// </remarks>
public static class Fuzz
{
    /// <summary>Runs an attempt many times, on all the processors.</summary>
    /// <param name="count">How many times in a usual run.</param>
    /// <param name="attempt">What to do with the random numbers. It fails with an exception.</param>
    public static void Run(int count, Action<Random> attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (Number("PGDT_FUZZ_SEED") is { } only)
        {
            attempt(new Random(only));
            return;
        }

        var (first, times) = Number("PGDT_FUZZ") is { } more ? (Random.Shared.Next(1_000_000_000), count * more) : (0, count);
        Parallel.For(first, first + times, new() { CancellationToken = TestContext.Current.CancellationToken }, seed =>
        {
            try
            {
                attempt(new Random(seed));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException($"PGDT_FUZZ_SEED={seed.ToString(CultureInfo.InvariantCulture)} fails: {exception.Message}", exception);
            }
        });
    }

    /// <summary>Damages a text in one place, or up to four: something goes away, comes twice, or is replaced.</summary>
    /// <param name="random">The random numbers.</param>
    /// <param name="text">What to damage.</param>
    /// <param name="pieces">What can come in.</param>
    public static string Damage(Random random, string text, IReadOnlyList<string> pieces)
    {
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(pieces);
        for (var change = Math.Max(1, random.Next(-3, 5)); change > 0; change--)
        {
            var start = random.Next(text.Length + 1);
            var end = Math.Min(text.Length, start + random.Next(random.Next(2) == 0 ? 4 : 60));
            text = text[..start] + random.Next(4) switch
            {
                0 => "",
                1 => text[start..end] + text[start..end],
                _ => pieces[random.Next(pieces.Count)],
            } + text[end..];
        }

        return text;
    }

    private static int? Number(string variable) =>
        int.TryParse(Environment.GetEnvironmentVariable(variable), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
}
