using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace VpnClient.Service.System;

public sealed record KillSwitchContext
{
    public IReadOnlyList<IPAddress> VpnServerAddresses { get; init; } = [];

    public IReadOnlyList<IPAddress> TunnelAddresses { get; init; } = [];

    public string AdapterName { get; init; } = "VpnClient";
}

public interface IKillSwitchManager
{
    Task SetEnabledAsync(bool enabled, KillSwitchContext context, CancellationToken cancellationToken = default);
}

[SupportedOSPlatform("windows")]
public sealed class WfpKillSwitch : IKillSwitchManager, IDisposable
{
    private const uint RpcAuthnWinNt = 10;
    private const uint ErrorSuccess = 0;
    private const uint FwpEAlreadyExists = 0x80320009;
    private const uint FwpEFilterNotFound = 0x80320003;
    private const uint FwpENotFound = 0x80320008;
    private const uint FwpEmpty = 0;
    private const uint FwpUint32 = 3;
    private const uint FwpUint64 = 4;
    private const uint FwpByteArray16 = 11;
    private const uint FwpMatchEqual = 0;
    private const uint FwpMatchFlagsAllSet = 6;
    private const uint FwpActionBlock = 0x00000001 | 0x00001000;
    private const uint FwpActionPermit = 0x00000002 | 0x00001000;
    private const uint FwpConditionFlagLoopback = 0x00000001;

    private const uint FilterFlagPersistent = 0x00000001;

    private static readonly Guid SubLayerKey = new("7C6F7C9A-88B3-4E67-A05F-5DF93B8D743B");
    private static readonly Guid LayerOutboundIpPacketV4 = new("1E5C9FAE-8A84-4135-A331-950B54229ECD");
    private static readonly Guid LayerOutboundIpPacketV6 = new("A3B3AB6B-3564-488C-9117-F34E82142763");
    private static readonly Guid ConditionIpLocalAddress = new("D9EE00DE-C1EF-4617-BFE3-FFD8F5A08957");
    private static readonly Guid ConditionIpRemoteAddress = new("B235AE9A-1D64-49B8-A44C-5FF3D9095045");
    private static readonly Guid ConditionFlags = new("632CE23B-5167-435C-86D7-E903684AA80C");

