// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Tells how the runtime compiled the code of a dump's methods.</summary>
internal sealed class CompiledCode(DumpSession session)
{
    private const int DisableOptimizations = 0x100;

    private readonly Dictionary<ulong, bool> _debuggable = [];

    /// <summary>The tier of the native code at an instruction and whether the compiler optimized it; null where the runtime does not say.</summary>
    /// <remarks>A method that is not tiered runs optimized code, as with tiered compilation off or a method that asks to be optimized at once, unless its module was built for debugging.</remarks>
    public (CodeTier? Tier, bool? Optimized) Tier(ClrMethod method, ulong instruction)
    {
        if (session.Dac?.CodeOf(instruction) is not { Tier: not DacCodeTier.NotRead and var tier })
        {
            return (null, null);
        }

        CodeTier? code = tier.Reported();
        bool? optimized = code switch
        {
            CodeTier.QuickJitted or CodeTier.QuickJittedInstrumented or CodeTier.MinOpts => false,
            CodeTier.Optimized or CodeTier.Tier1 or CodeTier.Tier1Instrumented or CodeTier.Tier1Osr or CodeTier.ReadyToRun => true,
            CodeTier.Untiered => !BuiltForDebugging(method.Type?.Module),
            _ => null,
        };
        return (code, optimized);
    }

    /// <summary>Whether a module's assembly carries DebuggableAttribute with DisableOptimizations, and so runs unoptimized code, as a Debug build does.</summary>
    public bool BuiltForDebugging(ClrModule? module)
    {
        if (module is null)
        {
            return false;
        }

        if (_debuggable.TryGetValue(module.Address, out bool known))
        {
            return known;
        }

        bool disabled = false;
        if (new ModuleSources(session, module).Metadata() is { Provider: var provider })
        {
            using (provider)
            {
                MetadataReader reader = provider.GetMetadataReader();
                foreach (CustomAttributeHandle handle in reader.IsAssembly ? reader.GetAssemblyDefinition().GetCustomAttributes() : [])
                {
                    CustomAttribute attribute = reader.GetCustomAttribute(handle);
                    if (attribute.Constructor.Kind == HandleKind.MemberReference
                        && reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent is { Kind: HandleKind.TypeReference } parent
                        && reader.GetTypeReference((TypeReferenceHandle)parent) is var type
                        && reader.StringComparer.Equals(type.Namespace, "System.Diagnostics")
                        && reader.StringComparer.Equals(type.Name, "DebuggableAttribute"))
                    {
                        // A prolog, then the constructor's arguments: (DebuggingModes) or (bool tracking, bool optimizerDisabled).
                        BlobReader blob = reader.GetBlobReader(attribute.Value);
                        blob.ReadUInt16();
                        if (blob.Length >= 8)
                        {
                            disabled = (blob.ReadInt32() & DisableOptimizations) != 0;
                        }
                        else if (blob.Length >= 6)
                        {
                            blob.ReadBoolean();
                            disabled = blob.ReadBoolean();
                        }
                    }
                }
            }
        }

        _debuggable[module.Address] = disabled;
        return disabled;
    }
}
