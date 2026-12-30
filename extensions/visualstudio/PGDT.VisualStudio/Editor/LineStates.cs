namespace PGDT.VisualStudio.Editor;

/// <summary>
/// The state of the grammar before each line of a text, as far as somebody asked. A change keeps what it can: a key in a
/// long script reads one line again, and not the whole script.
/// </summary>
internal sealed class LineStates(Grammar grammar)
{
    // After this number of lines, the rest waits until somebody looks at it.
    private const int MostLinesAtOnce = 500;

    private readonly List<Grammar.State> _states = [grammar.Start];

    /// <summary>The state before a line.</summary>
    /// <param name="number">The line, from 0.</param>
    /// <param name="lineAt">Gives the text of a line, without its end.</param>
    public Grammar.State Before(int number, Func<int, string> lineAt)
    {
        while (_states.Count <= number)
        {
            _states.Add(Grammar.Tokenize(lineAt(_states.Count - 1), _states[_states.Count - 1], null));
        }

        return _states[number];
    }

    /// <summary>Follows a change of the text.</summary>
    /// <param name="first">The first line that changed.</param>
    /// <param name="last">The last one, in the new text.</param>
    /// <param name="added">How many lines the new text has more than the old one.</param>
    /// <param name="count">How many lines the new text has.</param>
    /// <param name="lineAt">Gives the text of a line of the new text.</param>
    /// <returns>The last line that can have other colors now.</returns>
    public int Change(int first, int last, int added, int count, Func<int, string> lineAt)
    {
        if (first >= _states.Count)
        {
            return last;
        }

        var old = _states.Skip(last + 1 - added).ToList();
        _states.RemoveRange(first + 1, _states.Count - first - 1);
        for (var number = last + 1; number < count; number++)
        {
            var index = number - last - 1;
            if (index >= old.Count || index >= MostLinesAtOnce)
            {
                // Nobody asked for more, or it is long: it is read again when it is on the screen.
                return count - 1;
            }

            if (Before(number, lineAt).Equals(old[index]))
            {
                _states.AddRange(old.Skip(index + 1));
                return number - 1;
            }
        }

        return count - 1;
    }
}
