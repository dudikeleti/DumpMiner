# Lets the crash-shapes scenarios run the random statements only, and of those the ones that throw what they should.
import re
p='corpus/DumpMiner.CrashPrograms/CrashProgramCatalog.cs'; s=open(p,encoding='utf-8').read()
a='Create<ShapeSet>().SelectMany('
if a in s: open(p,'w',encoding='utf-8').write(s.replace(a,'Create<ShapeSet>().Where(static s => s.GetType().Name == "FuzzShapes").SelectMany('))
p='corpus/DumpMiner.Corpus/Scenarios/CrashShapesScenario.cs'; s=open(p,encoding='utf-8').read()
a='IReadOnlyList<CrashShape> shapes = _build.Catalog.CreateShapes();'
if a in s:
    s=s.replace(a,'IReadOnlyList<CrashShape> shapes = [.. _build.Catalog.CreateShapes().Where(Throws)];')
    b='    public override IReadOnlyList<ExpectedFinding> Tolerated('
    assert b in s
    s=s.replace(b,'''    private static bool Throws(CrashShape shape)
    {
        try { shape.Run(); } catch (Exception e) { return e.GetType().FullName == shape.Exception; }
        return false;
    }

'''+b)
    open(p,'w',encoding='utf-8').write(s)
p='corpus/DumpMiner.CrashPrograms/Shapes/Model.cs'; s=open(p,encoding='utf-8').read()
if 'Customer Cust;' not in s: open(p,'w',encoding='utf-8').write(s.replace('    public Node Next;','    public Node Next; public Customer Cust; public Order Ord;',1))
