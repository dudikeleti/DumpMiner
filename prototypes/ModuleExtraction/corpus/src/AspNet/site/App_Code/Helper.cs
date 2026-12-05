using System.Text.RegularExpressions;
public static class Helper
{
    private static readonly Regex Digits = new Regex(@"\d+", RegexOptions.Compiled);
    public static string Decorate(string s) { return "[" + Digits.Replace(s, "#") + "]"; }
    public static int Fib(int n) { return n < 2 ? n : Fib(n - 1) + Fib(n - 2); }
}
