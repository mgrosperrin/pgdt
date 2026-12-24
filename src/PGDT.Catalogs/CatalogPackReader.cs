using System.Collections.Immutable;
using System.Text.Json;
using PGDT.Core.Modeling;

namespace PGDT.Catalogs;

/// <summary>
/// Reads the format of <see cref="CatalogPackFormat"/> by hand: every command loads a pack, and the first use of
/// <see cref="JsonSerializer"/> alone takes longer than reading a whole one.
/// </summary>
/// <param name="mapSchema">Gives the schema that a mark such as <c>@</c> stands for.</param>
internal sealed class CatalogPackReader(Func<string, string> mapSchema)
{
    private readonly Dictionary<string, QualifiedName> _names = new(StringComparer.Ordinal);

    private delegate void ReadMember(ref Utf8JsonReader json, string member);

    private delegate T ReadValue<out T>(ref Utf8JsonReader json);

    /// <summary>Reads a pack.</summary>
    /// <exception cref="JsonException">The content is not a pack that this version can read.</exception>
    public CatalogPackContent Read(ReadOnlySpan<byte> text)
    {
        var json = new Utf8JsonReader(text);
        try
        {
            json.Read();
            var version = 0;
            CatalogPackContent? content = null;
            ReadObject(ref json, (ref Utf8JsonReader json, string member) =>
            {
                // The version comes first, so nothing of a newer format is read.
                if (member == "formatVersion")
                {
                    version = json.GetInt32();
                }
                else if (member == "content" && version == CatalogPackFormat.Version)
                {
                    content = ReadContent(ref json);
                }
                else
                {
                    json.Skip();
                }
            });
            json.Read();
            return content ?? throw new JsonException($"Not a pack, or an unknown version of the pack format: {version}");
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or ArgumentException)
        {
            throw new JsonException("The content is not a pack.", exception);
        }
    }

    private static void ReadObject(ref Utf8JsonReader json, ReadMember read)
    {
        if (json.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("An object is expected.");
        }

        while (json.Read() && json.TokenType != JsonTokenType.EndObject)
        {
            var member = json.GetString()!;
            json.Read();
            read(ref json, member);
        }
    }

    private static ImmutableArray<T> ReadList<T>(ref Utf8JsonReader json, ReadValue<T> read)
    {
        if (json.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException("A list is expected.");
        }

        var items = ImmutableArray.CreateBuilder<T>();
        while (json.Read() && json.TokenType != JsonTokenType.EndArray)
        {
            items.Add(read(ref json));
        }

        return items.ToImmutable();
    }

    private static T ReadEnum<T>(ref Utf8JsonReader json)
        where T : struct, Enum => ParseEnum<T>(ReadText(ref json));

    private static string ReadText(ref Utf8JsonReader json) => Required(json.GetString());

    private static T ParseEnum<T>(string text)
        where T : struct, Enum => char.IsAsciiLetter(text.FirstOrDefault()) && Enum.TryParse<T>(text, ignoreCase: true, out var value)
            ? value
            : throw new JsonException($"Unknown value: {text}");

    private static JsonException Unknown(string member) => new($"Unknown member: {member}");

    private static T Required<T>(T? value)
        where T : class => value ?? throw new JsonException("A member is missing.");

    private CatalogPackContent ReadContent(ref Utf8JsonReader json)
    {
        CatalogPackInfo? info = null;
        ImmutableArray<CatalogType> types = [];
        ImmutableArray<CatalogRoutine> routines = [];
        ImmutableArray<CatalogOperator> operators = [];
        ImmutableArray<CatalogCast> casts = [];
        ImmutableArray<CatalogRelation> relations = [];
        ImmutableArray<CatalogOperatorClass> operatorClasses = [];
        var names = ImmutableSortedDictionary.CreateBuilder<CatalogNameKind, ImmutableArray<QualifiedName>>();
        ReadObject(ref json, (ref Utf8JsonReader json, string member) =>
        {
            switch (member)
            {
                case "info":
                    info = ReadInfo(ref json);
                    break;
                case "types":
                    types = ReadList(ref json, ReadType);
                    break;
                case "routines":
                    routines = ReadList(ref json, ReadRoutine);
                    break;
                case "operators":
                    operators = ReadList(ref json, ReadOperator);
                    break;
                case "casts":
                    casts = ReadList(ref json, ReadCast);
                    break;
                case "relations":
                    relations = ReadList(ref json, ReadRelation);
                    break;
                case "operatorClasses":
                    operatorClasses = ReadList(ref json, ReadOperatorClass);
                    break;
                case "names":
                    ReadObject(ref json, (ref Utf8JsonReader json, string kind) => names.Add(ParseEnum<CatalogNameKind>(kind), ReadList(ref json, ReadName)));
                    break;
                default:
                    throw Unknown(member);
            }
        });
        return new()
        {
            Info = Required(info),
            Types = types,
            Routines = routines,
            Operators = operators,
            Casts = casts,
            Relations = relations,
            OperatorClasses = operatorClasses,
            Names = names.ToImmutable(),
        };
    }

