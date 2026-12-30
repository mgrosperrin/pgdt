using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Queries;
using PgSqlParser;

namespace PGDT.Elements.Security;

/// <summary>Finds what the conditions of a policy use.</summary>
internal static class PolicyResolver
{
    /// <summary>Gives complete names to a condition, and records its dependencies.</summary>
    public static void Resolve(ElementBuilder policy, ElementProperty<string?> condition, ScriptPlaces places, ResolutionContext context)
    {
        var table = policy.Id.Name.Qualifier!;
        var sql = policy.Get(condition);
        if (PolicyCondition.Parse(sql, table) is not { } query)
        {
            return;
        }

        var found = new ResolutionContext(context.Symbols, context.Options, context.Parent, context.Services);
        var analysis = QueryResolver.Resolve(query, policy, found, places.Of(condition.Name, () => PolicyCondition.Parse(sql, table)?.WhereClause.Unwrap()));
        policy.Set(condition, PolicyCondition.ToSql(query));
        context.Diagnostics.AddRange(found.Diagnostics.ToImmutable());

        // Its own statement comes last, so two tables can need each other.
        foreach (var dependency in found.Dependencies.Where(dependency => !dependency.DependsOn.Equals(context.Parent!.Id)))
        {
            context.AddDependency(dependency.Dependent, dependency.DependsOn, dependency.Kind, isBreakable: true, dependency.Location);
        }

        var own = PolicyCondition.TableOf(query);
        if (PolicyKind.IsForReading(policy) && analysis.Items.Values.Any(item => !ReferenceEquals(item.Node, own) && context.Parent!.Id.Equals(item.Relation?.Element)))
        {
            context.Diagnostics.Add(new(PolicyKind.ReadsItsTable, policy.Origin, SecurityMessages.PGDT2075(policy.Id.Name.Name, context.Parent!.Id)));
        }
    }
}
