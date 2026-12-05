using System;
using System.IO;
using System.Threading;
using System.Web;
using System.Web.Hosting;

public sealed class Host : MarshalByRefObject
{
    public string Process(string page, string query)
    {
        var sw = new StringWriter();
        HttpRuntime.ProcessRequest(new SimpleWorkerRequest(page, query, sw));
        return sw.ToString();
    }
    public override object InitializeLifetimeService() { return null; }
}

static class Program
{
    static int Main(string[] args)
    {
        string site = Path.GetFullPath(args[0]);
        int requests = args.Length > 1 ? int.Parse(args[1]) : 300;
        var host = (Host)ApplicationHost.CreateApplicationHost(typeof(Host), "/", site);
        string[] pages = { "Default.aspx", "Orders.aspx", "Stats.ashx" };
        int ok = 0, err = 0;
        for (int i = 0; i < requests; i++)
        {
            var html = host.Process(pages[i % pages.Length], "n=" + (10 + i % 50));
            if (html.Contains("OK:")) ok++; else { err++; if (err <= 2) Console.WriteLine("ERR on " + pages[i % pages.Length] + ": " + html.Substring(0, Math.Min(600, html.Length))); }
        }
        Console.WriteLine("requests=" + requests + " ok=" + ok + " err=" + err);
        Console.WriteLine("PID=" + System.Diagnostics.Process.GetCurrentProcess().Id);
        Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
        return 0;
    }
}