    private static CatalogPackInfo ReadInfo(ref Utf8JsonReader json)
    {
        var info = new CatalogPackInfo { PostgresVersion = 0, ServerVersion = "" };
        ReadObject(ref json, (ref Utf8JsonReader json, string member) => info = member switch
        {
            "postgresVersion" => info with { PostgresVersion = json.GetInt32() },
            "serverVersion" => info with { ServerVersion = ReadText(ref json) },
            "extension" => info with { Extension = json.GetString() },
            "extensionVersion" => info with { ExtensionVersion = json.GetString() },
            "fixedSchema" => info with { FixedSchema = json.GetString() },
            "isRelocatable" => info with { IsRelocatable = json.GetBoolean() },
            "availableVersions" => info with { AvailableVersions = ReadList(ref json, ReadText) },
            "requires" => info with { Requires = ReadList(ref json, ReadText) },
            _ => throw Unknown(member),
        });
        return info is { PostgresVersion: > 0, ServerVersion.Length: > 0 } ? info : throw new JsonException("A member is missing.");
    }

    private CatalogType ReadType(ref Utf8JsonReader json)
    {
        QualifiedName? name = null, element = null, @base = null, array = null;
        var (kind, category, isPreferred) = (CatalogTypeKind.Base, '\0', false);
        var (input, output) = (CatalogVolatility.Immutable, CatalogVolatility.Immutable);
        ReadObject(ref json, (ref Utf8JsonReader json, string member) =>
        {
            switch (member)
            {
                case "name":
                    name = ReadName(ref json);
                    break;
                case "kind":
                    kind = ReadEnum<CatalogTypeKind>(ref json);
                    break;
                case "category":
                    category = ReadText(ref json) is [var letter] ? letter : throw new JsonException("A category is one character.");
                    break;
                case "isPreferred":
                    isPreferred = json.GetBoolean();
                    break;
                case "element":
                    element = ReadName(ref json);
                    break;
                case "base":
                    @base = ReadName(ref json);
                    break;
                case "array":
                    array = ReadName(ref json);
                    break;
                case "inputVolatility":
                    input = ReadEnum<CatalogVolatility>(ref json);
                    break;
                case "outputVolatility":
                    output = ReadEnum<CatalogVolatility>(ref json);
                    break;
                default:
                    throw Unknown(member);
            }
        });
        return new()
        {
            Name = Required(name),
            Kind = kind,
            Category = category != '\0' ? category : throw new JsonException("A member is missing."),
            IsPreferred = isPreferred,
            Element = element,
            Base = @base,
            Array = array,
            InputVolatility = input,
            OutputVolatility = output,
        };
    }

    private CatalogRoutine ReadRoutine(ref Utf8JsonReader json)
    {
        QualifiedName? name = null, returns = null;
        ImmutableArray<CatalogArgument> arguments = [];
        int? directArgumentCount = null;
        var (kind, defaultCount, returnsSet, volatility, isStrict, parallel) =
            (CatalogRoutineKind.Function, 0, false, CatalogVolatility.Immutable, false, CatalogParallelSafety.Safe);
        ReadObject(ref json, (ref Utf8JsonReader json, string member) =>
        {
            switch (member)
            {
                case "name":
                    name = ReadName(ref json);
                    break;
                case "kind":
                    kind = ReadEnum<CatalogRoutineKind>(ref json);
                    break;
                case "arguments":
                    arguments = ReadList(ref json, ReadArgument);
                    break;
                case "defaultCount":
                    defaultCount = json.GetInt32();
                    break;
                case "directArgumentCount":
                    directArgumentCount = json.GetInt32();
                    break;
                case "returns":
                    returns = ReadName(ref json);
                    break;
                case "returnsSet":
                    returnsSet = json.GetBoolean();
                    break;
                case "volatility":
                    volatility = ReadEnum<CatalogVolatility>(ref json);
                    break;
                case "isStrict":
                    isStrict = json.GetBoolean();
                    break;
                case "parallel":
                    parallel = ReadEnum<CatalogParallelSafety>(ref json);
                    break;
                default:
                    throw Unknown(member);
            }
        });
        return new()
        {
            Name = Required(name),
            Kind = kind,
            Arguments = arguments,
            DefaultCount = defaultCount,
            DirectArgumentCount = directArgumentCount,
            Returns = returns,
            ReturnsSet = returnsSet,
            Volatility = volatility,
            IsStrict = isStrict,
            Parallel = parallel,
        };
    }

