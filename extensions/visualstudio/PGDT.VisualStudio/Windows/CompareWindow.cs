using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using PGDT.VisualStudio.Database;

namespace PGDT.VisualStudio.Windows;

/// <summary>The tool window Schema Compare. There can be many.</summary>
[Guid("3b1f6d0a-52a6-4d8e-8c53-5c5a0a4b8f27")]
public sealed class CompareWindow : ToolWindowPane
{
    private readonly CompareView _view;

    /// <summary>Visual Studio makes it.</summary>
    public CompareWindow()
        : base(null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Caption = Texts.Get("SchemaCompare");
        Content = _view = new CompareView(DatabaseServices.Instance);
    }

    internal CompareModel Model => _view.Model;

    /// <inheritdoc />
    protected override void OnClose()
    {
        Model.Close();
        base.OnClose();
    }
}
