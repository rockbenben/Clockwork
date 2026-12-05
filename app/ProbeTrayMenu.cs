using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace Clockwork;

// WinForms menus need their own renderer because --shots renders WPF visuals.
public partial class App
{
    private static string TrayShotPath(string[] args)
    {
        int i = Array.IndexOf(args, "--trayshot");
        return i >= 0 && i + 1 < args.Length
            ? args[i + 1]
            : Path.Combine(Path.GetTempPath(), "clockwork-traymenu.png");
    }

    public void ProbeTrayMenuShot(string path, string[] args)
    {
        using var font = new Font("Segoe UI", 9.75f);
        using var menu = new ContextMenuStrip
        {
            Renderer = new TrayMenuRenderer(),
            BackColor = TrayPalette.Ink,
            Font = font,
            ShowImageMargin = false,
            ShowCheckMargin = false,
        };
        // forShots：把「修复」段那三项摆出来——它们平时只在出问题时才在菜单里，
        // 而平时看不到的那一段，正是最该被看一遍的那一段。
        // 默认**不**摆（拍的就是用户平时看到的那张）；加 --repair 才摆出来。
        var sample = ActionIconSample();
        TrayIcon.Rebuild(menu, this, null, forShots: args.Contains("--repair"), actionDocument: sample);

        // A screen capture can include another application if the popup is hidden or moved.
        menu.Size = menu.GetPreferredSize(Size.Empty);
        menu.PerformLayout();
        using var bmp = new Bitmap(menu.Width, menu.Height);
        menu.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
        bmp.Save(path, ImageFormat.Png);
        Shutdown(0);
    }
}
