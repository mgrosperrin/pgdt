using System.Runtime.InteropServices;

namespace PGDT.VisualStudio.IntegrationTests;

/// <summary>Visual Studio refuses calls while it is busy: this makes the thread try again.</summary>
internal sealed class MessageFilter : IOleMessageFilter
{
    public static void Register() => Marshal.ThrowExceptionForHR(CoRegisterMessageFilter(new MessageFilter(), out _));

    int IOleMessageFilter.HandleInComingCall(int type, IntPtr caller, int ticks, IntPtr info) => 0;

    int IOleMessageFilter.RetryRejectedCall(IntPtr callee, int ticks, int type) => ticks < 40_000 ? 200 : -1;

    int IOleMessageFilter.MessagePending(IntPtr callee, int ticks, int type) => 2;

    [DllImport("ole32.dll")]
    private static extern int CoRegisterMessageFilter(IOleMessageFilter filter, out IOleMessageFilter old);
}

[ComImport]
[Guid("00000016-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleMessageFilter
{
    [PreserveSig]
    int HandleInComingCall(int type, IntPtr caller, int ticks, IntPtr info);

    [PreserveSig]
    int RetryRejectedCall(IntPtr callee, int ticks, int type);

    [PreserveSig]
    int MessagePending(IntPtr callee, int ticks, int type);
}
