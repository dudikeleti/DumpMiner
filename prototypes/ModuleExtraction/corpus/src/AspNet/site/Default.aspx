<%@ Page Language="C#" %>
<%@ Import Namespace="SiteLib" %>
<script runat="server">
    protected string Body()
    {
        int n = int.Parse(Request.QueryString["n"] ?? "10");
        return "OK: " + Helper.Decorate(Report.Summary(n)) + " fib=" + Helper.Fib(15);
    }
</script>
<html><body><%= Body() %></body></html>