    private static readonly IReadOnlyList<IPAddress> LoopbackAddresses =
    [
        IPAddress.Parse("127.0.0.1"),
        IPAddress.IPv6Loopback,
    ];

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task SetEnabledAsync(bool enabled, KillSwitchContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() => Apply(enabled, context), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void Apply(bool enabled, KillSwitchContext context)
    {
        var engine = OpenEngine();
        try
        {
            ClearOwnedFilters(engine);
            if (!enabled)
            {
                var key = SubLayerKey;
                _ = FwpmSubLayerDeleteByKey0(engine, ref key);
                KillSwitchStateStore.WriteEnabled(enabled: false);
                return;
            }

            EnsureSubLayer(engine);
            var permittedLocalAddresses = context.TunnelAddresses
                .Concat(LoopbackAddresses)
                .DistinctBy(static address => address.ToString(), StringComparer.OrdinalIgnoreCase)
                .ToList();
            var permittedRemoteAddresses = context.VpnServerAddresses
                .Concat(LoopbackAddresses)
                .DistinctBy(static address => address.ToString(), StringComparer.OrdinalIgnoreCase)
                .ToList();

            AddFlagFilter(engine, LayerOutboundIpPacketV4, FwpActionPermit, FwpConditionFlagLoopback, FwpMatchFlagsAllSet, "VpnClient permit loopback v4", 300);
            AddFlagFilter(engine, LayerOutboundIpPacketV6, FwpActionPermit, FwpConditionFlagLoopback, FwpMatchFlagsAllSet, "VpnClient permit loopback v6", 300);

            foreach (var address in permittedLocalAddresses)
            {
                var layer = address.AddressFamily == AddressFamily.InterNetwork ? LayerOutboundIpPacketV4 : LayerOutboundIpPacketV6;
                AddIpFilter(engine, layer, ConditionIpLocalAddress, FwpActionPermit, address, "VpnClient permit VPN tunnel", 250);
            }

            foreach (var originalAddress in permittedRemoteAddresses)
            {
                var address = originalAddress.IsIPv4MappedToIPv6 ? originalAddress.MapToIPv4() : originalAddress;
                var layer = address.AddressFamily == AddressFamily.InterNetwork ? LayerOutboundIpPacketV4 : LayerOutboundIpPacketV6;
                AddIpFilter(engine, layer, ConditionIpRemoteAddress, FwpActionPermit, address, "VpnClient permit VPN server / loopback", 250);
            }

            AddBlockFilter(engine, LayerOutboundIpPacketV4, "VpnClient kill switch block all v4", 100);
            AddBlockFilter(engine, LayerOutboundIpPacketV6, "VpnClient kill switch block all v6", 100);
            KillSwitchStateStore.WriteEnabled(enabled: true);
        }
        catch
        {
            try
            {
                ClearOwnedFilters(engine);
            }
            catch
            {
                // Preserve original failure. Caller must not claim kill switch is active.
            }

            try
            {
                KillSwitchStateStore.WriteEnabled(enabled: false);
            }
            catch
            {
                // Preserve original failure; caller must not claim kill switch is active.
            }

            throw;
        }
        finally
        {
            _ = FwpmEngineClose0(engine);
        }
    }

    private static nint OpenEngine()
    {
        var result = FwpmEngineOpen0(null, RpcAuthnWinNt, nint.Zero, nint.Zero, out var engine);
        ThrowIfFailed(result, "FwpmEngineOpen0");
        return engine;
    }

    private static void EnsureSubLayer(nint engine)
    {
        var key = SubLayerKey;
        _ = FwpmSubLayerDeleteByKey0(engine, ref key);

        var name = Marshal.StringToHGlobalUni("VpnClient kill switch");
        var description = Marshal.StringToHGlobalUni("VpnClient Stage 6 kill switch");
        try
        {
            var subLayer = new FwpmSubLayer
            {
                SubLayerKey = SubLayerKey,
                DisplayData = new FwpmDisplayData { Name = name, Description = description },
                Flags = FilterFlagPersistent,
                ProviderKey = nint.Zero,
                ProviderData = new FwpByteBlob(),
                Weight = 0xFFFF,
            };

            var result = FwpmSubLayerAdd0(engine, ref subLayer, nint.Zero);
            if (result == FwpEAlreadyExists)
            {
                // The sublayer key is VpnClient-owned; reuse it if it could not be deleted after clearing filters.
                return;
            }

            ThrowIfFailed(result, "FwpmSubLayerAdd0");
        }
        finally
        {
            Marshal.FreeHGlobal(name);
            Marshal.FreeHGlobal(description);
        }
    }

    private static void AddFlagFilter(nint engine, Guid layer, uint action, uint value, uint matchType, string name, ulong weight)
    {
        var conditions = new[]
        {
            new FwpmFilterCondition
            {
                FieldKey = ConditionFlags,
                MatchType = matchType,
                ConditionValue = new FwpConditionValue { Type = FwpUint32, Uint32 = value },
            },
        };
        AddFilter(engine, layer, action, conditions, name, weight);
    }

    private static void AddIpFilter(nint engine, Guid layer, Guid conditionKey, uint action, IPAddress address, string name, ulong weight)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var addressBytes = address.GetAddressBytes();
            var hostOrder = BitConverter.ToUInt32(ReverseForLittleEndian(addressBytes), 0);
            var conditions = new[]
            {
                new FwpmFilterCondition
                {
                    FieldKey = conditionKey,
                    MatchType = FwpMatchEqual,
                    ConditionValue = new FwpConditionValue { Type = FwpUint32, Uint32 = hostOrder },
                },
            };
            AddFilter(engine, layer, action, conditions, name + " " + address, weight);
            return;
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            throw new ArgumentOutOfRangeException(nameof(address));
        }

        var bytes = address.GetAddressBytes();
        var pointer = Marshal.AllocHGlobal(16);
        try
        {
            Marshal.Copy(bytes, 0, pointer, 16);
            var conditions = new[]
            {
                new FwpmFilterCondition
                {
                    FieldKey = conditionKey,
                    MatchType = FwpMatchEqual,
                    ConditionValue = new FwpConditionValue { Type = FwpByteArray16, Pointer = pointer },
                },
            };
            AddFilter(engine, layer, action, conditions, name + " " + address, weight);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    private static byte[] ReverseForLittleEndian(byte[] bytes)
    {
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }

        return bytes;
    }

