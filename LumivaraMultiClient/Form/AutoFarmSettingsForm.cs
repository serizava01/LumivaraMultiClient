using LumivaraMultiClient.Controls;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumivaraMultiClient.Forms
{
    public class AutoFarmSettingsForm : Form
    {
        public string SelectedMap { get; private set; } = "ไร่ฟักทอง";
        public int SellAtWeightPct { get; private set; } = 70;
        public int RepairAtDurabilityPct { get; private set; } = 20;

        private readonly GameTabControl targetClient;
        private ListBox lstMaps;
        private TextBox txtSearch;
        private ComboBox cmbSort;
        private CheckBox chkOnlyFarmable;
        private NumericUpDown numSellWeight;
        private NumericUpDown numRepairDur;
        private Button btnStart;
        private Button btnCancel;
        private Button btnScan;
        private Label lblStatus;
        private List<MapEntry> allMaps = new List<MapEntry>();

        public class MapEntry
        {
            public string Name { get; set; }
            public string Region { get; set; }
            public int? Level { get; set; }
            public string LevelText { get; set; }
            public int? ExpPct { get; set; }
            public string Fit { get; set; }
            public bool CanFarm { get; set; } = true;
            public bool InWiki { get; set; }

            public override string ToString()
            {
                string lv = !string.IsNullOrWhiteSpace(LevelText)
                    ? $" Lv {LevelText}"
                    : (Level.HasValue ? $" Lv {Level}" : "");
                string exp = ExpPct.HasValue ? $" · EXP {ExpPct}%" : "";
                string fitTxt = Fit == "fit" ? " · เหมาะกับเลเวล ✅" : Fit == "hard" ? " · ยากเกิน ⚠️" : Fit == "easy" ? " · ง่าย 💤" : "";
                string wikiTxt = InWiki ? " [Wiki]" : "";
                string farmTxt = CanFarm ? "" : " (ไปไม่ได้)";
                return $"{Name}{lv}{exp}{fitTxt}{wikiTxt}{farmTxt}";
            }
        }

        public AutoFarmSettingsForm(GameTabControl clientControl = null)
        {
            targetClient = clientControl;

            Text = "🌾 Auto Farm Settings (ไม่ใช้ยา)";
            Size = new Size(540, 600);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.FromArgb(30, 30, 30);
            ForeColor = Color.White;
            Font = new Font("Segoe UI", 9f);

            // Search
            Label lblSearch = new Label { Text = "🔍 ค้นหาแมพ:", Location = new Point(15, 15), AutoSize = true, ForeColor = Color.LightGray };
            txtSearch = new TextBox
            {
                Location = new Point(115, 12),
                Width = 285,
                BackColor = Color.FromArgb(55, 55, 58),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            txtSearch.TextChanged += (s, e) => FilterMaps();

            btnScan = new Button
            {
                Text = "🔄 โหลดแมพ",
                Location = new Point(410, 11),
                Width = 105,
                Height = 25,
                BackColor = Color.FromArgb(0, 122, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            btnScan.Click += async (s, e) => await ScanMapsAsync();

            // Sort & Filter row
            cmbSort = new ComboBox
            {
                Location = new Point(115, 43),
                Width = 160,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(55, 55, 58),
                ForeColor = Color.White
            };
            cmbSort.Items.AddRange(new object[] { "EXP มากก่อน", "เลเวลน้อย → มาก", "เลเวลมาก → น้อย", "ตามลำดับที่สแกน" });
            cmbSort.SelectedIndex = 0;
            cmbSort.SelectedIndexChanged += (s, e) => FilterMaps();

            chkOnlyFarmable = new CheckBox
            {
                Text = "เฉพาะแมพที่ไปฟาร์มได้",
                Location = new Point(290, 45),
                AutoSize = true,
                ForeColor = Color.LightGreen,
                Checked = false
            };
            chkOnlyFarmable.CheckedChanged += (s, e) => FilterMaps();

            // Map List
            Label lblMaps = new Label { Text = "📍 เลือกแมพ:", Location = new Point(15, 76), AutoSize = true, ForeColor = Color.LightGray };
            lstMaps = new ListBox
            {
                Location = new Point(15, 100),
                Width = 500,
                Height = 265,
                BackColor = Color.FromArgb(45, 45, 48),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            // Sell Weight
            Label lblSell = new Label { Text = "💰 ขายวัสดุทั้งหมดเมื่อถึง:", Location = new Point(15, 380), AutoSize = true, ForeColor = Color.LightGray };
            numSellWeight = new NumericUpDown { Location = new Point(200, 377), Width = 60, Value = 70, Minimum = 30, Maximum = 95, BackColor = Color.FromArgb(55, 55, 58), ForeColor = Color.White };
            Label lblSellPct = new Label { Text = "%", Location = new Point(265, 380), AutoSize = true, ForeColor = Color.LightGray };

            // Repair Durability
            Label lblRepair = new Label { Text = "🔧 ซ่อมอัตโนมัติเมื่ออาวุธเหลือ:", Location = new Point(15, 415), AutoSize = true, ForeColor = Color.LightGray };
            numRepairDur = new NumericUpDown { Location = new Point(200, 412), Width = 60, Value = 20, Minimum = 5, Maximum = 50, BackColor = Color.FromArgb(55, 55, 58), ForeColor = Color.White };
            Label lblRepairPct = new Label { Text = "%", Location = new Point(265, 415), AutoSize = true, ForeColor = Color.LightGray };

            // Status
            lblStatus = new Label
            {
                Text = "กด 'โหลดแมพ' เพื่อเปิดแผนที่โลกและเทียบรายชื่อกับ Wiki",
                Location = new Point(15, 450),
                Width = 500,
                Height = 35,
                ForeColor = Color.Gray,
                Font = new Font("Segoe UI", 8.5f)
            };

            // Buttons
            btnStart = new Button
            {
                Text = "▶ เริ่ม Auto Farm",
                Location = new Point(315, 505),
                Width = 105,
                Height = 35,
                BackColor = Color.FromArgb(34, 197, 94),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            btnStart.Click += (s, e) => ConfirmStart();

            btnCancel = new Button
            {
                Text = "ยกเลิก",
                Location = new Point(430, 505),
                Width = 85,
                Height = 35,
                BackColor = Color.FromArgb(70, 70, 70),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                DialogResult = DialogResult.Cancel
            };

            Controls.AddRange(new Control[] {
                lblSearch, txtSearch, btnScan, cmbSort, chkOnlyFarmable, lblMaps, lstMaps,
                lblSell, numSellWeight, lblSellPct,
                lblRepair, numRepairDur, lblRepairPct,
                lblStatus, btnStart, btnCancel
            });

            AcceptButton = btnStart;
            CancelButton = btnCancel;
        }

        private void FilterMaps()
        {
            string query = (txtSearch.Text ?? "").Trim().ToLower();
            bool onlyFarmable = chkOnlyFarmable.Checked;

            IEnumerable<MapEntry> filtered = allMaps;

            if (onlyFarmable)
                filtered = filtered.Where(m => m.CanFarm);

            if (!string.IsNullOrEmpty(query))
            {
                filtered = filtered.Where(m =>
                    (m.Name ?? "").ToLower().Contains(query) ||
                    (m.Region ?? "").ToLower().Contains(query));
            }

            switch (cmbSort.SelectedIndex)
            {
                case 0: // EXP มากก่อน
                    filtered = filtered
                        .OrderByDescending(m => m.CanFarm)
                        .ThenByDescending(m => m.ExpPct ?? -1)
                        .ThenBy(m => m.Level ?? 9999);
                    break;
                case 1: // เลเวลน้อย -> มาก
                    filtered = filtered
                        .OrderByDescending(m => m.CanFarm)
                        .ThenBy(m => m.Level ?? 9999);
                    break;
                case 2: // เลเวลมาก -> น้อย
                    filtered = filtered
                        .OrderByDescending(m => m.CanFarm)
                        .ThenByDescending(m => m.Level ?? -1);
                    break;
            }

            lstMaps.Items.Clear();
            foreach (var map in filtered)
                lstMaps.Items.Add(map);

            if (lstMaps.Items.Count > 0 && lstMaps.SelectedIndex < 0)
                lstMaps.SelectedIndex = 0;
        }

        private async Task ScanMapsAsync()
        {
            btnScan.Enabled = false;
            btnScan.Text = "🔄 กำลังสแกน...";
            lblStatus.Text = "กำลังเปิดแผนที่โลก สแกนแมพ และเทียบกับ Wiki...";
            lblStatus.ForeColor = Color.Yellow;

            try
            {
                List<JsonElement> maps = null;

                if (targetClient != null && !targetClient.IsDisposed)
                {
                    maps = await targetClient.ScanMapsAsync();
                }
                else if (this.Owner is MainForm parent)
                {
                    maps = await parent.ScanMapsFromActiveClient();
                }

                maps = maps ?? new List<JsonElement>();
                allMaps.Clear();

                foreach (var m in maps)
                {
                    string name = m.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : "";
                    string region = m.TryGetProperty("region", out var rEl) && rEl.ValueKind == JsonValueKind.String ? rEl.GetString() : "";
                    int? level = m.TryGetProperty("level", out var lvEl) && lvEl.ValueKind == JsonValueKind.Number ? lvEl.GetInt32() : (int?)null;
                    string levelText = m.TryGetProperty("levelText", out var lvtEl) && lvtEl.ValueKind == JsonValueKind.String ? lvtEl.GetString() : null;
                    int? expPct = m.TryGetProperty("expPct", out var expEl) && expEl.ValueKind == JsonValueKind.Number ? expEl.GetInt32() : (int?)null;
                    string fit = m.TryGetProperty("fit", out var fEl) && fEl.ValueKind == JsonValueKind.String ? fEl.GetString() : null;
                    bool canFarm = !m.TryGetProperty("canFarm", out var cfEl) || cfEl.ValueKind != JsonValueKind.False;
                    bool inWiki = m.TryGetProperty("inWiki", out var iwEl) && iwEl.ValueKind == JsonValueKind.True;

                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        allMaps.Add(new MapEntry
                        {
                            Name = name,
                            Region = region,
                            Level = level,
                            LevelText = levelText,
                            ExpPct = expPct,
                            Fit = fit,
                            CanFarm = canFarm,
                            InWiki = inWiki
                        });
                    }
                }

                FilterMaps();
                int farmableCount = allMaps.Count(x => x.CanFarm);
                int wikiCount = allMaps.Count(x => x.InWiki);
                lblStatus.Text = $"✅ พบ {allMaps.Count} แมพ · ไปฟาร์มได้ {farmableCount} แมพ · ตรง Wiki {wikiCount} แมพ";
                lblStatus.ForeColor = Color.LightGreen;
            }
            catch (Exception ex)
            {
                lblStatus.Text = "❌ " + ex.Message;
                lblStatus.ForeColor = Color.Red;
            }
            finally
            {
                btnScan.Enabled = true;
                btnScan.Text = "🔄 โหลดแมพ";
            }
        }

        private void ConfirmStart()
        {
            if (lstMaps.SelectedItem == null)
            {
                MessageBox.Show("กรุณาเลือกแมพก่อน", "แจ้งเตือน", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var selected = (MapEntry)lstMaps.SelectedItem;
            SelectedMap = selected.Name;
            SellAtWeightPct = (int)numSellWeight.Value;
            RepairAtDurabilityPct = (int)numRepairDur.Value;
            DialogResult = DialogResult.OK;
        }
    }
}