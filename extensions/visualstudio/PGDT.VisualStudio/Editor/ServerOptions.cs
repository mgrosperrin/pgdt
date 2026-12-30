using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;

namespace PGDT.VisualStudio.Editor;

/// <summary>What the Output window has of the messages of the language server.</summary>
[TypeConverter(typeof(LocalizedEnumConverter))]
public enum ServerLogLevel
{
    /// <summary>What a person should read, such as the places to look at after a rename.</summary>
    Messages,

    /// <summary>What the server does too, to look for a problem.</summary>
    Everything,
}

/// <summary>The page of Tools, Options.</summary>
[Guid("b7e0f0c5-7f0c-4a55-9d3e-0c1f4f0b6f11")]
public sealed class ServerOptions : DialogPage
{
    /// <summary>Another language server than the one of the extension, for someone who works on PGDT.</summary>
    [LocalizedCategory(nameof(Texts.LanguageServer))]
    [LocalizedDisplayName(nameof(Texts.ServerPath))]
    [LocalizedDescription(nameof(Texts.ServerPathDescription))]
    [DefaultValue("")]
    public string ServerPath { get; set; } = "";

    /// <summary>What the Output window has.</summary>
    [LocalizedCategory(nameof(Texts.LanguageServer))]
    [LocalizedDisplayName(nameof(Texts.ServerLog))]
    [LocalizedDescription(nameof(Texts.ServerLogDescription))]
    [DefaultValue(ServerLogLevel.Messages)]
    public ServerLogLevel ServerLog { get; set; }
}
