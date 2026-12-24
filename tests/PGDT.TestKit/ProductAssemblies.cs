using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;

namespace PGDT.TestKit;

/// <summary>The PGDT assemblies that a test project uses, and rules that all of them follow.</summary>
public static class ProductAssemblies
{
    private const BindingFlags Members = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>The PGDT assemblies next to the test assembly, this one included because it has toy kinds.</summary>
    public static ImmutableArray<Assembly> All { get; } =
    [
        .. Directory.EnumerateFiles(AppContext.BaseDirectory, "PGDT.*.dll")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(name => !name.EndsWith(".Tests", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(Assembly.Load),
    ];

    /// <summary>The messages of <see cref="All"/>.</summary>
    public static MessageCatalog Messages { get; } = new(All);

    /// <summary>The wording of a message in a culture, English by default.</summary>
    public static string Render(Message message, CultureInfo? culture = null) =>
        Messages.Render(message, culture ?? CultureInfo.InvariantCulture);

    /// <summary>The Diagnostics as a compiler shows them, one per line, for snapshots.</summary>
    public static string Render(IEnumerable<Diagnostic> diagnostics, CultureInfo? culture = null)
    {
        var formatter = new DiagnosticFormatter(Messages, culture ?? CultureInfo.InvariantCulture);
        return string.Concat(diagnostics.Select(diagnostic => formatter.ToMSBuild(diagnostic) + "\n"));
    }

    /// <summary>The Diagnostics that have no entry in the catalog, or no page in the user documentation.</summary>
    /// <param name="assemblies">The assemblies to check.</param>
    /// <param name="catalog">Their messages.</param>
    /// <param name="documentationFolder">The folder with one page per code. Test codes (PGDT9xxx) have none.</param>
    public static IReadOnlyList<string> FindIncompleteDiagnostics(
        IEnumerable<Assembly> assemblies, IMessageCatalog catalog, string documentationFolder)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return
        [
            .. new DiagnosticRegistry(assemblies).Descriptors.SelectMany(descriptor => (string?[])
            [
                catalog.Ids.Contains(descriptor.Code) ? null : $"{descriptor.Code} has no message",
                descriptor.Category == DiagnosticCategory.Test || File.Exists(Path.Combine(documentationFolder, $"{descriptor.Code}.md"))
                    ? null
                    : $"{descriptor.Code} has no page",
            ]).OfType<string>(),
        ];
    }

    /// <summary>The generated methods of message catalogs.</summary>
    public static IEnumerable<MethodInfo> FindMessageMethods(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return assembly.GetTypes()
            .Where(type => type.IsAbstract && type.IsSealed && type.Name.EndsWith("Messages", StringComparison.Ordinal))
            .SelectMany(type => type.GetMethods(Members))
            .Where(method => method.ReturnType == typeof(Message));
    }

    /// <summary>A message with an argument of its own for each parameter, to see where they go.</summary>
    /// <param name="method">One of <see cref="FindMessageMethods"/>.</param>
    public static Message Example(MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        return (Message)method.Invoke(null, [.. method.GetParameters().Select(parameter => (object)(MessageValue)$"<{parameter.Name} é>")])!;
    }

    /// <summary>The generated methods of message catalogs that no code of the same assembly calls.</summary>
    public static IReadOnlyList<string> FindUnusedMessages(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var types = assembly.GetTypes();
        var accessors = FindMessageMethods(assembly).ToDictionary(method => method.MetadataToken, method => $"{method.DeclaringType!.Name}.{method.Name}");

        // A call is the opcode 0x28 and the token of the method.
        foreach (var method in types.SelectMany(type => type.GetMethods(Members).Cast<MethodBase>().Concat(type.GetConstructors(Members))))
        {
            var code = method.GetMethodBody()?.GetILAsByteArray() ?? [];
            for (var index = 0; index + 5 <= code.Length; index++)
            {
                if (code[index] == 0x28)
                {
                    accessors.Remove(BitConverter.ToInt32(code, index + 1));
                }
            }
        }

        return [.. accessors.Values.Order(StringComparer.Ordinal)];
    }
}
