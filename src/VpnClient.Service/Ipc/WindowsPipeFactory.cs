using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace VpnClient.Service.Ipc;

[SupportedOSPlatform("windows")]
public static class WindowsPipeFactory
{
    private const uint PipeAccessDuplex = 0x00000003;
    private const uint PipeAccessOutbound = 0x00000002;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeReadModeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const uint PipeRejectRemoteClients = 0x00000008;
    private const uint MaxPipeInstances = 16;

    public static NamedPipeServerStream Create(string pipeName, PipeDirection direction, PipeSecurity pipeSecurity, int inBufferSize, int outBufferSize)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentNullException.ThrowIfNull(pipeSecurity);
        ArgumentOutOfRangeException.ThrowIfNegative(inBufferSize);
        ArgumentOutOfRangeException.ThrowIfNegative(outBufferSize);

        var securityDescriptor = pipeSecurity.GetSecurityDescriptorBinaryForm();
        var pinnedDescriptor = GCHandle.Alloc(securityDescriptor, GCHandleType.Pinned);
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = pinnedDescriptor.AddrOfPinnedObject(),
                InheritHandle = false,
            };

            var fullPipeName = @"\\.\pipe\" + pipeName;
            var openMode = (direction == PipeDirection.Out ? PipeAccessOutbound : PipeAccessDuplex) | FileFlagOverlapped;
            var pipeMode = PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients;
            var rawHandle = CreateNamedPipe(
                fullPipeName,
                openMode,
                pipeMode,
                MaxPipeInstances,
                checked((uint)outBufferSize),
                checked((uint)inBufferSize),
                defaultTimeout: 0,
                ref attributes);

            var safeHandle = new SafePipeHandle(rawHandle, ownsHandle: true);
            if (safeHandle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                safeHandle.Dispose();
                throw new IOException("CreateNamedPipe failed.", innerException: new global::System.ComponentModel.Win32Exception(error));
            }

            return new NamedPipeServerStream(direction, isAsync: true, isConnected: false, safeHandle);
        }
        finally
        {
            if (pinnedDescriptor.IsAllocated)
            {
                pinnedDescriptor.Free();
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool InheritHandle;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateNamedPipe(
        string pipeName,
        uint openMode,
        uint pipeMode,
        uint maxInstances,
        uint outBufferSize,
        uint inBufferSize,
        uint defaultTimeout,
        ref SecurityAttributes securityAttributes);
}
