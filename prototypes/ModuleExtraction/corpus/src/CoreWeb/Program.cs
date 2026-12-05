var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
var app = builder.Build();
var log = new List<string>();
Loader.Common(log.Add);
app.MapGet("/", () => "OK " + LibRef.Api.Hello());
app.MapGet("/items/{n:int}", (int n) => Enumerable.Range(0, n).Select(i => new LibRef.Item { Id = i, Name = "n" + i }));
app.MapPost("/echo", (LibRef.Item it) => Results.Json(it));
app.Urls.Add("http://127.0.0.1:5077");
await app.StartAsync();
using (var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5077") })
{
    int ok = 0;
    var tasks = Enumerable.Range(0, 400).Select(async i =>
    {
        HttpResponseMessage r = (i % 3) switch
        {
            0 => await http.GetAsync("/"),
            1 => await http.GetAsync("/items/" + (i % 40)),
            _ => await http.PostAsJsonAsync("/echo", new LibRef.Item { Id = i, Name = "x" }),
        };
        if (r.IsSuccessStatusCode) Interlocked.Increment(ref ok);
    });
    await Task.WhenAll(tasks);
    Console.WriteLine("requests=400 ok=" + ok);
}
Loader.Ready(args);
await app.WaitForShutdownAsync();
