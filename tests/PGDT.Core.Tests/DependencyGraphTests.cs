using PGDT.Core.Modeling;

namespace PGDT.Core.Tests;

[UnitTest]
public class DependencyGraphTests
{
    [Fact]
    public void Elements_come_after_what_they_need_and_otherwise_by_id()
    {
        var order = Graph("a>c", "c>d", "b>d").Order(Ids("abcde"));

        Names(order.Order).Should().Be("dbcae");
        order.Broken.Should().BeEmpty();
        order.Cycles.Should().BeEmpty();
    }

    [Fact]
    public void The_order_does_not_depend_on_the_insertion_order()
    {
        var random = new Random(1);
        var edges = Enumerable.Range(0, 300).Select(_ => (random.Next(100), random.Next(100))).ToArray();
        var ids = Enumerable.Range(0, 100).Select(index => ElementId.Parse($"t:n{index}")).ToArray();
        var results = Enumerable.Range(0, 20).Select(_ =>
        {
            random.Shuffle(edges);
            random.Shuffle(ids);
            var order = new DependencyGraph(edges.Select(edge => new Dependency(
                ElementId.Parse($"t:n{edge.Item1}"), ElementId.Parse($"t:n{edge.Item2}"), IsBreakable: edge.Item1 % 3 == 0))).Order(ids);
            return string.Join(' ', order.Order) + string.Join(' ', order.Broken) + string.Join('|', order.Cycles.Select(cycle => string.Join(' ', cycle)));
        });

        results.Distinct().Should().ContainSingle();
    }

    [Fact]
    public void A_cycle_is_reported_with_its_members()
    {
        var order = Graph("a>b", "b>c", "c>a", "d>a", "e>e").Order(Ids("abcde"));

        order.Cycles.Select(cycle => Names(cycle)).Should().Equal("abc");
        order.Order.Should().HaveCount(5);
    }

    [Fact]
    public void All_the_cycles_of_a_group_are_reported() =>
        Graph("a>b", "b>a", "b>c", "c>b", "c>d", "d>a").Order(Ids("abcd")).Cycles.Select(cycle => Names(cycle)).Should().Equal("ab", "abcd", "bc");

    [Fact]
    public void As_few_dependencies_as_possible_are_broken()
    {
        var order = Graph("a~b", "b>c", "c~a", "d~c", "e?d").Order(Ids("abcde"));

        Names(order.Order).Should().Be("acbde");
        order.Broken.Select(dependency => dependency.ToString()).Should().Equal("t:a -> t:b");
    }

    [Theory]
    [InlineData("random")]
    [InlineData("chain")]
    [InlineData("hub")]
    public void Many_cycles_do_not_take_long(string shape)
    {
        const int Count = 10_000;
        var ids = Enumerable.Range(0, Count).Select(index => new ElementId("t", new($"n{index}"))).ToArray();
        var random = new Random(1);
        var graph = new DependencyGraph(Enumerable.Range(0, Count).SelectMany(IEnumerable<(int, int)> (index) => shape switch
        {
            "chain" => index == 0 ? [] : [(index, index - 1), (index - 1, index)],
            "hub" => index == 0 ? [] : [(index, 0), (0, index)],
            _ => [.. Enumerable.Range(0, 3).Select(_ => (index, random.Next(Count)))],
        }).Select(edge => new Dependency(ids[edge.Item1], ids[edge.Item2], IsBreakable: true)));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        graph.Order(ids).Order.Should().HaveCount(Count);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData(6, 5_000)]
    [InlineData(400, 10)]
    public void Only_what_is_in_a_cycle_is_broken(int size, int graphs)
    {
        var random = new Random(1);
        for (var graph = 0; graph < graphs; graph++)
        {
            var count = random.Next(size / 2, size + 1);
            var ids = Enumerable.Range(0, count).Select(index => new ElementId("t", new($"n{index}"))).ToArray();
            var dependencies = Enumerable.Range(0, random.Next(count * 3)).Select(_ => random.Next(3) switch
            {
                0 => new Dependency(ids[random.Next(count)], ids[random.Next(count)], DependencyKind.Soft),
                1 => new Dependency(ids[random.Next(count)], ids[random.Next(count)], IsBreakable: true),
                _ => new Dependency(ids[random.Next(count)], ids[random.Next(count)]),
            }).ToArray();
            var all = new DependencyGraph(dependencies);
            var strong = new DependencyGraph(dependencies.Where(dependency => dependency.Kind != DependencyKind.Soft));
            var hard = new DependencyGraph(dependencies.Where(dependency => dependency.Kind != DependencyKind.Soft && !dependency.IsBreakable));

            var order = all.Order(ids);

            order.Order.ToHashSet().SetEquals(ids).Should().BeTrue();
            foreach (var broken in order.Broken)
            {
                // A dependency is in a cycle of its strength when what it needs comes back to it.
                var level = broken.Kind == DependencyKind.Soft ? all : broken.IsBreakable ? strong : hard;
                Reaches(level, broken.DependsOn, broken.Dependent).Should().BeTrue($"{broken} is broken");
            }

            order.Cycles.IsEmpty.Should().Be(!hard.Dependencies.Any(dependency =>
                !dependency.Dependent.Equals(dependency.DependsOn) && Reaches(hard, dependency.DependsOn, dependency.Dependent)));
        }

        static bool Reaches(DependencyGraph graph, ElementId from, ElementId to)
        {
            var seen = new HashSet<ElementId> { from };
            var pending = new Queue<ElementId>(seen);
            while (pending.TryDequeue(out var id))
            {
                foreach (var next in graph.DependenciesOf(id).Select(dependency => dependency.DependsOn).Where(seen.Add))
                {
                    pending.Enqueue(next);
                }
            }

            return seen.Contains(to);
        }
    }

