using LumivaraMultiClient.Controls;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumivaraMultiClient.Forms
{
    public class AutoFarmSettingsForm : Form
    {
        // ---------- ค่าที่ตั้งไว้ครั้งก่อน (จำไว้ตลอดที่เปิดโปรแกรม) ----------
        private static int lastSellPct = 70;
        private static int lastRepairPct = 20;
        private static int lastLowHpPct = 30;
        private static int lastStandUpHpPct = 90;
        private static string lastMapName = "";

        public string SelectedMap { get; private set; } = "";
        public string SelectedEntryJson { get; private set; } = "";
        public int SellAtWeightPct { get; private set; } = 70;
        public int RepairAtDurabilityPct { get; private set; } = 20;
        public int LowHpPct { get; private set; } = 30;
        public int StandUpHpPct { get; private set; } = 90;

        // ---------- สี ----------
        private static readonly Color BgColor = Color.FromArgb(24, 26, 32);
        private static readonly Color PanelColor = Color.FromArgb(34, 37, 46);
        private static readonly Color InputColor = Color.FromArgb(48, 52, 64);
        private static readonly Color RowA = Color.FromArgb(30, 33, 41);
        private static readonly Color RowB = Color.FromArgb(35, 38, 48);
        private static readonly Color SelectionColor = Color.FromArgb(37, 99, 235);
        private static readonly Color MutedText = Color.FromArgb(150, 157, 172);
        private static readonly Color GoodText = Color.FromArgb(74, 222, 128);
        private static readonly Color WarnText = Color.FromArgb(251, 146, 60);
        private static readonly Color BadText = Color.FromArgb(248, 113, 113);

        private readonly GameTabControl targetClient;
        private BufferedListView lvMaps;
        private TextBox txtSearch;
        private ComboBox cmbSort;
        private CheckBox chkOnlyFarmable;
        private CheckBox chkOnlyWarp;
        private NumericUpDown numSellWeight;
        private NumericUpDown numRepairDur;
        private NumericUpDown numLowHp;
        private NumericUpDown numStandUpHp;
        private Button btnStart;
        private Button btnClose;
        private Button btnScan;
        private Label lblStatus;
        private Label lblCount;
        private Label lblDetail;

        private readonly List<MapEntry> allMaps = new List<MapEntry>();
        private bool isFiltering;
        private readonly Font headerFont = new Font("Segoe UI Semibold", 9.5f);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        private const int EM_SETCUEBANNER = 0x1501;

        private class BufferedListView : ListView
        {
            public BufferedListView() { DoubleBuffered = true; }
        }

        public class MapEntry
        {
            public string Name { get; set; }
            public string MapId { get; set; }
            public string Region { get; set; }
            public int? Level { get; set; }
            public string LevelText { get; set; }
            public int? ExpPct { get; set; }
            public string Fit { get; set; }
            public bool CanFarm { get; set; } = true;
            public bool InWiki { get; set; }
            public bool? CanWarp { get; set; }      // null = ไม่ทราบ (รายชื่อเก่าที่สแกนไว้ก่อนมีคอลัมน์นี้)
            public bool? WarpReady { get; set; }    // false = ปลดล็อกแล้วแต่ปุ่มกดไม่ได้ตอนนี้ (เช่นเหรียญไม่พอ)
            public string WarpPrice { get; set; }
            public string Raw { get; set; }   // JSON ต้นฉบับจากการสแกน (ส่งต่อให้สคริปต์ใช้เดินทาง)

            public string LevelDisplay
            {
                get
                {
                    if (!string.IsNullOrWhiteSpace(LevelText)) return LevelText;
                    return Level.HasValue ? Level.Value.ToString() : "-";
                }
            }

            public string WarpDisplay
            {
                get
                {
                    if (CanWarp == null) return "-";
                    if (CanWarp == false) return "ยังวาร์ปไม่ได้";
                    string price = (WarpPrice ?? "").Trim();
                    if (price.Equals("Free", StringComparison.OrdinalIgnoreCase)) price = "ฟรี";
                    string text = string.IsNullOrEmpty(price) ? "วาร์ปได้" : "วาร์ปได้ · " + price;
                    return WarpReady == false ? text + " (เหรียญไม่พอ)" : text;
                }
            }

            public string ExpDisplay => ExpPct.HasValue ? ExpPct + "%" : "-";

            public string FitDisplay
            {
                get
                {
                    if (!CanFarm) return "ยากเกินไป";
                    switch (Fit)
                    {
                        case "fit": return "เหมาะกับเลเวล";
                        case "hard": return "ยากเกินไป";
                        case "easy": return "ง่ายไป EXP น้อย";
                        default: return "-";
                    }
                }
            }
        }

        public AutoFarmSettingsForm(GameTabControl clientControl = null)
        {
            targetClient = clientControl;

            Text = "🌾 Auto Farm";
            ClientSize = new Size(840, 720);
            MinimumSize = new Size(760, 660);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = BgColor;
            ForeColor = Color.White;
            Font = new Font("Segoe UI", 10f);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 6,
                Padding = new Padding(18, 12, 18, 14),
                BackColor = BgColor
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));    // หัวเรื่อง
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));    // ค้นหา/เรียง/ตัวกรอง
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // รายการแมพ
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));    // รายละเอียดแมพที่เลือก
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 164));   // เงื่อนไข
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));    // ปุ่ม
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildToolbar(), 0, 1);
            root.Controls.Add(BuildMapList(), 0, 2);
            root.Controls.Add(BuildDetailCard(), 0, 3);
            root.Controls.Add(BuildSettingsCard(), 0, 4);
            root.Controls.Add(BuildFooter(), 0, 5);
            Controls.Add(root);

            CancelButton = btnClose;

            // แสดงรายชื่อแมพจากการสแกนครั้งก่อนทันที ไม่ต้องกดโหลดใหม่ทุกครั้ง
            var cached = GameTabControl.CachedMaps;
            if (cached != null && cached.Count > 0)
            {
                ApplyMaps(cached);
                SetStatus($"ใช้รายชื่อจากการสแกนครั้งก่อน {allMaps.Count} แมพ · กด “โหลดแมพ” เพื่ออัปเดต", Color.FromArgb(125, 190, 255));
            }
            else
            {
                SetStatus("ยังไม่มีรายชื่อแมพ · กด “โหลดแมพ” เพื่อสแกนจากเกม", MutedText);
            }
        }

        // =====================================================================
        // ส่วนประกอบหน้าต่าง
        // =====================================================================

        private Control BuildHeader()
        {
            var panel = new Panel { Dock = DockStyle.Fill, BackColor = BgColor };
            var title = new Label
            {
                Text = "🌾  Auto Farm",
                Font = new Font("Segoe UI Semibold", 16f),
                ForeColor = Color.White,
                AutoSize = true,
                Location = new Point(0, 0)
            };
            var sub = new Label
            {
                Text = "เลือกแมพ ตั้งเกณฑ์ขาย/ซ่อม แล้วกดเริ่ม · ดับเบิลคลิกที่แมพเพื่อเริ่มได้ทันที",
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = MutedText,
                AutoSize = true,
                Location = new Point(2, 33)
            };
            lblCount = new Label
            {
                Text = "",
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = MutedText,
                AutoSize = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(560, 10)
            };
            panel.Controls.AddRange(new Control[] { title, sub, lblCount });
            panel.Resize += (s, e) => lblCount.Left = panel.Width - lblCount.Width;
            return panel;
        }

        private Control BuildToolbar()
        {
            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 4,
                RowCount = 1,
                BackColor = BgColor,
                Margin = new Padding(0)
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 205));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));

            txtSearch = new TextBox
            {
                BackColor = InputColor,
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 10.5f),
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 0, 10, 0)
            };
            txtSearch.HandleCreated += (s, e) => SendMessage(txtSearch.Handle, EM_SETCUEBANNER, IntPtr.Zero, "ค้นหาชื่อแมพหรือภูมิภาค…");
            txtSearch.TextChanged += (s, e) => FilterMaps();

            cmbSort = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = InputColor,
                ForeColor = Color.White,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 0, 10, 0)
            };
            cmbSort.Items.AddRange(new object[] { "เรียงตาม EXP มาก → น้อย", "เรียงตามเลเวล น้อย → มาก", "เรียงตามเลเวล มาก → น้อย", "ตามลำดับที่สแกน", "วาร์ปได้ก่อน" });
            cmbSort.SelectedIndex = 0;
            cmbSort.SelectedIndexChanged += (s, e) => FilterMaps();

            chkOnlyFarmable = new CheckBox
            {
                Text = "เฉพาะแมพที่ฟาร์มได้",
                AutoSize = true,
                ForeColor = Color.FromArgb(190, 242, 210),
                Font = new Font("Segoe UI", 9.5f),
                Margin = new Padding(0, 0, 0, 2)
            };
            chkOnlyFarmable.CheckedChanged += (s, e) => FilterMaps();

            chkOnlyWarp = new CheckBox
            {
                Text = "เฉพาะแมพที่วาร์ปได้",
                AutoSize = true,
                ForeColor = Color.FromArgb(147, 197, 253),
                Font = new Font("Segoe UI", 9.5f),
                Margin = new Padding(0)
            };
            chkOnlyWarp.CheckedChanged += (s, e) => FilterMaps();

            var checks = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, 10, 0),
                BackColor = BgColor
            };
            checks.Controls.Add(chkOnlyFarmable);
            checks.Controls.Add(chkOnlyWarp);

            btnScan = MakeButton("🔄  โหลดแมพ", SelectionColor);
            btnScan.Dock = DockStyle.Fill;
            btnScan.Margin = new Padding(0, 4, 0, 4);
            btnScan.Click += async (s, e) => await ScanMapsAsync();

            bar.Controls.Add(txtSearch, 0, 0);
            bar.Controls.Add(cmbSort, 1, 0);
            bar.Controls.Add(checks, 2, 0);
            bar.Controls.Add(btnScan, 3, 0);
            return bar;
        }

        private Control BuildMapList()
        {
            lvMaps = new BufferedListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                HideSelection = false,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                BackColor = RowA,
                ForeColor = Color.White,
                BorderStyle = BorderStyle.None,
                OwnerDraw = true,
                Font = new Font("Segoe UI", 10.5f),
                Margin = new Padding(0)
            };
            lvMaps.Columns.Add("ชื่อแมพ", 280);
            lvMaps.Columns.Add("เลเวลมอน", 90);
            lvMaps.Columns.Add("EXP", 70);
            lvMaps.Columns.Add("ความเหมาะสม", 140);
            lvMaps.Columns.Add("วาร์ป", 190);
            lvMaps.Columns.Add("ภูมิภาค", 150);
            lvMaps.SmallImageList = new ImageList { ImageSize = new Size(1, 30) };   // เพิ่มความสูงแถว

            lvMaps.DrawColumnHeader += DrawHeader;
            lvMaps.DrawItem += (s, e) => { };   // วาดทั้งแถวใน DrawSubItem
            lvMaps.DrawSubItem += DrawCell;
            lvMaps.SelectedIndexChanged += (s, e) => { UpdateDetail(); if (!isFiltering) RememberSelection(); };
            lvMaps.DoubleClick += (s, e) => ConfirmStart();
            lvMaps.Resize += (s, e) => FitNameColumn();
            lvMaps.HandleCreated += (s, e) => FitNameColumn();

            var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = Color.FromArgb(58, 63, 78), Margin = new Padding(0) };
            host.Controls.Add(lvMaps);
            return host;
        }

        private Control BuildDetailCard()
        {
            var card = new Panel { Dock = DockStyle.Fill, BackColor = BgColor, Padding = new Padding(0, 10, 0, 0) };
            var inner = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor, Padding = new Padding(14, 8, 14, 8) };
            lblDetail = new Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10f),
                ForeColor = Color.White,
                Text = "เลือกแมพจากรายการด้านบน"
            };
            inner.Controls.Add(lblDetail);
            card.Controls.Add(inner);
            return card;
        }

        private Control BuildSettingsCard()
        {
            var card = new Panel { Dock = DockStyle.Fill, BackColor = BgColor, Padding = new Padding(0, 10, 0, 0) };
            var inner = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = PanelColor,
                Padding = new Padding(14, 8, 14, 8),
                ColumnCount = 3,
                RowCount = 5
            };
            inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            inner.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86));
            inner.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30));
            inner.RowStyles.Add(new RowStyle(SizeType.Percent, 22));
            inner.RowStyles.Add(new RowStyle(SizeType.Percent, 22));
            inner.RowStyles.Add(new RowStyle(SizeType.Percent, 22));
            inner.RowStyles.Add(new RowStyle(SizeType.Percent, 22));
            inner.RowStyles.Add(new RowStyle(SizeType.Percent, 12));

            numSellWeight = MakeNumber(30, 95, Math.Min(95, Math.Max(30, lastSellPct)));
            numRepairDur = MakeNumber(5, 50, Math.Min(50, Math.Max(5, lastRepairPct)));
            numLowHp = MakeNumber(0, 90, Math.Min(90, Math.Max(0, lastLowHpPct)));
            numStandUpHp = MakeNumber(40, 100, Math.Min(100, Math.Max(40, lastStandUpHpPct)));

            inner.Controls.Add(MakeLabel("💰  กลับค่ายไปขายของกับ Uncle Coco เมื่อน้ำหนักกระเป๋าถึง", Color.White), 0, 0);
            inner.Controls.Add(numSellWeight, 1, 0);
            inner.Controls.Add(MakeLabel("%", MutedText), 2, 0);

            inner.Controls.Add(MakeLabel("🔧  กลับค่ายไปซ่อมอุปกรณ์เมื่ออาวุธเหลือความทนทาน", Color.White), 0, 1);
            inner.Controls.Add(numRepairDur, 1, 1);
            inner.Controls.Add(MakeLabel("%", MutedText), 2, 1);

            inner.Controls.Add(MakeLabel("❤️  กลับแคมป์เมื่อเลือดต่ำกว่า (0 = ปิดใช้งาน)", Color.White), 0, 2);
            inner.Controls.Add(numLowHp, 1, 2);
            inner.Controls.Add(MakeLabel("%", MutedText), 2, 2);

            inner.Controls.Add(MakeLabel("🪑  ลุกจากการพักฟื้น / วาร์ปต่อ เมื่อเลือดถึง", Color.White), 0, 3);
            inner.Controls.Add(numStandUpHp, 1, 3);
            inner.Controls.Add(MakeLabel("%", MutedText), 2, 3);

            var hint = MakeLabel("วาร์ปไปแมพเมื่อทำได้ (รอเลือดถึงเกณฑ์ลุกก่อน · ลอง 3 รอบ) ถ้าวาร์ปไม่ได้จริง ๆ จึงเดินไปแทน", MutedText);
            hint.Font = new Font("Segoe UI", 9f);
            inner.Controls.Add(hint, 0, 4);
            inner.SetColumnSpan(hint, 3);

            card.Controls.Add(inner);
            return card;
        }

        private Control BuildFooter()
        {
            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = BgColor,
                Padding = new Padding(0, 10, 0, 0)
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));

            lblStatus = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = MutedText,
                AutoEllipsis = true
            };

            btnStart = MakeButton("▶  เริ่ม Auto Farm", Color.FromArgb(22, 163, 74));
            btnStart.Font = new Font("Segoe UI Semibold", 10.5f);
            btnStart.Dock = DockStyle.Fill;
            btnStart.Margin = new Padding(0, 0, 10, 0);
            btnStart.Click += (s, e) => ConfirmStart();

            btnClose = MakeButton("ปิด", Color.FromArgb(70, 75, 90));
            btnClose.Dock = DockStyle.Fill;
            btnClose.Margin = new Padding(0);
            btnClose.Click += (s, e) => Close();

            bar.Controls.Add(lblStatus, 0, 0);
            bar.Controls.Add(btnStart, 1, 0);
            bar.Controls.Add(btnClose, 2, 0);
            return bar;
        }

        private static Button MakeButton(string text, Color back)
        {
            var b = new Button
            {
                Text = text,
                BackColor = back,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private static Label MakeLabel(string text, Color color)
        {
            return new Label
            {
                Text = text,
                ForeColor = color,
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        private static NumericUpDown MakeNumber(int min, int max, int value)
        {
            return new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                Value = value,
                BackColor = InputColor,
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                TextAlign = HorizontalAlignment.Center,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 2, 0, 2)
            };
        }

        // =====================================================================
        // วาดตาราง (ธีมมืด)
        // =====================================================================

        private void DrawHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (var back = new SolidBrush(Color.FromArgb(44, 48, 62)))
                e.Graphics.FillRectangle(back, e.Bounds);
            using (var line = new Pen(Color.FromArgb(70, 76, 94)))
                e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                        (e.ColumnIndex == 1 || e.ColumnIndex == 2 || e.ColumnIndex == 4 ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, headerFont,
                Rectangle.Inflate(e.Bounds, -8, 0), Color.FromArgb(200, 205, 218), flags);
        }

        private void DrawCell(object sender, DrawListViewSubItemEventArgs e)
        {
            bool selected = e.Item.Selected;
            Color back = selected ? SelectionColor : (e.ItemIndex % 2 == 0 ? RowA : RowB);
            using (var brush = new SolidBrush(back))
                e.Graphics.FillRectangle(brush, e.Bounds);

            Color fore = selected ? Color.White : e.SubItem.ForeColor;
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                        (e.ColumnIndex == 1 || e.ColumnIndex == 2 || e.ColumnIndex == 4 ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, lvMaps.Font,
                Rectangle.Inflate(e.Bounds, -8, 0), fore, flags);
        }

        private void FitNameColumn()
        {
            if (lvMaps == null || lvMaps.Columns.Count < 6) return;
            int others = 0;
            for (int i = 1; i < lvMaps.Columns.Count; i++) others += lvMaps.Columns[i].Width;
            int width = lvMaps.ClientSize.Width - others - 2;
            if (width > 160) lvMaps.Columns[0].Width = width;
        }

        // =====================================================================
        // ข้อมูล / ตัวกรอง
        // =====================================================================

        private void SetStatus(string text, Color color)
        {
            if (lblStatus == null || IsDisposed) return;
            lblStatus.Text = text;
            lblStatus.ForeColor = color;
        }

        private void RememberSelection()
        {
            if (lvMaps.SelectedItems.Count > 0 && lvMaps.SelectedItems[0].Tag is MapEntry m)
                lastMapName = m.Name;
        }

        private void UpdateDetail()
        {
            if (lblDetail == null) return;
            if (lvMaps.SelectedItems.Count == 0 || !(lvMaps.SelectedItems[0].Tag is MapEntry m))
            {
                lblDetail.Text = "เลือกแมพจากรายการด้านบน";
                lblDetail.ForeColor = MutedText;
                return;
            }

            string wiki = m.InWiki ? "  ·  ตรงกับ Wiki" : "";
            lblDetail.ForeColor = Color.White;
            lblDetail.Text =
                $"📍  {m.Name}   ({m.Region})\r\n" +
                $"เลเวลมอน {m.LevelDisplay}   ·   EXP ที่นี่ {m.ExpDisplay}   ·   {m.FitDisplay}   ·   วาร์ป: {m.WarpDisplay}{wiki}";
        }

        private void FilterMaps()
        {
            if (lvMaps == null || cmbSort == null) return;

            string query = (txtSearch.Text ?? "").Trim().ToLower();
            IEnumerable<MapEntry> filtered = allMaps;

            if (chkOnlyFarmable.Checked)
                filtered = filtered.Where(m => m.CanFarm);

            if (chkOnlyWarp.Checked)
                filtered = filtered.Where(m => m.CanWarp == true);

            if (!string.IsNullOrEmpty(query))
            {
                filtered = filtered.Where(m =>
                    (m.Name ?? "").ToLower().Contains(query) ||
                    (m.Region ?? "").ToLower().Contains(query));
            }

            switch (cmbSort.SelectedIndex)
            {
                case 0:
                    filtered = filtered.OrderByDescending(m => m.CanFarm).ThenByDescending(m => m.ExpPct ?? -1).ThenBy(m => m.Level ?? 9999);
                    break;
                case 1:
                    filtered = filtered.OrderByDescending(m => m.CanFarm).ThenBy(m => m.Level ?? 9999);
                    break;
                case 2:
                    filtered = filtered.OrderByDescending(m => m.CanFarm).ThenByDescending(m => m.Level ?? -1);
                    break;
                case 4:
                    filtered = filtered.OrderByDescending(m => m.CanWarp == true).ThenByDescending(m => m.CanFarm).ThenByDescending(m => m.ExpPct ?? -1);
                    break;
            }

            var list = filtered.ToList();
            string keep = lvMaps.SelectedItems.Count > 0 && lvMaps.SelectedItems[0].Tag is MapEntry cur ? cur.Name : lastMapName;

            isFiltering = true;
            lvMaps.BeginUpdate();
            try
            {
                lvMaps.Items.Clear();
                ListViewItem toSelect = null;
                foreach (var m in list)
                {
                    var item = new ListViewItem(m.Name) { Tag = m, UseItemStyleForSubItems = false };
                    item.ForeColor = m.CanFarm ? Color.White : MutedText;
                    item.SubItems[0].ForeColor = item.ForeColor;

                    var level = item.SubItems.Add(m.LevelDisplay);
                    level.ForeColor = Color.FromArgb(200, 205, 218);

                    var exp = item.SubItems.Add(m.ExpDisplay);
                    exp.ForeColor = !m.ExpPct.HasValue ? MutedText : m.ExpPct >= 80 ? GoodText : m.ExpPct >= 50 ? Color.FromArgb(250, 204, 21) : MutedText;

                    var fit = item.SubItems.Add(m.FitDisplay);
                    fit.ForeColor = !m.CanFarm || m.Fit == "hard" ? BadText : m.Fit == "fit" ? GoodText : m.Fit == "easy" ? MutedText : MutedText;

                    var warp = item.SubItems.Add(m.WarpDisplay);
                    warp.ForeColor = m.CanWarp == true ? (m.WarpReady == false ? Color.FromArgb(250, 204, 21) : GoodText) : m.CanWarp == false ? WarnText : MutedText;

                    var region = item.SubItems.Add(m.Region ?? "");
                    region.ForeColor = MutedText;

                    lvMaps.Items.Add(item);
                    if (toSelect == null && !string.IsNullOrEmpty(keep) && m.Name == keep) toSelect = item;
                }

                if (toSelect == null && lvMaps.Items.Count > 0) toSelect = lvMaps.Items[0];
                if (toSelect != null)
                {
                    toSelect.Selected = true;
                    toSelect.Focused = true;
                    toSelect.EnsureVisible();
                }
            }
            finally
            {
                lvMaps.EndUpdate();
                isFiltering = false;
            }

            lblCount.Text = $"แสดง {list.Count} จาก {allMaps.Count} แมพ";
            lblCount.Left = lblCount.Parent.Width - lblCount.Width;
            UpdateDetail();
        }

        private void ApplyMaps(IEnumerable<JsonElement> maps)
        {
            allMaps.Clear();

            foreach (var m in maps)
            {
                string name = m.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : "";
                string mapId = m.TryGetProperty("mapId", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : "";
                string region = m.TryGetProperty("region", out var rEl) && rEl.ValueKind == JsonValueKind.String ? rEl.GetString() : "";
                int? level = m.TryGetProperty("level", out var lvEl) && lvEl.ValueKind == JsonValueKind.Number ? lvEl.GetInt32() : (int?)null;
                string levelText = m.TryGetProperty("levelText", out var lvtEl) && lvtEl.ValueKind == JsonValueKind.String ? lvtEl.GetString() : null;
                int? expPct = m.TryGetProperty("expPct", out var expEl) && expEl.ValueKind == JsonValueKind.Number ? (int)Math.Round(expEl.GetDouble()) : (int?)null;
                string fit = m.TryGetProperty("fit", out var fEl) && fEl.ValueKind == JsonValueKind.String ? fEl.GetString() : null;
                bool canFarm = !m.TryGetProperty("canFarm", out var cfEl) || cfEl.ValueKind != JsonValueKind.False;
                bool inWiki = m.TryGetProperty("inWiki", out var iwEl) && iwEl.ValueKind == JsonValueKind.True;
                bool? canWarp = m.TryGetProperty("canWarp", out var cwEl) && (cwEl.ValueKind == JsonValueKind.True || cwEl.ValueKind == JsonValueKind.False)
                    ? cwEl.ValueKind == JsonValueKind.True : (bool?)null;
                bool? warpReady = m.TryGetProperty("warpReady", out var wrEl) && (wrEl.ValueKind == JsonValueKind.True || wrEl.ValueKind == JsonValueKind.False)
                    ? wrEl.ValueKind == JsonValueKind.True : (bool?)null;
                string warpPrice = m.TryGetProperty("warpPrice", out var wpEl) && wpEl.ValueKind == JsonValueKind.String ? wpEl.GetString() : null;

                if (string.IsNullOrWhiteSpace(name)) continue;
                allMaps.Add(new MapEntry
                {
                    Name = name,
                    MapId = mapId,
                    Region = region,
                    Level = level,
                    LevelText = levelText,
                    ExpPct = expPct,
                    Fit = fit,
                    CanFarm = canFarm,
                    InWiki = inWiki,
                    CanWarp = canWarp,
                    WarpReady = warpReady,
                    WarpPrice = warpPrice,
                    Raw = m.GetRawText()
                });
            }

            FilterMaps();
        }

        private async Task ScanMapsAsync()
        {
            btnScan.Enabled = false;
            btnScan.Text = "🔄  กำลังสแกน…";
            SetStatus("กำลังเปิดแผนที่โลก สแกนแมพ และเทียบกับ Wiki… (ใช้เวลาสักครู่)", Color.FromArgb(250, 204, 21));

            try
            {
                List<JsonElement> maps = null;

                if (targetClient != null && !targetClient.IsDisposed)
                    maps = await targetClient.ScanMapsAsync();
                else if (this.Owner is MainForm parent)
                    maps = await parent.ScanMapsFromActiveClient();

                if (IsDisposed) return;
                ApplyMaps(maps ?? new List<JsonElement>());

                int farmable = allMaps.Count(x => x.CanFarm);
                int wiki = allMaps.Count(x => x.InWiki);
                int warpable = allMaps.Count(x => x.CanWarp == true);
                SetStatus($"✔ พบ {allMaps.Count} แมพ · ฟาร์มได้ {farmable} · วาร์ปได้ {warpable} · ตรง Wiki {wiki}", GoodText);
            }
            catch (Exception ex)
            {
                SetStatus("✖ " + ex.Message, BadText);
            }
            finally
            {
                if (!IsDisposed)
                {
                    btnScan.Enabled = true;
                    btnScan.Text = "🔄  โหลดแมพ";
                }
            }
        }

        private void ConfirmStart()
        {
            if (lvMaps.SelectedItems.Count == 0 || !(lvMaps.SelectedItems[0].Tag is MapEntry selected))
            {
                MessageBox.Show("กรุณาเลือกแมพก่อน", "แจ้งเตือน", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SelectedMap = selected.Name;
            SelectedEntryJson = selected.Raw ?? "";
            SellAtWeightPct = (int)numSellWeight.Value;
            RepairAtDurabilityPct = (int)numRepairDur.Value;
            LowHpPct = (int)numLowHp.Value;
            StandUpHpPct = (int)numStandUpHp.Value;

            if (LowHpPct > 0 && StandUpHpPct <= LowHpPct)
            {
                MessageBox.Show("เกณฑ์ลุก (" + StandUpHpPct + "%) ต้องมากกว่าเกณฑ์กลับแคมป์ (" + LowHpPct + "%)",
                    "ตั้งค่าไม่ถูกต้อง", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            lastMapName = selected.Name;
            lastSellPct = SellAtWeightPct;
            lastRepairPct = RepairAtDurabilityPct;
            lastLowHpPct = LowHpPct;
            lastStandUpHpPct = StandUpHpPct;

            DialogResult = DialogResult.OK;
            Close();
        }
    }
}