    private static void AddBlockFilter(nint engine, Guid layer, string name, ulong weight)
    {
        AddFilter(engine, layer, FwpActionBlock, [], name, weight);
    }

    private static void AddFilter(nint engine, Guid layer, uint action, FwpmFilterCondition[] conditions, string name, ulong weight)
    {
        var namePointer = Marshal.StringToHGlobalUni(name);
        var weightPointer = Marshal.AllocHGlobal(sizeof(ulong));
        GCHandle conditionsHandle = default;
        try
        {
            Marshal.WriteInt64(weightPointer, unchecked((long)weight));
            var conditionsPointer = nint.Zero;
            if (conditions.Length > 0)
            {
                conditionsHandle = GCHandle.Alloc(conditions, GCHandleType.Pinned);
                conditionsPointer = conditionsHandle.AddrOfPinnedObject();
            }

            var key = StableFilterKey(name);
            var filter = new FwpmFilter
            {
                FilterKey = key,
                DisplayData = new FwpmDisplayData { Name = namePointer, Description = nint.Zero },
                Flags = FilterFlagPersistent,
                ProviderKey = nint.Zero,
                ProviderData = new FwpByteBlob(),
                LayerKey = layer,
                SubLayerKey = SubLayerKey,
                Weight = new FwpValue { Type = FwpUint64, Pointer = weightPointer },
                NumFilterConditions = (uint)conditions.Length,
                FilterCondition = conditionsPointer,
                Action = new FwpmAction { Type = action, FilterType = Guid.Empty },
                RawContext = 0,
                Reserved = nint.Zero,
                FilterId = 0,
                EffectiveWeight = new FwpValue { Type = FwpEmpty },
            };

            var result = FwpmFilterAdd0(engine, ref filter, nint.Zero, out _);
            if (result == FwpEAlreadyExists)
            {
                var existingKey = key;
                var deleteResult = FwpmFilterDeleteByKey0(engine, ref existingKey);
                if (deleteResult == ErrorSuccess)
                {
                    result = FwpmFilterAdd0(engine, ref filter, nint.Zero, out _);
                }
            }

            ThrowIfFailed(result, "FwpmFilterAdd0(" + name + ")");
        }
        finally
        {
            if (conditionsHandle.IsAllocated)
            {
                conditionsHandle.Free();
            }

            Marshal.FreeHGlobal(weightPointer);
            Marshal.FreeHGlobal(namePointer);
        }
    }

    private static Guid StableFilterKey(string name)
    {
        var hash = global::System.Security.Cryptography.SHA256.HashData(global::System.Text.Encoding.UTF8.GetBytes("VpnClient.KillSwitch|" + name));
        var bytes = hash[..16];
        return new Guid(bytes);
    }

    private static void ClearOwnedFilters(nint engine)
    {
        // FwpmFilterEnum0 returns at most one page per call; the machine can easily hold more
        // filters than a single page, so collect every page before deleting anything.
        const uint pageSize = 512;
        var keys = new List<Guid>();
        var seen = new HashSet<Guid>();
        var enumHandle = nint.Zero;
        try
        {
            var createResult = FwpmFilterCreateEnumHandle0(engine, nint.Zero, out enumHandle);
            ThrowIfFailed(createResult, "FwpmFilterCreateEnumHandle0");

            while (true)
            {
                var filters = nint.Zero;
                try
                {
                    var enumResult = FwpmFilterEnum0(engine, enumHandle, pageSize, out filters, out var count);
                    ThrowIfFailed(enumResult, "FwpmFilterEnum0");
                    if (count == 0)
                    {
                        break;
                    }

                    var added = 0;
                    for (uint i = 0; i < count; i++)
                    {
                        var filterPointer = Marshal.ReadIntPtr(filters, checked((int)i * nint.Size));
                        if (filterPointer == nint.Zero)
                        {
                            continue;
                        }

                        var filter = Marshal.PtrToStructure<FwpmFilter>(filterPointer);
                        if (filter.SubLayerKey == SubLayerKey && seen.Add(filter.FilterKey))
                        {
                            keys.Add(filter.FilterKey);
                            added++;
                        }
                    }

                    if (added == 0)
                    {
                        break;
                    }
                }
                finally
                {
                    if (filters != nint.Zero)
                    {
                        var memory = filters;
                        FwpmFreeMemory0(ref memory);
                    }
                }
            }
        }
        finally
        {
            if (enumHandle != nint.Zero)
            {
                _ = FwpmFilterDestroyEnumHandle0(engine, enumHandle);
            }
        }

        foreach (var filterKey in keys)
        {
            var key = filterKey;
            var deleteResult = FwpmFilterDeleteByKey0(engine, ref key);
            if (deleteResult != ErrorSuccess && deleteResult != FwpEFilterNotFound && deleteResult != FwpENotFound)
            {
                ThrowIfFailed(deleteResult, "FwpmFilterDeleteByKey0(" + filterKey + ")");
            }
        }
    }

