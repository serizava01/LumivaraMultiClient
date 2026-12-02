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
        public string SelectedMap { get; private set; } = "Pumpkin Patch";
        public int SellAtWeightPct { get; private set; } = 70;
        public int RepairAtDurabilityPct { get; private set; } = 20;

        private readonly GameTabControl targetClient;
        private ListBox lstMaps;
        private TextBox txtSearch;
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
            public string Fit { get; set; }
            public bool CanFarm { get; set; } = true;
            public bool InWiki { get; set; }

            public override string ToString()
            {
                string lv = Level.HasValue ? $" Lv.{Level}" : "";
                string fitTxt = Fit == "fit" ? " ✅" : Fit == "hard" ? " ⚠️" : Fit == "easy" ? " 💤" : "";
                string wikiTxt = InWiki ? " [Wiki]" : "";
                string farmTxt = CanFarm ? "" : " (ไปไม่ได้)";
                return $"[{Region}]{lv} {Name}{fitTxt}{wikiTxt}{farmTxt}";
            }
        }

        public AutoFarmSettingsForm(GameTabControl clientControl = null)
        {
            targetClient = clientControl;

            Text = "🌾 Auto Farm Settings (ไม่ใช้ยา)";
            Size = new Size(520, 580);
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
                Width = 270,
                BackColor = Color.FromArgb(55, 55, 58),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            txtSearch.TextChanged += (s, e) => FilterMaps();

            btnScan = new Button
            {
                Text = "🔄 สแกนแมพ",
                Location = new Point(395, 11),
                Width = 100,
                Height = 25,
                BackColor = Color.FromArgb(0, 122, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            btnScan.Click += async (s, e) => await ScanMapsAsync();

            // Filter only farmable
            chkOnlyFarmable = new CheckBox
            {
                Text = "แสดงเฉพาะแมพที่ไปฟาร์มได้",
                Location = new Point(115, 42),
                AutoSize = true,
                ForeColor = Color.LightGreen,
                Checked = false
            };
            chkOnlyFarmable.CheckedChanged += (s, e) => FilterMaps();

            // Map List
            Label lblMaps = new Label { Text = "📍 เลือกแมพ:", Location = new Point(15, 70), AutoSize = true, ForeColor = Color.LightGray };
            lstMaps = new ListBox
            {
                Location = new Point(15, 95),
                Width = 480,
                Height = 255,
                BackColor = Color.FromArgb(45, 45, 48),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            // Sell Weight
            Label lblSell = new Label { Text = "💰 ขายเมื่อน้ำหนัก:", Location = new Point(15, 365), AutoSize = true, ForeColor = Color.LightGray };
            numSellWeight = new NumericUpDown { Location = new Point(180, 362), Width = 60, Value = 70, Minimum = 30, Maximum = 95, BackColor = Color.FromArgb(55, 55, 58), ForeColor = Color.White };
            Label lblSellPct = new Label { Text = "%", Location = new Point(245, 365), AutoSize = true, ForeColor = Color.LightGray };

            // Repair Durability
            Label lblRepair = new Label { Text = "🔧 ซ่อมเมื่อความทนทาน:", Location = new Point(15, 400), AutoSize = true, ForeColor = Color.LightGray };
            numRepairDur = new NumericUpDown { Location = new Point(180, 397), Width = 60, Value = 20, Minimum = 5, Maximum = 50, BackColor = Color.FromArgb(55, 55, 58), ForeColor = Color.White };
            Label lblRepairPct = new Label { Text = "%", Location = new Point(245, 400), AutoSize = true, ForeColor = Color.LightGray };

            // Status
            lblStatus = new Label
            {
                Text = "กด 'สแกนแมพ' เพื่อเทียบข้อมูลจาก Wiki กับในเกม",
                Location = new Point(15, 435),
                Width = 480,
                Height = 35,
                ForeColor = Color.Gray,
                Font = new Font("Segoe UI", 8.5f)
            };

            // Buttons
            btnStart = new Button
            {
                Text = "▶ เริ่ม Auto Farm",
                Location = new Point(295, 485),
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
                Location = new Point(410, 485),
                Width = 85,
                Height = 35,
                BackColor = Color.FromArgb(70, 70, 70),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                DialogResult = DialogResult.Cancel
            };

            Controls.AddRange(new Control[] {
                lblSearch, txtSearch, btnScan, chkOnlyFarmable, lblMaps, lstMaps,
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

            lstMaps.Items.Clear();
            foreach (var map in allMaps)
            {
                if (onlyFarmable && !map.CanFarm) continue;

                bool matchText = string.IsNullOrEmpty(query) ||
                    (map.Name ?? "").ToLower().Contains(query) ||
                    (map.Region ?? "").ToLower().Contains(query);

                if (matchText)
                    lstMaps.Items.Add(map);
            }

            if (lstMaps.Items.Count > 0 && lstMaps.SelectedIndex < 0)
                lstMaps.SelectedIndex = 0;
        }

        private async Task ScanMapsAsync()
        {
            btnScan.Enabled = false;
            btnScan.Text = "🔄 กำลังสแกน...";
            lblStatus.Text = "กำลังสแกนแมพและเทียบกับ Wiki...";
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
                btnScan.Text = "🔄 สแกนแมพ";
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