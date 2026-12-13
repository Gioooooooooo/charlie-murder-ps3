using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace CilSurface;

// Pass over every method body: opcode histogram, token uses, exception clauses.
public sealed partial class Analyzer
{
    sealed record Target(int MemberRef, int MethodDef, int MethodSpec, string Owner, string Name, bool Virtual, bool Generic);

    Target ResolveMethod(EntityHandle h)
    {
        switch (h.Kind)
        {
            case HandleKind.MethodDefinition:
            {
                var m = md.GetMethodDefinition((MethodDefinitionHandle)h);
                return new Target(0, MetadataTokens.GetRowNumber(h), 0, tdName[MetadataTokens.GetRowNumber(m.GetDeclaringType())],
                    md.GetString(m.Name), (m.Attributes & MethodAttributes.Virtual) != 0, m.GetGenericParameters().Count > 0);
            }
            case HandleKind.MemberReference:
            {
                int row = MetadataTokens.GetRowNumber(h);
                return new Target(row, 0, 0, mr[row].Owner, mr[row].Name, false, false);
            }
            case HandleKind.MethodSpecification:
            {
                var s = md.GetMethodSpecification((MethodSpecificationHandle)h);
                var t = ResolveMethod(s.Method);
                return t with { MethodSpec = MetadataTokens.GetRowNumber(h), Generic = true };
            }
        }
        return new Target(0, 0, 0, "", "", false, false);
    }

    void UseMemberRef(int row, string op, int user, string? methodInst)
    {
        var r = mr[row];
        r.IL++;
        r.ByOp[op] = r.ByOp.GetValueOrDefault(op) + 1;
        r.Users.Add(user);
        if (methodInst != null) r.MethodInsts.Add(methodInst);
        memberRefSites++;
    }

    void UseType(EntityHandle h)
    {
        switch (h.Kind)
        {
            case HandleKind.TypeReference: tr[MetadataTokens.GetRowNumber(h)].IL++; break;
            case HandleKind.TypeSpecification:
            {
                var s = ts[MetadataTokens.GetRowNumber(h)];
                s.IL++;
                if (s.HeadTypeRef != 0) tr[s.HeadTypeRef].IL++;
                break;
            }
            case HandleKind.TypeDefinition: gameTypeTokenUses++; break;
        }
    }

    readonly List<GameMethodSize> sizes = new();
    readonly Dictionary<string, long> delegateKinds = new(StringComparer.Ordinal);
    readonly Dictionary<string, long> prefixNext = new(StringComparer.Ordinal);       // "volatile. ldsfld" -> n
    readonly Dictionary<string, long> constrainedTargets = new(StringComparer.Ordinal); // "Object::ToString" -> n

