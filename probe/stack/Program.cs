class Program
{
    static void Main()
    {
        Start(() => Wait("a"));
        Start(() => Wait(1));
        Start(() => Wait(2L));
        Start(() => Wait(3.0));
        Thread.Sleep(1000);
        Console.WriteLine(Environment.ProcessId);
        Thread.Sleep(Timeout.Infinite);
    }

    static void Start(ThreadStart start) => new Thread(start).Start();

    static T Wait<T>(T value)
    {
        Thread.Sleep(Timeout.Infinite); // line 18
        return value;                   // line 19
    }
}
