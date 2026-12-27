p = 'src/Microsoft.Diagnostics.DebugServices.Implementation/Symbols/ManagedSourceLineService.cs'
s = open(p, newline='').read()
old = 'if (method.GetRepresentativeEntryAddress(&start) == 0 && ip >= start && (ulong)ip - (ulong)start >= adjustment)'
assert s.count(old) == 1
new = '''DacpCodeHeaderData header = default;
        if (process is ISOSDacInterface dac && dac.GetCodeHeaderData(ip, &header) == 0)
        {
            start = header.MethodStart;
        }

        if ((ulong)start != 0 && ip >= start && (ulong)ip - (ulong)start >= adjustment)'''
open(p, 'w', newline='').write(s.replace(old, new))