    private static void ThrowIfFailed(uint result, string operation)
    {
        if (result != ErrorSuccess)
        {
            throw new InvalidOperationException(operation + " failed with Win32/WFP error 0x" + result.ToString("X8", global::System.Globalization.CultureInfo.InvariantCulture) + ".");
        }
    }

    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint FwpmEngineOpen0(string? serverName, uint authnService, nint authIdentity, nint session, out nint engine);

    [DllImport("fwpuclnt.dll", SetLastError = true)]
    private static extern uint FwpmEngineClose0(nint engine);

    public void Dispose()
    {
        _gate.Dispose();
        GC.SuppressFinalize(this);
    }

    [DllImport("fwpuclnt.dll", SetLastError = true)]
    private static extern uint FwpmFilterAdd0(nint engine, ref FwpmFilter filter, nint sd, out ulong id);

    [DllImport("fwpuclnt.dll", SetLastError = true)]
    private static extern uint FwpmFilterDeleteByKey0(nint engine, ref Guid key);

    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint FwpmSubLayerAdd0(nint engine, ref FwpmSubLayer subLayer, nint sd);

    [DllImport("fwpuclnt.dll", SetLastError = true)]
    private static extern uint FwpmSubLayerDeleteByKey0(nint engine, ref Guid key);

    [DllImport("fwpuclnt.dll", SetLastError = true)]
    private static extern uint FwpmFilterCreateEnumHandle0(nint engine, nint enumTemplate, out nint enumHandle);

    [DllImport("fwpuclnt.dll", SetLastError = true)]
    private static extern uint FwpmFilterEnum0(nint engine, nint enumHandle, uint numEntriesRequested, out nint entries, out uint numEntriesReturned);

    [DllImport("fwpuclnt.dll", SetLastError = true)]
    private static extern uint FwpmFilterDestroyEnumHandle0(nint engine, nint enumHandle);

    [DllImport("fwpuclnt.dll", SetLastError = true)]
    private static extern void FwpmFreeMemory0(ref nint p);

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmDisplayData
    {
        public nint Name;
        public nint Description;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpByteBlob
    {
        public uint Size;
        public nint Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct FwpValue
    {
        [FieldOffset(0)]
        public uint Type;

        [FieldOffset(8)]
        public uint Uint32;

        [FieldOffset(8)]
        public nint Pointer;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct FwpConditionValue
    {
        [FieldOffset(0)]
        public uint Type;

        [FieldOffset(8)]
        public uint Uint32;

        [FieldOffset(8)]
        public nint Pointer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmFilterCondition
    {
        public Guid FieldKey;
        public uint MatchType;
        public FwpConditionValue ConditionValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmAction
    {
        public uint Type;
        public Guid FilterType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmFilter
    {
        public Guid FilterKey;
        public FwpmDisplayData DisplayData;
        public uint Flags;
        public nint ProviderKey;
        public FwpByteBlob ProviderData;
        public Guid LayerKey;
        public Guid SubLayerKey;
        public FwpValue Weight;
        public uint NumFilterConditions;
        public nint FilterCondition;
        public FwpmAction Action;
        public ulong RawContext;
        public nint Reserved;
        public ulong FilterId;
        public FwpValue EffectiveWeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmSubLayer
    {
        public Guid SubLayerKey;
        public FwpmDisplayData DisplayData;
        public uint Flags;
        public nint ProviderKey;
        public FwpByteBlob ProviderData;
        public ushort Weight;
    }
}
