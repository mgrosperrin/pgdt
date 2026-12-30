using System.Globalization;
using Google.Protobuf;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Expressions;
using PGDT.Elements.Indexes;
using PGDT.Elements.Types;
using PGDT.Elements.Views;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Tables;

/// <summary>What <c>CREATE TABLE a (LIKE b INCLUDING ...)</c> copies (<c>transformTableLikeClause</c>, <c>expandTableLikeClause</c>).</summary>
/// <param name="Position">The position of the clause among the columns.</param>
/// <param name="Parts">What to copy.</param>
/// <param name="Name">The other table, as written.</param>
internal sealed record TableTemplate(int Position, TableTemplate.Part Parts, QualifiedName Name)
{
    /// <summary>What the clause can include, with the values of the parser. <c>STATISTICS</c> is about extended statistics, not about the target of a column.</summary>
    [Flags]
    internal enum Part
    {
        None = 0,
        Comments = 1 << 0,
        Compression = 1 << 1,
        Constraints = 1 << 2,
        Defaults = 1 << 3,
        Generated = 1 << 4,
        Identity = 1 << 5,
        Indexes = 1 << 6,
        Statistics = 1 << 7,
        Storage = 1 << 8,
    }

    /// <summary>Where to find the other table.</summary>
    public ElementTarget Target => new(TableKind.RelationScope, Name);

