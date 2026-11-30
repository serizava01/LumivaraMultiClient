using System;
using System.Drawing;
using System.Windows.Forms;

namespace LumivaraMultiClient.Services
{
    public class TrayManager : IDisposable
    {
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _trayMenu;

        public event Action ShowRequested;
        public event Action ExitRequested;

        public TrayManager(Icon icon, string title)
        {
            _trayMenu = new ContextMenuStrip();
            var showItem = new ToolStripMenuItem("แสดงหน้าต่างเกม");
            showItem.Click += (s, e) => ShowRequested?.Invoke();

            var exitItem = new ToolStripMenuItem("ปิดโปรแกรมทั้งหมด");
            exitItem.Click += (s, e) => ExitRequested?.Invoke();

            _trayMenu.Items.AddRange(new ToolStripItem[] { showItem, exitItem });

            _trayIcon = new NotifyIcon
            {
                Text = title,
                Icon = icon,
                ContextMenuStrip = _trayMenu,
                Visible = false
            };
            _trayIcon.DoubleClick += (s, e) => ShowRequested?.Invoke();
        }

        public void Show()
        {
            _trayIcon.Visible = true;
            _trayIcon.ShowBalloonTip(2000, "Online Web Browser", "โปรแกรมกำลังทำงานอยู่เบื้องหลัง", ToolTipIcon.Info);
        }

        public void Hide() { _trayIcon.Visible = false; }

        public void Dispose()
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayMenu.Dispose();
        }
    }
}