    void IL()
    {
        var g = S.Game;
        foreach (var mh in md.MethodDefinitions)
        {
            var m = md.GetMethodDefinition(mh);
            int mrow = MetadataTokens.GetRowNumber(mh);
            if (m.RelativeVirtualAddress == 0) continue;
            var body = pe.GetMethodBody(m.RelativeVirtualAddress);
            g.MethodsWithBody++;
            g.TotalMethodBodyBytes += body.Size;
            g.MaxStack = Math.Max(g.MaxStack, body.MaxStack);
            if (body.LocalVariablesInitialized) localsInitMethods++;
            if (!body.LocalSignature.IsNil)
            {
                var ss = md.GetStandaloneSignature(body.LocalSignature);
                int n = ss.DecodeLocalSignature(prov, null).Length;
                if (n > 0) { g.MethodsWithLocals++; g.TotalLocals += n; g.MaxLocals = Math.Max(g.MaxLocals, n); }
            }

            var eh = body.ExceptionRegions;
            if (eh.Length > 0)
            {
                methodsWithEH++;
                maxEhPerMethod = Math.Max(maxEhPerMethod, eh.Length);
                var tries = new HashSet<(int, int)>();
                foreach (var r in eh)
                {
                    tries.Add((r.TryOffset, r.TryLength));
                    switch (r.Kind)
                    {
                        case ExceptionRegionKind.Catch:
                        {
                            catchRegions++;
                            string ct = r.CatchType.Kind switch
                            {
                                HandleKind.TypeReference => tr[MetadataTokens.GetRowNumber(r.CatchType)].Name,
                                HandleKind.TypeDefinition => tdMasked[MetadataTokens.GetRowNumber(r.CatchType)],
                                HandleKind.TypeSpecification => ts[MetadataTokens.GetRowNumber(r.CatchType)].Name.Masked,
                                _ => "?",
                            };
                            if (r.CatchType.Kind == HandleKind.TypeReference) tr[MetadataTokens.GetRowNumber(r.CatchType)].Catch++;
                            if (ct == "System.Object") catchAllObject++;
                            catchTypes[ct] = catchTypes.GetValueOrDefault(ct) + 1;
                            break;
                        }
                        case ExceptionRegionKind.Filter: filterRegions++; break;
                        case ExceptionRegionKind.Finally: finallyRegions++; break;
                        case ExceptionRegionKind.Fault: faultRegions++; break;
                    }
                }
                tryRegions += tries.Count;
            }

            var il = body.GetILReader();
            int ilLen = il.Length;
            g.TotalILBytes += ilLen;
            g.MaxILBytes = Math.Max(g.MaxILBytes, ilLen);
            sizes.Add(new GameMethodSize { Method = mName[mrow], ILBytes = ilLen });
            string bucket = ilLen switch { < 16 => "0-15", < 64 => "16-63", < 256 => "64-255", < 1024 => "256-1023", < 4096 => "1024-4095", _ => "4096+" };
            g.ILSizeBuckets[bucket] = g.ILSizeBuckets.GetValueOrDefault(bucket) + 1;

            string prev = "";
            while (il.RemainingBytes > 0)
            {
                ushort code = il.ReadByte();
                if (code == 0xFE) code = (ushort)(0xFE00 | il.ReadByte());
                if (!Ops.TryGetValue(code, out var op))
                    throw new InvalidDataException($"unknown opcode 0x{code:X} in method row {mrow}");
                string name = op.Name!;
                opHist[name] = opHist.GetValueOrDefault(name) + 1;
                g.Instructions++;
                if (prev.EndsWith('.')) prefixNext[prev + " " + name] = prefixNext.GetValueOrDefault(prev + " " + name) + 1;

                switch (op.OperandType)
                {
                    case OperandType.InlineMethod:
                    {
                        var t = ResolveMethod(MetadataTokens.EntityHandle(il.ReadInt32()));
                        string? inst = null;
                        if (t.MethodSpec != 0)
                        {
                            var s = msp[t.MethodSpec];
                            s.IL++; s.ByOp[name] = s.ByOp.GetValueOrDefault(name) + 1;
                            methodSpecSites++;
                            inst = s.Masked;
                            if (name == "ldftn") ldftnGeneric++;
                            if (name == "ldvirtftn") ldvirtftnGeneric++;
                        }
                        if (t.MemberRef != 0) UseMemberRef(t.MemberRef, name, mrow, inst);
                        if (prev == "constrained.")
                        {
                            var k = t.MemberRef != 0 ? ShortType(mr[t.MemberRef].Owner) + "::" + t.Name : "<game method>";
                            constrainedTargets[k] = constrainedTargets.GetValueOrDefault(k) + 1;
                        }
                        if (t.MethodDef != 0)
                        {
                            gameMethodCallSites++;
                            if (t.Virtual && t.Generic && t.MethodSpec != 0)
                            {
                                if (name == "callvirt") gvmCallSites++;
                                if (name == "ldvirtftn") gvmLdvirtftnSites++;
                            }
                            if (t.Virtual && name == "call") nonVirtualCallsToVirtual++;
                        }
                        if (t.MemberRef != 0 && t.MethodSpec != 0 && name == "callvirt") callvirtExternalGenericSites++;

                        if (name == "newobj" && t.Name == ".ctor" && delegateOwners.Contains(t.Owner))
                        {
                            delegateCtorSites++;
                            var dk = t.MemberRef != 0 ? ShortType(mr[t.MemberRef].ParentInst ?? mr[t.MemberRef].Owner) : "<game delegate>";
                            delegateKinds[dk] = delegateKinds.GetValueOrDefault(dk) + 1;
                            if (prev == "ldvirtftn") delegateCtorVirtualSites++;
                        }
                        if (name is "callvirt" or "call" && delegateOwners.Contains(t.Owner))
                        {
                            if (t.Name == "Invoke") delegateInvokeSites++;
                            if (t.Name is "BeginInvoke" or "EndInvoke") asyncDelegateSites++;
                        }
                        break;
                    }
                    case OperandType.InlineField:
                    {
                        var h = MetadataTokens.EntityHandle(il.ReadInt32());
                        if (h.Kind == HandleKind.MemberReference) UseMemberRef(MetadataTokens.GetRowNumber(h), name, mrow, null);
                        else gameFieldTokenUses++;
                        break;
                    }
                    case OperandType.InlineType:
                        UseType(MetadataTokens.EntityHandle(il.ReadInt32()));
                        break;
                    case OperandType.InlineTok:
                    {
                        var h = MetadataTokens.EntityHandle(il.ReadInt32());
                        if (h.Kind is HandleKind.TypeReference or HandleKind.TypeSpecification or HandleKind.TypeDefinition) UseType(h);
                        else if (h.Kind == HandleKind.MemberReference) UseMemberRef(MetadataTokens.GetRowNumber(h), name, mrow, null);
                        else if (h.Kind == HandleKind.MethodSpecification)
                        {
                            var t = ResolveMethod(h);
                            if (t.MemberRef != 0) UseMemberRef(t.MemberRef, name, mrow, msp[t.MethodSpec].Masked);
                        }
                        else if (h.Kind == HandleKind.FieldDefinition) gameFieldTokenUses++;
                        break;
                    }
                    case OperandType.InlineSig:
                        il.ReadInt32();
                        break;
                    case OperandType.InlineString:
                        ldstrTokens.Add(il.ReadInt32());
                        break;
                    case OperandType.InlineSwitch:
                    {
                        uint n = il.ReadUInt32();
                        il.Offset += (int)(n * 4);
                        break;
                    }
                    default:
                        il.Offset += OperandSize(op.OperandType);
                        break;
                }
                prev = name;
            }
        }
        g.DistinctStringLiterals = ldstrTokens.Count;
    }
}
