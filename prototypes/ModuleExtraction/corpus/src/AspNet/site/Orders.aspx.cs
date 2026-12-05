using System;
using System.Web.UI;
public partial class OrdersPage : Page
{
    protected void Page_Load(object sender, EventArgs e)
    {
        int n = int.Parse(Request.QueryString["n"] ?? "10");
        Out.Text = "OK: xml=" + SiteLib.Report.XmlRoundTrip(n);
    }
}
