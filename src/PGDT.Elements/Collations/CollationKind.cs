using System.Collections.Frozen;
using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Collations;

/// <summary>A collation: how texts are sorted and compared.</summary>
public sealed class CollationKind : DefinedObjectKind, IPropertyComparer
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "collation";

    private const string Libc = "libc", Icu = "icu", Builtin = "builtin";

    /// <summary>The library that sorts: <c>libc</c>, <c>icu</c> or <c>builtin</c>.</summary>
    public static readonly ElementProperty<string?> Provider = ElementProperty.Text("provider", CollationMessages.CollationPropertyProvider());

    /// <summary>The locale. For <c>libc</c>, the one that sorts.</summary>
    public static readonly ElementProperty<string?> Locale = ElementProperty.Text("locale", CollationMessages.CollationPropertyLocale());

    /// <summary>For <c>libc</c>, the locale that tells upper case from lower case, when it is another one.</summary>
    public static readonly ElementProperty<string?> CharacterType = ElementProperty.Text("characterType", CollationMessages.CollationPropertyCharacterType());

    /// <summary>Whether two texts with other characters can be equal.</summary>
    public static readonly ElementProperty<bool> IsNondeterministic = ElementProperty.Flag("isNondeterministic", CollationMessages.CollationPropertyIsNondeterministic());

    /// <summary>More rules for ICU.</summary>
    public static readonly ElementProperty<string?> Rules = ElementProperty.Text("rules", CollationMessages.CollationPropertyRules());

    /// <inheritdoc />
    public override string Id => KindId;

    /// <inheritdoc />
    public override Message DisplayName => CollationMessages.CollationDisplayName();

    /// <inheritdoc />
    public override ImmutableArray<ElementProperty> Properties => [Provider, Locale, CharacterType, IsNondeterministic, Rules];

    /// <inheritdoc />
    public override string DocumentationPage => "objects/collations.md";

    /// <inheritdoc />
    public override ImmutableArray<StatementShape> Statements => [StatementShape.Of<DefineStmt>(ObjectType.ObjectCollation), StatementShape.Of<CommentStmt>(ObjectType.ObjectCollation)];

    /// <inheritdoc />
    protected override string Statement => "COLLATION";

    /// <inheritdoc />
    public override ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(CollationKind), "collations.sql", (row, context) =>
        {
            var type = Text(6);
            context.Define(new(KindId, new(row.GetString(2), row.GetString(3))), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                .Set(Provider, row.GetString(4))
                .Set(Locale, Text(5))
                .Set(CharacterType, type == Text(5) ? null : type)
                .Set(IsNondeterministic, !row.GetBoolean(7))
                .Set(Rules, Text(8))
                .Comment = Text(9);

            string? Text(int column) => row.IsDBNull(column) ? null : row.GetString(column);
        }),
    ];

    /// <inheritdoc />
    protected override void BindDefinition(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var create = (DefineStmt)statement.Statement;
        var parts = create.Defnames.Select(part => part.String.Sval).ToList();
        var collation = context.Define(new(KindId, context.QualifyNew(parts.Count > 1 ? parts[^2] : null, parts[^1])), statement.GetNameSpanAfter("COLLATION"));
        if (create.Definition.FirstOrDefault() is { DefElem: { Defname: "from" } copied })
        {
            // What it gives depends on the server.
            UnsupportedClause.Report("FROM", copied.Location, statement, context);
            return;
        }

        var options = new ObjectDefinition(create.Definition, ["locale", "lc_collate", "lc_ctype", "provider", "deterministic", "rules", "version"], collation, DisplayName, statement, context);
        if (options["version"] is { } version)
        {
            // It is what the library of one server says.
            UnsupportedClause.Report("VERSION", version.Location, statement, context);
        }

        if (options["rules"] is { } written)
        {
            UnsupportedClause.RequireVersion(16, "RULES", written.Location, statement, context);
        }

        var provider = options.Text("provider")?.ToLowerInvariant() ?? Libc;
        if (provider == Builtin)
        {
            UnsupportedClause.RequireVersion(17, "PROVIDER = builtin", options["provider"]!.Location, statement, context);
        }
        else if (provider is not (Libc or Icu))
        {
            options.Report(CollationMessages.ReasonUnknownProvider(provider), options["provider"]);
            return;
        }

        var (locale, sort, type, rules) = (options.Text("locale"), options.Text("lc_collate"), options.Text("lc_ctype"), options.Text("rules"));
        var isNondeterministic = options.Flag("deterministic") == false;
        if (options.Has("locale") && (options.Has("lc_collate") || options.Has("lc_ctype")))
        {
            options.Report(CollationMessages.ReasonTwoLocales(), options["lc_collate"] ?? options["lc_ctype"]);
        }
        else if (provider != Libc && options.Has("lc_collate") && options.Has("locale") is false)
        {
            options.Require("locale");
        }
        else if (provider != Libc || !(options.Has("lc_collate") || options.Has("lc_ctype")))
        {
            options.Require("locale");
        }
        else
        {
            _ = options.Require("lc_collate") && options.Require("lc_ctype");
        }

        if (isNondeterministic && provider != Icu)
        {
            options.Report(CollationMessages.ReasonNondeterministic(), options["deterministic"]);
        }

        if (rules is not null && provider != Icu)
        {
            options.Report(CollationMessages.ReasonRules(), options["rules"]);
        }

        if (provider == Builtin && locale is not null)
        {
            if (Normalize(provider, locale) is not ("C" or "C.UTF-8" or "PG_UNICODE_FAST") and var other)
            {
                options.Report(CollationMessages.ReasonUnknownLocale(other), options["locale"]);
            }
            else if (locale == "PG_UNICODE_FAST")
            {
                UnsupportedClause.RequireVersion(18, "PG_UNICODE_FAST", options["locale"]!.Location, statement, context);
            }
        }

        collation.Set(Provider, provider).Set(Locale, locale ?? sort).Set(CharacterType, locale is null && type != sort ? type : null)
            .Set(IsNondeterministic, isNondeterministic).Set(Rules, rules);
    }

    /// <summary>A locale has several names.</summary>
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (definition is not ElementProperty<string?> locale || !(ReferenceEquals(locale, Locale) || ReferenceEquals(locale, CharacterType)))
        {
            return null;
        }

        var provider = source.Get(Provider)!;
        var (wanted, current) = (source.Get(locale), target.Get(locale));
        return provider != target.Get(Provider) || wanted is null || current is null ? null
            : Normalize(provider, wanted) == Normalize(provider, current) ? ComparisonResult.Equal
            : provider == Icu && (wanted.Contains('@', StringComparison.Ordinal) || current.Contains('@', StringComparison.Ordinal) || HasLongName(wanted) != HasLongName(current)) ? ComparisonResult.Unverifiable
            : ComparisonResult.Different;

        // Only ICU knows that deu is de.
        static bool HasLongName(string locale) => Normalize(Icu, locale).Split('-')[0].Length == 3;
    }

    // What ICU writes for the codes that a language had before.
    private static readonly FrozenDictionary<string, string> OldLanguages =
        new Dictionary<string, string> { ["iw"] = "he", ["in"] = "id", ["ji"] = "yi", ["jw"] = "jv", ["mo"] = "ro" }.ToFrozenDictionary();

    /// <summary>
    /// One name for a locale. From version 16 on, PostgreSQL writes those of ICU as language tags: <c>de_DE</c> becomes
    /// <c>de-DE</c>. The old way to write options, <c>de@colStrength=secondary</c>, takes tables that only ICU has.
    /// </summary>
    internal static string Normalize(string provider, string locale)
    {
        switch (provider)
        {
            case Builtin:
                return locale is "C.UTF8" ? "C.UTF-8" : locale;
            case Libc:
                // C.UTF-8 and C.utf8.
                return locale.IndexOf('.', StringComparison.Ordinal) is > 0 and var dot
                    ? locale[..dot] + locale[dot..].Replace("-", "", StringComparison.Ordinal).ToLowerInvariant() : locale;
        }

        // ICU does not need the encoding of a name that comes from an operating system, such as de_DE.UTF-8.
        const string Extension = "-u-";
        var tag = locale.Replace('_', '-').ToLowerInvariant();
        if (tag.IndexOf('.', StringComparison.Ordinal) is >= 0 and var encoding)
        {
            tag = tag[..encoding] + (tag.IndexOf('@', StringComparison.Ordinal) is >= 0 and var options ? tag[options..] : "");
        }

        if (tag.EndsWith("-posix", StringComparison.Ordinal) && !tag.Contains(Extension, StringComparison.Ordinal))
        {
            tag = $"{tag[..^"-posix".Length].TrimEnd('-')}{Extension}va-posix";
        }

        var language = tag.Split('-')[0];
        tag = OldLanguages.GetValueOrDefault(language, language) + tag[language.Length..];
        if (tag is "" or "root")
        {
            return "und";
        }

        if (tag.IndexOf(Extension, StringComparison.Ordinal) is not (> 0 and var start))
        {
            return tag;
        }

        // The key words of the extension have two letters and come in alphabetical order.
        List<string> keys = [];
        foreach (var part in tag[(start + Extension.Length)..].Split('-'))
        {
            if (part.Length == 2 || keys.Count == 0)
            {
                keys.Add(part);
            }
            else if (part is not ("true" or "yes"))
            {
                keys[^1] += "-" + part;
            }
        }

        return $"{tag[..start]}{Extension}{string.Join('-', keys.Order(StringComparer.Ordinal))}";
    }

    /// <summary>The columns go from the old version to the new one, and keep their values.</summary>
    public override ReplacedElement? SetAside(Difference difference, PlanningContext context) => RenameAside(difference, context);

    /// <inheritdoc />
    protected override IEnumerable<string> GetDefinition(Element element, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        var provider = element.Get(Provider)!;
        List<string> options = [];
        if (provider != Libc)
        {
            options.Add($"PROVIDER = {provider}");
        }

        var locale = SqlLiteral.Quote(element.Get(Locale));
        if (element.Get(CharacterType) is { } type)
        {
            options.Add($"LC_COLLATE = {locale}");
            options.Add($"LC_CTYPE = {SqlLiteral.Quote(type)}");
        }
        else
        {
            options.Add($"LOCALE = {locale}");
        }

        if (element.Get(IsNondeterministic))
        {
            options.Add("DETERMINISTIC = false");
        }

        if (element.Get(Rules) is { } rules)
        {
            options.Add($"RULES = {SqlLiteral.Quote(rules)}");
        }

        yield return $"CREATE COLLATION {element.Id.Name.ToSql()} ({string.Join(", ", options)})";
    }
}
