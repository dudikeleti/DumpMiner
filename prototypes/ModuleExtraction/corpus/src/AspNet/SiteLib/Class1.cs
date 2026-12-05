using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Serialization;
using SiteData;
namespace SiteLib
{
    public static class Report
    {
        public static string Summary(int n)
        {
            var orders = Repo.Orders(n);
            return "count=" + orders.Count + " total=" + orders.Sum(o => o.Total) + " top=" + orders.GroupBy(o => o.Customer).OrderByDescending(g => g.Count()).First().Key;
        }
        public static int XmlRoundTrip(int n)
        {
            // XmlSerializer generates and loads a serialization assembly at runtime
            var s = new XmlSerializer(typeof(Order[]));
            var sb = new StringBuilder();
            using (var w = new StringWriter(sb)) s.Serialize(w, Repo.Orders(n).ToArray());
            using (var r = new StringReader(sb.ToString())) return ((Order[])s.Deserialize(r)).Length;
        }
    }
}
