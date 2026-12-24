// Also compiled into PGDT.Messages.Generator, for netstandard2.0.
using System.Text;

namespace PGDT.Core.Messages;

/// <summary>
/// The wording of a message: text with <c>{name}</c> where an argument goes. Braces that belong to the text are
/// doubled.
/// </summary>
internal sealed class MessageTemplate
{
    private MessageTemplate(IReadOnlyList<Part> parts) => Parts = parts;

    /// <summary>The text and the placeholders, in order.</summary>
    public IReadOnlyList<Part> Parts { get; }

    /// <summary>Reads a template.</summary>
    /// <exception cref="FormatException">A brace is not closed, not doubled, or holds something else than a name.</exception>
    public static MessageTemplate Parse(string text)
    {
        var parts = new List<Part>();
        var literal = new StringBuilder();
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character is not ('{' or '}'))
            {
                literal.Append(character);
            }
            else if (index + 1 < text.Length && text[index + 1] == character)
            {
                literal.Append(character);
                index++;
            }
            else
            {
                var end = text.IndexOf('}', index);
                var name = character == '{' && end > 0 ? text.Substring(index + 1, end - index - 1) : "";
                if (!IsName(name))
                {
                    throw new FormatException($"The brace at character {index + 1} does not start a {{name}}, and is not doubled: {text}");
                }

                AddLiteral();
                parts.Add(new Part(name, isPlaceholder: true));
                index = end;
            }
        }

        AddLiteral();
        return new MessageTemplate(parts);

        void AddLiteral()
        {
            if (literal.Length > 0)
            {
                parts.Add(new Part(literal.ToString(), isPlaceholder: false));
                literal.Clear();
            }
        }
    }

    private static bool IsName(string name)
    {
        foreach (var character in name)
        {
            if (character is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z')))
            {
                return false;
            }
        }

        return name.Length > 0;
    }

    /// <summary>A piece of a template.</summary>
    internal readonly struct Part(string text, bool isPlaceholder)
    {
        /// <summary>The literal text, or the name of the argument.</summary>
        public string Text { get; } = text;

        /// <summary>Whether an argument goes here.</summary>
        public bool IsPlaceholder { get; } = isPlaceholder;
    }
}
