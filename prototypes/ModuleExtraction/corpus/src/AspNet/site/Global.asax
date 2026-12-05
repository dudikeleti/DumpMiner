<%@ Application Language="C#" %>
<script runat="server">
    void Application_Start(object sender, System.EventArgs e) { Application["started"] = System.DateTime.UtcNow; }
</script>