    /// <summary>Reads what <see cref="ToString"/> writes.</summary>
    public static TableTemplate Parse(string text)
    {
        var parts = text.Split(' ', 3);
        return new(int.Parse(parts[0], CultureInfo.InvariantCulture), (Part)int.Parse(parts[1], CultureInfo.InvariantCulture), QualifiedName.Parse(parts[2]));
    }

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Position} {(int)Parts} {Name}");

    /// <summary>Copies what the clause asks for.</summary>
    public void Expand(ElementBuilder table, ExpansionContext context)
    {
        if ((context.Find(Target) ?? context.Find(new(TypeNames.Scope, Name) { Kind = CompositeTypeKind.KindId })) is not { } template)
        {
            context.Diagnostics.Add(new(ExpressionResolver.UnknownRelation, table.Origin, ExpressionMessages.PGDT2014(Name)));
            return;
        }

        if (template.Id.Kind == CompositeTypeKind.KindId)
        {
            CopyAttributes(table, template, context);
            return;
        }

        if (!ViewDefinition.RowKinds.Contains(template.Id.Kind))
        {
            context.Diagnostics.Add(new(ConstraintResolver.NotTable, table.Origin, ConstraintMessages.PGDT2018(template.Id)));
            return;
        }

        // PostgreSQL also copies what a partition gets from its table.
        Element? Find(ElementId id) => context.Find(new(TableKind.RelationScope, id.Name));
        var constraints = template.Children.Concat(TableInheritance.ChecksOf(template, Find)).Concat(TableInheritance.IndexesOf(template, Find)).Where(child => child.Id.Kind == ConstraintKind.KindId).ToList();
        CopyColumns(table, template, constraints, context);
        foreach (var check in constraints.Where(child => Parts.HasFlag(Part.Constraints) && child.Get(ConstraintKind.Type) == ConstraintKind.Check))
        {
            CopyCheck(table, template, check, context);
        }

        // PostgreSQL chooses the names of the new indexes, and so of the constraints that they are for.
        var indexes = template.Children.Concat(TableInheritance.IndexesOf(template, Find)).Where(child => child.Id.Kind == IndexKind.KindId);
        foreach (var (number, index) in constraints.Where(child => ConstraintKind.HasIndex(child.Get(ConstraintKind.Type))).Concat(indexes).Where(_ => Parts.HasFlag(Part.Indexes)).Index())
        {
            CopyIndex(table, template, index, string.Create(CultureInfo.InvariantCulture, $"\u0001like {Position:D4} {number:D4}"), context);
        }
    }

    private void CopyAttributes(ElementBuilder table, Element template, ExpansionContext context)
    {
        foreach (var (position, attribute, id) in PlaceColumns(table, [.. template.Children.Where(child => child.Id.Kind == AttributeKind.KindId).OrderBy(child => child.Get(AttributeKind.Position))], context))
        {
            table.AddChild(new ElementBuilder(id) { Origin = table.Origin }
                .Set(ColumnKind.Position, position)
                .Set(ColumnKind.Type, attribute.Get(AttributeKind.Type))
                .Set(ColumnKind.Collation, attribute.Get(AttributeKind.Collation)));
            if (Parts.HasFlag(Part.Comments))
            {
                context.CopyComment(template, attribute.Id, id);
            }
        }
    }

    /// <summary>Makes room for the new columns, and refuses those that the table already has.</summary>
    private IEnumerable<(long Position, Element Column, ElementId Id)> PlaceColumns(ElementBuilder table, List<Element> columns, ExpansionContext context)
    {
        foreach (var later in table.Children.Where(child => child.Id.Kind == ColumnKind.KindId && child.Get(ColumnKind.Position) > Position))
        {
            later.Set(ColumnKind.Position, later.Get(ColumnKind.Position) + columns.Count);
        }

        foreach (var (index, column) in columns.Index())
        {
            var id = ColumnKind.IdOf(table.Id.Name, column.Id.Name.Name);
            if (table.HasChild(id))
            {
                context.Diagnostics.Add(new(TableKind.RepeatedColumn, table.Origin, TableMessages.PGDT1025(table.Id, id.Name.Name)));
                continue;
            }

            yield return (Position + index, column, id);
        }
    }

    private void CopyColumns(ElementBuilder table, Element template, List<Element> constraints, ExpansionContext context)
    {
        foreach (var (position, column, id) in PlaceColumns(table, [.. template.Children.Where(child => child.Id.Kind == ColumnKind.KindId).OrderBy(child => child.Get(ColumnKind.Position))], context))
        {
            var isInKey = constraints.Exists(child => child.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey && child.Get(ConstraintKind.Columns).Any(key => key.Name.Name == column.Id.Name.Name));
            var copy = new ElementBuilder(id) { Origin = table.Origin }
                .Set(ColumnKind.Position, position)
                .Set(ColumnKind.Type, column.Get(ColumnKind.Type) ?? "text")
                .Set(ColumnKind.Collation, column.Get(ColumnKind.Collation))
                .Set(ColumnKind.IsNotNull, column.Get(ColumnKind.IsNotNull) || isInKey)
                .Set(ColumnKind.NotNullName, column.Get(ColumnKind.NotNullName));
            if (Parts.HasFlag(Part.Defaults))
            {
                // Both tables then use the sequence of a serial column.
                copy.Set(ColumnKind.Default, column.Get(ColumnKind.Default))
                    .Set(ColumnKind.SerialColumn, column.Get(ColumnKind.SerialType) is null ? column.Get(ColumnKind.SerialColumn) : column.Id.Name.ToString());
            }

            if (Parts.HasFlag(Part.Generated) && column.Get(ColumnKind.Generated) is { } generated)
            {
                copy.Set(ColumnKind.Generated, WithoutTable(generated, template.Id.Name)).Set(ColumnKind.IsVirtual, column.Get(ColumnKind.IsVirtual));
            }

            if (Parts.HasFlag(Part.Identity))
            {
                copy.Set(ColumnKind.Identity, column.Get(ColumnKind.Identity)).Set(ColumnKind.IdentityOptions, column.Get(ColumnKind.IdentityOptions));
            }

            if (Parts.HasFlag(Part.Storage))
            {
                copy.Set(ColumnKind.Storage, column.Get(ColumnKind.Storage));
            }

            if (Parts.HasFlag(Part.Compression))
            {
                copy.Set(ColumnKind.Compression, column.Get(ColumnKind.Compression));
            }

            table.AddChild(copy);
            if (Parts.HasFlag(Part.Comments))
            {
                context.CopyComment(template, column.Id, id);
            }
        }
    }

    private void CopyCheck(ElementBuilder table, Element template, Element check, ExpansionContext context)
    {
        // It keeps its name, even when PostgreSQL chose it for the other table.
        var id = ConstraintKind.IdOf(table.Id.Name, check.Id.Name.Name);
        if (table.HasChild(id))
        {
            context.Diagnostics.Add(new(ConstraintBinder.RepeatedName, table.Origin, ConstraintMessages.PGDT1027(table.Id, id.Name.Name)));
            return;
        }

        table.AddChild(new ElementBuilder(id) { Origin = table.Origin }
            .Set(ConstraintKind.Type, ConstraintKind.Check)
            .Set(ConstraintKind.Expression, WithoutTable(check.Get(ConstraintKind.Expression)!, check.Id.Name.Qualifier!))
            .Set(ConstraintKind.IsNoInherit, check.Get(ConstraintKind.IsNoInherit))
            .Set(ConstraintKind.IsNotEnforced, check.Get(ConstraintKind.IsNotEnforced)));
        if (Parts.HasFlag(Part.Comments) && template.Children.Contains(check))
        {
            context.CopyComment(template, check.Id, id);
        }
    }

    private void CopyIndex(ElementBuilder table, Element template, Element index, string name, ExpansionContext context)
    {
        var id = new ElementId(index.Id.Kind, table.Id.Name.Append(name));
        var copy = index.ToBuilder().WithId(id);
        copy.Origin = table.Origin;
        ScriptPlaces.Forget(copy);
        copy.IsNameGenerated = true;
        copy.Comment = null;
        copy.Set(ConstraintKind.Columns, ConstraintKind.ColumnsOf(table.Id.Name, index.Get(ConstraintKind.Columns).Select(column => column.Name.Name)))
            .Set(IndexDefinition.Keys, [.. IndexDefinition.KeysOf(index).Select(key => (key with
            {
                Expression = key.Expression is null ? null : WithoutTable(key.Expression, index.Id.Name.Qualifier!),

                // PostgreSQL forgets it.
                Collation = key.Collation is "\"default\"" or "pg_catalog.\"default\"" ? null : key.Collation,
            }).ToValue())])
            .Set(IndexDefinition.IsReplicaIdentity, false)
            .Set(IndexDefinition.Predicate, index.Get(IndexDefinition.Predicate) is { } predicate ? WithoutTable(predicate, index.Id.Name.Qualifier!) : null);
        table.AddChild(copy);
        if (Parts.HasFlag(Part.Comments) && index.Id.Kind == IndexKind.KindId && template.Children.Contains(index))
        {
            context.CopyComment(template, index.Id, id);
        }
    }

    /// <summary>An expression can say <c>b.x</c>, which means nothing in the copy.</summary>
    internal static string WithoutTable(string sql, QualifiedName template)
    {
        if (SqlTree.ParseNode(sql) is not { } root)
        {
            return sql;
        }

        var next = new Stack<IMessage>([root]);
        while (next.TryPop(out var node))
        {
            if (node is ColumnRef { Fields: { Count: > 1 } fields } && fields[^2].String?.Sval == template.Name)
            {
                var name = fields[^1];
                fields.Clear();
                fields.Add(name);
                continue;
            }

            foreach (var field in node.Descriptor.Fields.InFieldNumberOrder())
            {
                switch (field.Accessor.GetValue(node))
                {
                    case IMessage message:
                        next.Push(message);
                        break;
                    case System.Collections.IList list:
                        foreach (var item in list.OfType<IMessage>())
                        {
                            next.Push(item);
                        }

                        break;
                }
            }
        }

        return PostgresSqlParser.Instance.Deparse(root);
    }
}
