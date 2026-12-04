using System.Buffers.Binary;
using Microsoft.Win32;
using Pulse.Sensors.Interop;
using Pulse.Sensors.Model;

namespace Pulse.Sensors.Providers;

/// <summary>Logical processors and whether each belongs to a performance or an efficiency core.</summary>
internal static unsafe class CpuTopology
{
    public static IReadOnlyList<LogicalCore> Read()
    {
        uint length = 0;
        SysNative.GetLogicalProcessorInformationEx(SysNative.RelationProcessorCore, null, ref length);
        if (length == 0) return [];
        var buffer = new byte[length];
        fixed (byte* p = buffer)
        {
            if (!SysNative.GetLogicalProcessorInformationEx(SysNative.RelationProcessorCore, p, ref length)) return [];
        }
        return Parse(buffer.AsSpan(0, (int)length));
    }

    /// <summary>
    /// Parses SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX records (RelationProcessorCore).
    /// Layout (x64): Relationship@0, Size@4, Flags@8, EfficiencyClass@9, GroupCount@30,
    /// GroupMask[]@32 (16 bytes each: Mask@0, Group@8).
    /// Higher EfficiencyClass = faster core; equal classes everywhere = not a hybrid CPU.
    /// </summary>
    internal static IReadOnlyList<LogicalCore> Parse(ReadOnlySpan<byte> buffer)
    {
        var raw = new List<(int Group, int Number, int Core, byte Efficiency)>();
        int offset = 0;
        int core = 0;
        while (offset + 8 <= buffer.Length)
        {
            int relationship = BinaryPrimitives.ReadInt32LittleEndian(buffer[offset..]);
            int size = BinaryPrimitives.ReadInt32LittleEndian(buffer[(offset + 4)..]);
            if (size <= 0 || offset + size > buffer.Length) break;

            if (relationship == SysNative.RelationProcessorCore)
            {
                byte efficiency = buffer[offset + 9];
                int groupCount = BinaryPrimitives.ReadUInt16LittleEndian(buffer[(offset + 30)..]);
                for (int g = 0; g < groupCount; g++)
                {
                    int maskOffset = offset + 32 + g * 16;
                    ulong mask = BinaryPrimitives.ReadUInt64LittleEndian(buffer[maskOffset..]);
                    int group = BinaryPrimitives.ReadUInt16LittleEndian(buffer[(maskOffset + 8)..]);
                    for (int bit = 0; bit < 64; bit++)
                        if ((mask & (1UL << bit)) != 0) raw.Add((group, bit, core, efficiency));
                }
                core++;
            }
            offset += size;
        }

        if (raw.Count == 0) return [];
        byte maxEfficiency = raw.Max(r => r.Efficiency);
        bool hybrid = raw.Any(r => r.Efficiency != maxEfficiency);
        return raw
            .OrderBy(r => r.Group).ThenBy(r => r.Number)
            .Select(r => new LogicalCore(
                Index: r.Group * 64 + r.Number,
                PhysicalCore: r.Core,
                Kind: !hybrid ? CoreKind.Uniform : r.Efficiency == maxEfficiency ? CoreKind.Performance : CoreKind.Efficiency))
            .ToList();
    }

    public static (string Name, double? BaseMHz) ReadNameAndBaseClock()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var name = (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? "CPU";
            double? mhz = key?.GetValue("~MHz") is int value && value > 0 ? value : null;
            return (name, mhz);
        }
        catch
        {
            return ("CPU", null);
        }
    }
}
