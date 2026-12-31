using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace PGDT.VisualStudio.Database;

/// <summary>
/// The Credential Manager of Windows, where a person can see and delete what we keep. The storage service of Visual Studio
/// keeps passwords elsewhere, where nobody finds them.
/// </summary>
internal sealed class PasswordSafe : ITextStore
{
    private const int Generic = 1;
    private const int LocalMachine = 2;
    private const int NotFound = 1168;

    public string? Get(string key)
    {
        if (!CredRead(TargetOf(key), Generic, 0, out var found))
        {
            return Marshal.GetLastWin32Error() is var error && error == NotFound ? null : throw new Win32Exception(error);
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(found);
            return credential.BlobSize == 0 ? "" : Marshal.PtrToStringUni(credential.Blob, credential.BlobSize / sizeof(char));
        }
        finally
        {
            CredFree(found);
        }
    }

    public void Set(string key, string value)
    {
        var (blob, size) = (Marshal.StringToCoTaskMemUni(value), Encoding.Unicode.GetByteCount(value));
        try
        {
            // This user, on this machine only.
            var credential = new Credential { Type = Generic, Target = TargetOf(key), BlobSize = size, Blob = blob, Persist = LocalMachine, User = "PGDT" };
            if (!CredWrite(ref credential, 0))
            {
                throw new Win32Exception();
            }
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUnicode(blob);
        }
    }

    public void Remove(string key)
    {
        if (!CredDelete(TargetOf(key), Generic, 0) && Marshal.GetLastWin32Error() is var error && error != NotFound)
        {
            throw new Win32Exception(error);
        }
    }

    /// <summary>What a person sees in the Credential Manager.</summary>
    internal static string TargetOf(string key) => "PGDT:" + key;

#pragma warning disable SYSLIB1054 // .NET Framework has no LibraryImport.
    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CredFree(IntPtr credential);
#pragma warning restore SYSLIB1054

    /// <summary>CREDENTIALW of Windows.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string Target;
        public string? Comment;
        public long LastWritten;
        public int BlobSize;
        public IntPtr Blob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string User;
    }
}
