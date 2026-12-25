using System.Globalization;
using System.Text.Json;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;

namespace PGDT.Deployment;

/// <summary>Says what a deployment will do, for people or for programs.</summary>
public sealed class DeploymentReport(IMessageCatalog catalog, CultureInfo culture, ScriptContent content, PreparedDeployment deployment)
{
    /// <summary>The version of <see cref="ToJson"/>. It changes when a reader of the previous version would be wrong.</summary>
    public const int JsonSchemaVersion = 1;

    private readonly ReportRenderer _renderer = new(catalog, culture);

    private DeploymentPlan Plan => deployment.Plan;

    private int StepCount => content.PreDeploymentScripts.Length + Plan.Operations.Length + content.PostDeploymentScripts.Length;

    private Message[] Sides => [DeploymentMessages.PlanReportSource(content.Source.Description), DeploymentMessages.PlanReportTarget(content.Target.Description)];

    /// <summary>For a terminal.</summary>
    public string ToText() => _renderer.ToText(Sides, Summary(), Sections());

    /// <summary>For a comment on a pull request or a report of a build.</summary>
    public string ToMarkdown() => _renderer.ToMarkdown(DeploymentMessages.PlanReportTitle(), Sides, Summary(), Sections());

    /// <summary>For programs: <c>docs/schemas/report.schema.json</c>. Only the texts depend on the culture.</summary>
    public string ToJson() => ReportRenderer.ToJson(writer =>
    {
        writer.WriteNumber("schemaVersion", JsonSchemaVersion);
        ReportRenderer.WriteSide(writer, "source", content.Source);
        ReportRenderer.WriteSide(writer, "target", content.Target);
        writer.WriteStartObject("summary");
        writer.WriteNumber("steps", StepCount);
        writer.WriteNumber("create", Count(OperationKind.Create));
        writer.WriteNumber("alter", Count(OperationKind.Alter));
        writer.WriteNumber("replace", Count(OperationKind.Replace));
        writer.WriteNumber("rename", Count(OperationKind.Rename));
        writer.WriteNumber("drop", Count(OperationKind.Drop));
        writer.WriteNumber("dataLoss", Plan.Operations.Count(operation => operation.DataLoss is not null));
        writer.WriteNumber("nonTransactional", Plan.Operations.Count(operation => operation.NonTransactional));
        writer.WriteNumber("exclusiveLock", Plan.Operations.Count(operation => operation.RequiresExclusiveLock));
        writer.WriteNumber("kept", Plan.Kept.Length);
        writer.WriteEndObject();

        writer.WriteStartArray("steps");
        foreach (var step in Steps())
        {
            writer.WriteStartObject();
            writer.WriteNumber("number", step.Number);
            writer.WriteString("type", JsonNamingPolicy.CamelCase.ConvertName(step.Kind.ToString()));
            _renderer.WriteMessage(writer, step.Description);
            if (step.Operation is { } operation)
            {
                writer.WriteString("operation", JsonNamingPolicy.CamelCase.ConvertName(operation.Kind.ToString()));
                writer.WriteString("element", operation.Element.ToString());
                writer.WriteString("sql", operation.Sql);
                writer.WriteBoolean("nonTransactional", operation.NonTransactional);
                writer.WriteBoolean("committedFirst", operation.Phase == OperationPhase.First);
                writer.WriteBoolean("exclusiveLock", operation.RequiresExclusiveLock);
                WriteOptional("reason", operation.Reason);
                WriteOptional("dataLoss", operation.DataLoss);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("kept");
        foreach (var item in Plan.Kept)
        {
            writer.WriteStartObject();
            writer.WriteString("element", item.Difference.Id.ToString());
            _renderer.WriteMessage(writer, item.Description);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("risks");
        foreach (var (difference, risk) in Risks())
        {
            writer.WriteStartObject();
            writer.WriteString("kind", JsonNamingPolicy.CamelCase.ConvertName(risk.Kind.ToString()));
            writer.WriteString("element", difference.Difference.Id.ToString());
            _renderer.WriteMessage(writer, risk.Description);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("checks");
        foreach (var check in deployment.Checks)
        {
            writer.WriteStartObject();
            _renderer.WriteMessage(writer, check.Description);
            writer.WriteBoolean("passed", check.Diagnostics.IsEmpty);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("diagnostics");
        foreach (var diagnostic in deployment.Diagnostics)
        {
            writer.WriteStartObject();
            writer.WriteString("code", diagnostic.Code);
            writer.WriteString("severity", JsonNamingPolicy.CamelCase.ConvertName(diagnostic.Severity.ToString()));
            _renderer.WriteMessage(writer, diagnostic.Message);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        void WriteOptional(string name, Message? message)
        {
            if (message is not null)
            {
                writer.WriteStartObject(name);
                _renderer.WriteMessage(writer, message);
                writer.WriteEndObject();
            }
        }
    });

    private int Count(OperationKind kind) => Plan.Operations.Count(operation => operation.Kind == kind);

    private IEnumerable<Message> Summary()
    {
        yield return StepCount == 0
            ? DeploymentMessages.PlanReportNothing()
            : DeploymentMessages.PlanReportSummary(StepCount, Count(OperationKind.Create), Count(OperationKind.Alter), Count(OperationKind.Replace), Count(OperationKind.Rename), Count(OperationKind.Drop));
        if (deployment.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            yield return DeploymentMessages.PlanReportImpossible();
        }
    }

    private IEnumerable<(int Number, ScriptStepKind Kind, Message Description, Operation? Operation)> Steps() =>
        Plan.Operations.Take(Plan.FirstCount).Select(operation => (ScriptStepKind.Operation, operation.Description, (Operation?)operation))
            .Concat(content.PreDeploymentScripts.Select(file => (ScriptStepKind.PreDeployment, DeploymentMessages.StepPreDeployment(file.Path), (Operation?)null)))
            .Concat(Plan.Operations.Skip(Plan.FirstCount).Select(operation => (ScriptStepKind.Operation, operation.Description, (Operation?)operation)))
            .Concat(content.PostDeploymentScripts.Select(file => (ScriptStepKind.PostDeployment, DeploymentMessages.StepPostDeployment(file.Path), (Operation?)null)))
            .Select((step, index) => (index + 1, step.Item1, step.Item2, step.Item3));

    private IEnumerable<(ReportedDifference Difference, DifferenceRisk Risk)> Risks()
    {
        return Plan.Comparison.Differences.Except(Plan.Kept).SelectMany(Of);

        static IEnumerable<(ReportedDifference, DifferenceRisk)> Of(ReportedDifference difference) =>
            difference.Risks.Select(risk => (difference, risk)).Concat(difference.Children.SelectMany(Of));
    }

    private IEnumerable<ReportSection> Sections()
    {
        ReportSection[] sections =
        [
            new(DeploymentMessages.PlanReportSteps(), Steps().Select(step => new ReportItem(
                string.Create(CultureInfo.InvariantCulture, $"{step.Number}. "), step.Description, [.. Details(step.Operation)]))),
            new(DeploymentMessages.PlanReportKept(), Plan.Kept.Select(item => new ReportItem(item.Description))),
            new(DeploymentMessages.PlanReportRisks(), Risks().Select(item => new ReportItem(item.Risk.Description))),
            new(DeploymentMessages.PlanReportChecks(), deployment.Checks.Select(check => new ReportItem(
                check.Diagnostics.IsEmpty ? DeploymentMessages.PlanReportPassed(check.Description) : DeploymentMessages.PlanReportFailed(check.Description)))),
            new(DeploymentMessages.PlanReportProblems(), deployment.Diagnostics.Select(diagnostic => new ReportItem(DeploymentMessages.PlanReportProblem(diagnostic.Code, diagnostic.Message)))),
        ];
        return sections.Where(section => section.Items.Any());

        static IEnumerable<ReportItem> Details(Operation? operation)
        {
            Message?[] details = operation is null ? [] :
            [
                operation.Reason,
                operation.DataLoss,
                operation.Phase == OperationPhase.First ? DeploymentMessages.PlanReportFirst() : null,
                operation.NonTransactional ? DeploymentMessages.PlanReportNonTransactional() : null,
                operation.RequiresExclusiveLock ? DeploymentMessages.PlanReportExclusiveLock() : null,
            ];
            return details.OfType<Message>().Select(detail => new ReportItem(detail));
        }
    }
}
