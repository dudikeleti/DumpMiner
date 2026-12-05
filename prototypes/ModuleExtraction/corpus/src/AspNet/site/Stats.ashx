<%@ WebHandler Language="C#" Class="StatsHandler" %>
using System.Web;
public class StatsHandler : IHttpHandler
{
    public bool IsReusable { get { return true; } }
    public void ProcessRequest(HttpContext ctx)
    {
        var orders = SiteData.Repo.Orders(20);
        ctx.Response.Write("OK: stats " + orders.Count + " " + Helper.Decorate("a1b22"));
    }
}
