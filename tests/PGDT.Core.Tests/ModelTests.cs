using System.Text;
using System.Text.Json;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.TestKit.ToyKinds;

namespace PGDT.Core.Tests;

[UnitTest]
public class ModelTests
{
    [Fact]
    public void Elements_are_found_by_id_kind_and_parent()
    {
        var model = ToyProject.Compile("CREATE TABLE b (y int, x int); CREATE TABLE a (z int)");
        var table = Toy.Table("public", "b");
        var column = Toy.Column(table, "x");

        model.Find(column)!.Get(ToyColumnKind.Position).Should().Be(2);
        model.ParentOf(column)!.Id.Should().Be(table);
        model.TopLevelOf(column).Should().Be(table);
        model.Find(Toy.Table("b")).Should().BeNull();
        model.OfKind(ToyColumnKind.KindId).Select(element => element.Id.Name.Name).Should().Equal("z", "x", "y");
    }

    [Fact]
    public void The_order_of_scripts_and_statements_does_not_change_a_model()
    {
        string[] scripts =
        [
            "COMMENT ON COLUMN app.b.x IS 'é'", "CREATE TABLE app.a (x serial, y int REFERENCES app.b)", "CREATE TABLE app.b (x int)",
            "ALTER TABLE app.a OWNER TO alice",
        ];

        var model = ToyProject.Compile(scripts);
        var reversed = ToyProject.Compile([.. scripts.Reverse()]);

        reversed.Should().Be(model);
        reversed.GetHashCode().Should().Be(model.GetHashCode());
        model.Find(Toy.Column(Toy.Table("app", "b"), "x"))!.Comment.Should().Be("é");
        ToyProject.Compile(scripts[1..]).Should().NotBe(model);
    }

    [Fact]
    public void Two_elements_cannot_have_the_same_id()
    {
        var builder = new ModelBuilder();
        var column = Toy.Column(Toy.Table("a"), "x");
        builder.Element(Toy.Table("a")).Child(column);
        builder.Element(column);

        builder.Invoking(it => it.Build()).Should().Throw<InvalidOperationException>().WithMessage("*toy-column:a.x*");
    }

    [Fact]
    public void Json_is_the_same_whatever_the_ambient_culture() =>
        AmbientCulture.ForEach(() => Convert.ToBase64String(ModelJson.Serialize(Sample())))
            .Distinct().Should().ContainSingle();

    [Fact]
    public void Json_is_readable_and_stable() => Snapshot.Json(Encoding.UTF8.GetString(ModelJson.Serialize(Sample())));

    [Fact]
    public void A_model_survives_a_round_trip_through_json()
    {
        var model = Sample();
        var json = ModelJson.Serialize(model);

        var copy = ModelJson.Deserialize(json);

        copy.Should().Be(model);
        ModelJson.Serialize(copy).Should().Equal(json);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "formatVersion": 2, "elements": [], "dependencies": [] }""")]
    [InlineData("""{ "formatVersion": 1, "elements": [{ "id": "orders" }], "dependencies": [] }""")]
    [InlineData("""{ "formatVersion": 1, "elements": [{ "id": "t:a" }, { "id": "t:a" }], "dependencies": [] }""")]
    [InlineData("""{ "formatVersion": 1, "elements": [{ "id": "t:a", "properties": { "x": null } }], "dependencies": [] }""")]
    [InlineData("""{ "formatVersion": 1, "elements": [], "dependencies": [{ "dependent": "t:a", "dependsOn": "t:b", "kind": "x" }] }""")]
    [InlineData("[")]
    public void Json_that_is_not_a_model_is_refused(string json)
    {
        var read = () => ModelJson.Deserialize(Encoding.UTF8.GetBytes(json));

        read.Should().Throw<JsonException>();
    }

    [Fact]
    public void Deep_values_survive_a_round_trip()
    {
        PropertyValue value = new PropertyValue.Flag(true);
        for (var depth = 0; depth < 200; depth++)
        {
            value = new PropertyValue.List([value]);
        }

        var builder = new ModelBuilder();
        builder.Element(ElementId.Parse("t:a")).SetValue("deep", value);
        var model = builder.Build();

        ModelJson.Deserialize(ModelJson.Serialize(model)).Should().Be(model);
    }

    [Fact]
    public void What_uses_an_implicit_element_comes_after_the_element_that_brings_it()
    {
        var (table, sequence, function) = (ElementId.Parse("table:t"), ElementId.Parse("sequence:t_id_seq"), ElementId.Parse("function:f()"));
        var builder = new ModelBuilder();
        var column = builder.Element(table).Child(ElementId.Parse("column:t.id"));
        builder.Element(sequence).ImpliedBy = column.Id;
        builder.Element(function);
        var model = builder.Add(new(function, sequence)).Build();

        model.CreationOrder().Order.Should().Equal(table, sequence, function);
        model.Dependencies.AllDependentsOf([column.Id]).Should().Equal(function, sequence);
    }

    [Fact]
    public void Merging_keeps_the_first_value_and_tells_the_conflicts()
    {
        var builder = new ElementBuilder(Toy.Table("a")) { Comment = "one" }.Set(ToyOwnerFacet.Owner, "alice");
        var other = new ElementBuilder(Toy.Table("a")) { Comment = "two" }.Set(ToyOwnerFacet.Owner, "bob").Set(ToyTableKind.IsUnlogged, true);

        builder.Merge(other.Build()).Should().Equal("comment", "owner");
        builder.Get(ToyOwnerFacet.Owner).Should().Be("alice");
        builder.Get(ToyTableKind.IsUnlogged).Should().BeTrue();
        builder.Merge(other.Build()).Should().HaveCount(2);
    }

    [Fact]
    public void A_property_with_its_default_value_is_not_stored()
    {
        var element = new ElementBuilder(Toy.Table("a")).Set(ToyTableKind.IsUnlogged, true).Set(ToyTableKind.IsUnlogged, false).Build();

        element.Values.Should().BeEmpty();
    }

    private static Model Sample()
    {
        var model = ToyProject.Analyze(new ProjectOptions { SearchPath = ["app"] }, """
            CREATE UNLOGGED TABLE "É t" (id serial NOT NULL, i numeric(10, 2) DEFAULT f(1), parent int REFERENCES app.b);
            COMMENT ON TABLE "É t" IS '<a> "b" 😀';
            CREATE TABLE b (x int);
            CREATE FUNCTION f(a int) RETURNS int LANGUAGE sql AS 'SELECT 1';
            """).Model.ToBuilder();

        // What toy kinds do not use.
        var provided = model.Element(ElementId.Parse("other:x"));
        provided.Provider = new(ElementProviderKind.CatalogPack, "postgresql-18");
        provided.SetValue("map", new PropertyValue.Map([new("b", new PropertyValue.Number(-1)), new("a", new PropertyValue.List([new PropertyValue.Flag(false)]))]));
        model.Element(ElementId.Parse("other:y")).Provider = new(ElementProviderKind.Reference, "Shell");
        return model.Build();
    }
}
