namespace LibAlcLive
{
    public static class Api
    {
        public static string Hello() { return "LibAlcLive:" + Work(25); }
        static int Work(int n) { int a = 0, b = 1; for (int i = 0; i < n; i++) { int t = a + b; a = b; b = t; } return a; }
    }
    public class Item { public int Id { get; set; } public string Name { get; set; } public override string ToString() { return Id + ":" + Name; } }
}
