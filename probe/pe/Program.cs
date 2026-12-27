class Program
{
    static readonly List<Exception> s_errors = [];

    static void Main()
    {
        Try(() => Call("a"));
        Try(() => Call(1));
        Try(() => Call(2L));
        Try(() => Call(3.0));
        Console.WriteLine(Environment.ProcessId);
        Thread.Sleep(Timeout.Infinite);
    }

    static void Try(Action action)
    {
        try { action(); } catch (Exception e) { s_errors.Add(e); }
    }

    static T Call<T>(T value)
    {
        Fail();       // line 22
        return value; // line 23
    }

    static void Fail() => throw new InvalidOperationException();
}
