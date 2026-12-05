using System;
using System.Windows.Forms;
static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        var sb = new System.Text.StringBuilder();
        Loader.Common(s => sb.AppendLine(s));
        var f = new Form { Text = "corpus", ShowInTaskbar = false, Opacity = 0, StartPosition = FormStartPosition.Manual, Left = -3000, Top = -3000 };
        var grid = new DataGridView { Dock = DockStyle.Fill, DataSource = new[] { new LibRef.Item { Id = 1, Name = "a" }, new LibRef.Item { Id = 2, Name = "b" } } };
        f.Controls.Add(grid); f.Controls.Add(new TextBox { Text = sb.ToString(), Multiline = true, Dock = DockStyle.Bottom });
        f.Shown += (o, e) => Loader.Ready(args);
        Application.Run(f);
    }
}