    [Fact]
    public void Of_the_same_dependency_the_one_with_a_place_is_kept()
    {
        var location = new SourceLocation("a.sql", default, default);
        var dependency = new Dependency(Ids("a")[0], Ids("b")[0]);

        new DependencyGraph([dependency, dependency with { Location = location }]).Dependencies.Should().ContainSingle().Which.Location.Should().Be(location);
    }

    [Fact]
    public void A_cycle_is_broken_where_that_is_possible()
    {
        var order = Graph("a>b", "b?a", "c>d", "d~c", "d?c").Order(Ids("abcd"));

        order.Cycles.Should().BeEmpty();
        Names(order.Order).Should().Be("badc");
        order.Broken.Select(dependency => dependency.ToString()).Should().Equal("t:b -> t:a", "t:d -> t:c", "t:d -> t:c");
    }

    [Fact]
    public void A_dependency_that_can_be_broken_is_respected_outside_cycles() =>
        Names(Graph("a?b", "b~c").Order(Ids("abc")).Order).Should().Be("cba");

    [Fact]
    public void Long_chains_are_supported()
    {
        const int Count = 100_000;
        var ids = Enumerable.Range(0, Count).Select(index => new ElementId("t", new($"n{index}"))).ToArray();
        var graph = new DependencyGraph(Enumerable.Range(0, Count).Select(index =>
            new Dependency(ids[index], ids[(index + 1) % Count], IsBreakable: index == Count - 1)));

        var order = graph.Order(ids);

        order.Broken.Should().ContainSingle();
        order.Order[0].Should().Be(ids[^1]);
        graph.AllDependentsOf([ids[0]]).Should().HaveCount(Count);
    }

    [Fact]
    public void Dependents_are_found_through_other_elements_but_not_through_soft_dependencies()
    {
        var graph = Graph("a>b", "b?c", "d~c", "e>d");

        Names(graph.AllDependentsOf(Ids("c"))).Should().Be("ab");
        Names(graph.DependentsOf(Ids("c")[0]).Select(dependency => dependency.Dependent)).Should().Be("bd");
        Names(graph.DependenciesOf(Ids("a")[0]).Select(dependency => dependency.DependsOn)).Should().Be("b");
    }

    // "a>b": a needs b. "?": the dependency can be broken. "~": it is soft.
    private static DependencyGraph Graph(params string[] edges) => new(edges.Select(edge => new Dependency(
        Ids(edge[..1])[0], Ids(edge[2..])[0], edge[1] == '~' ? DependencyKind.Soft : DependencyKind.Normal, IsBreakable: edge[1] == '?')));

    private static ElementId[] Ids(string names) => [.. names.Select(name => new ElementId("t", new(name.ToString())))];

    private static string Names(IEnumerable<ElementId> ids) => string.Concat(ids.Select(id => id.Name));
}
