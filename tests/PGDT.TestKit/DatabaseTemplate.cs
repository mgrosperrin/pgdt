namespace PGDT.TestKit;

/// <summary>
/// Content that several tests start from. It is built once per server, then cloned for each test, which is much
/// faster than running the script every time.
/// </summary>
/// <param name="Name">Identifies the template: the same name must always mean the same script.</param>
/// <param name="Script">The SQL that fills the template.</param>
public sealed record DatabaseTemplate(string Name, string Script);