    private CatalogArgument ReadArgument(ref Utf8JsonReader json)
    {
        QualifiedName? type = null;
        string? name = null;
        var mode = CatalogArgumentMode.In;
        ReadObject(ref json, (ref Utf8JsonReader json, string member) =>
        {
            switch (member)
            {
                case "type":
                    type = ReadName(ref json);
                    break;
                case "name":
                    name = json.GetString();
                    break;
                case "mode":
                    mode = ReadEnum<CatalogArgumentMode>(ref json);
                    break;
                default:
                    throw Unknown(member);
            }
        });
        return new() { Type = Required(type), Name = name, Mode = mode };
    }

    private CatalogOperator ReadOperator(ref Utf8JsonReader json)
    {
        QualifiedName? name = null, left = null, right = null, result = null;
        var volatility = CatalogVolatility.Immutable;
        ReadObject(ref json, (ref Utf8JsonReader json, string member) =>
        {
            switch (member)
            {
                case "name":
                    name = ReadName(ref json);
                    break;
                case "left":
                    left = ReadName(ref json);
                    break;
                case "right":
                    right = ReadName(ref json);
                    break;
                case "result":
                    result = ReadName(ref json);
                    break;
                case "volatility":
                    volatility = ReadEnum<CatalogVolatility>(ref json);
                    break;
                default:
                    throw Unknown(member);
            }
        });
        return new() { Name = Required(name), Left = left, Right = Required(right), Result = Required(result), Volatility = volatility };
    }

    private CatalogCast ReadCast(ref Utf8JsonReader json)
    {
        QualifiedName? source = null, target = null;
        var (context, volatility) = (CatalogCastContext.Implicit, CatalogVolatility.Immutable);
        ReadObject(ref json, (ref Utf8JsonReader json, string member) =>
        {
            switch (member)
            {
                case "source":
                    source = ReadName(ref json);
                    break;
                case "target":
                    target = ReadName(ref json);
                    break;
                case "context":
                    context = ReadEnum<CatalogCastContext>(ref json);
                    break;
                case "volatility":
                    volatility = ReadEnum<CatalogVolatility>(ref json);
                    break;
                default:
                    throw Unknown(member);
            }
        });
        return new() { Source = Required(source), Target = Required(target), Context = context, Volatility = volatility };
    }

    private CatalogRelation ReadRelation(ref Utf8JsonReader json)
    {
        QualifiedName? name = null;
        var kind = CatalogRelationKind.Table;
        ImmutableArray<CatalogColumn> columns = [];
        ReadObject(ref json, (ref Utf8JsonReader json, string member) =>
        {
            switch (member)
            {
                case "name":
                    name = ReadName(ref json);
                    break;
                case "kind":
                    kind = ReadEnum<CatalogRelationKind>(ref json);
                    break;
                case "columns":
                    columns = ReadList(ref json, ReadColumn);
                    break;
                default:
                    throw Unknown(member);
            }
        });
        return new() { Name = Required(name), Kind = kind, Columns = columns };
    }

    private CatalogColumn ReadColumn(ref Utf8JsonReader json)
    {
        string? name = null;
        QualifiedName? type = null;
        var isNotNull = false;
        ReadObject(ref json, (ref Utf8JsonReader json, string member) =>
        {
            switch (member)
            {
                case "name":
                    name = json.GetString();
                    break;
                case "type":
                    type = ReadName(ref json);
                    break;
                case "isNotNull":
                    isNotNull = json.GetBoolean();
                    break;
                default:
                    throw Unknown(member);
            }
        });
        return new() { Name = Required(name), Type = Required(type), IsNotNull = isNotNull };
    }

    private CatalogOperatorClass ReadOperatorClass(ref Utf8JsonReader json)
    {
        QualifiedName? name = null, type = null;
        string? accessMethod = null;
        var isDefault = false;
        ReadObject(ref json, (ref Utf8JsonReader json, string member) =>
        {
            switch (member)
            {
                case "name":
                    name = ReadName(ref json);
                    break;
                case "accessMethod":
                    accessMethod = json.GetString();
                    break;
                case "type":
                    type = ReadName(ref json);
                    break;
                case "isDefault":
                    isDefault = json.GetBoolean();
                    break;
                default:
                    throw Unknown(member);
            }
        });
        return new() { Name = Required(name), AccessMethod = Required(accessMethod), Type = Required(type), IsDefault = isDefault };
    }

    private QualifiedName ReadName(ref Utf8JsonReader json)
    {
        var text = ReadText(ref json);
        if (!_names.TryGetValue(text, out var name))
        {
            _names.Add(text, name = CatalogPackFormat.ParseName(text, mapSchema));
        }

        return name;
    }
}
