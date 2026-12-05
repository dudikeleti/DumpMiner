using System.Collections.Generic;
namespace SiteData
{
    public class Order { public int Id { get; set; } public string Customer { get; set; } public decimal Total { get; set; } }
    public static class Repo
    {
        public static List<Order> Orders(int n)
        {
            var l = new List<Order>();
            for (int i = 0; i < n; i++) l.Add(new Order { Id = i, Customer = "c" + (i % 7), Total = i * 1.5m });
            return l;
        }
    }
}
