using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumivaraMultiClient.Forms
{
    public class AutoFarmSettingsForm : Form
    {
        public string SelectedMap { get; private set; } = "Pumpkin Patch";
        public int SellAtWeightPct { get; private set; } = 70;
        public int RepairAtDurabilityPct { get; private set; } = 20;

        private ListBox lstMaps;
        private TextBox txtSearch;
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

            public override string ToString()
            {
                string lv = Level.HasValue ? $" Lv.{Level}" : "";
                string fitTxt = Fit == "fit" ? " ✅" : Fit == "hard" ? " ⚠️" : Fit == "easy" ? " 💤" : "";
                return $"[{Region}]{lv} {Name}{fitTxt}";
            }
        }

        public AutoFarmSettingsForm()
        {
            Text = "🌾 Auto Farm Settings";
            Size = new Size(500, 550);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.FromArgb(30, 30, 30);
            ForeColor = Color.White;
            Font = new Font("Segoe UI", 9f);

            // Search
            Label lblSearch = new Label { Text = "🔍 ค้นหาแมพ:", Location = new Point(15, 15), AutoSize = true, ForeColor = Color.LightGray };
            txtSearch = new TextBox { Location = new Point(120, 12), Width = 250, BackColor = Color.FromArgb(55, 55, 58), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            txtSearch.TextChanged += (s, e) => FilterMaps();

            btnScan = new Button
            {
                Text = "🔄 สแกนแมพ",
                Location = new Point(380, 11),
                Width = 95,
                Height = 25,
                BackColor = Color.FromArgb(0, 122, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            btnScan.Click += async (s, e) => await ScanMapsAsync();

            // Map List
            Label lblMaps = new Label { Text = "📍 เลือกแมพ:", Location = new Point(15, 50), AutoSize = true, ForeColor = Color.LightGray };
            lstMaps = new ListBox
            {
                Location = new Point(15, 75),
                Width = 460,
                Height = 250,
                BackColor = Color.FromArgb(45, 45, 48),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            // Sell Weight
            Label lblSell = new Label { Text = "💰 ขายเมื่อน้ำหนัก:", Location = new Point(15, 340), AutoSize = true, ForeColor = Color.LightGray };
            numSellWeight = new NumericUpDown { Location = new Point(180, 337), Width = 60, Value = 70, Minimum = 30, Maximum = 95, BackColor = Color.FromArgb(55, 55, 58), ForeColor = Color.White };
            Label lblSellPct = new Label { Text = "%", Location = new Point(245, 340), AutoSize = true, ForeColor = Color.LightGray };

            // Repair Durability
            Label lblRepair = new Label { Text = "🔧 ซ่อมเมื่อความทนทาน:", Location = new Point(15, 375), AutoSize = true, ForeColor = Color.LightGray };
            numRepairDur = new NumericUpDown { Location = new Point(180, 372), Width = 60, Value = 20, Minimum = 5, Maximum = 50, BackColor = Color.FromArgb(55, 55, 58), ForeColor = Color.White };
            Label lblRepairPct = new Label { Text = "%", Location = new Point(245, 375), AutoSize = true, ForeColor = Color.LightGray };

            // Status
            lblStatus = new Label
            {
                Text = "กด 'สแกนแมพ' เพื่อดึงรายชื่อจากเกม",
                Location = new Point(15, 410),
                Width = 460,
                Height = 30,
                ForeColor = Color.Gray,
                Font = new Font("Segoe UI", 8.5f)
            };

            // Buttons
            btnStart = new Button
            {
                Text = "▶ เริ่ม Auto Farm",
                Location = new Point(280, 460),
                Width = 100,
                Height = 35,
                BackColor = Color.FromArgb(34, 197, 94),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            btnStart.Click += (s, e) => { ConfirmStart(); };

            btnCancel = new Button
            {
                Text = "ยกเลิก",
                Location = new Point(390, 460),
                Width = 85,
                Height = 35,
                BackColor = Color.FromArgb(70, 70, 70),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                DialogResult = DialogResult.Cancel
            };

            Controls.AddRange(new Control[] {
                lblSearch, txtSearch, btnScan, lblMaps, lstMaps,
                lblSell, numSellWeight, lblSellPct,
                lblRepair, numRepairDur, lblRepairPct,
                lblStatus, btnStart, btnCancel
            });

            AcceptButton = btnStart;
            CancelButton = btnCancel;
        }

        private void FilterMaps()
        {
            string query = txtSearch.Text.Trim().ToLower();
            lstMaps.Items.Clear();
            foreach (var map in allMaps)
            {
                if (string.IsNullOrEmpty(query) || map.Name.ToLower().Contains(query) || map.Region.ToLower().Contains(query))
                    lstMaps.Items.Add(map);
            }
        }

        private async Task ScanMapsAsync()
        {
            btnScan.Enabled = false;
            btnScan.Text = "🔄 กำลังสแกน...";
            lblStatus.Text = "กำลังสแกนแมพ...";
            lblStatus.ForeColor = Color.Yellow;

            try
            {
                // ส่ง event ไปให้ GameTabControl สแกน
                var parent = this.Owner as MainForm;
                if (parent != null)
                {
                    // ดึงจาก GameTabControl ที่ active
                    var maps = await parent.ScanMapsFromActiveClient();

                    allMaps.Clear();
                    foreach (var m in maps)
                    {
                        allMaps.Add(new MapEntry
                        {
                            Name = m.GetProperty("name").GetString(),
                            Region = m.GetProperty("region").GetString(),
                            Level = m.TryGetProperty("level", out var lv) && lv.ValueKind != System.Text.Json.JsonValueKind.Null
                                ? lv.GetInt32() : (int?)null,
                            Fit = m.TryGetProperty("fit", out var fit) && fit.ValueKind != System.Text.Json.JsonValueKind.Null
                                ? fit.GetString() : null
                        });
                    }

                    FilterMaps();
                    lblStatus.Text = $"✅ พบ {allMaps.Count} แมพ";
                    lblStatus.ForeColor = Color.LightGreen;
                }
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

            SelectedMap = ((MapEntry)lstMaps.SelectedItem).Name;
            SellAtWeightPct = (int)numSellWeight.Value;
            RepairAtDurabilityPct = (int)numRepairDur.Value;
            DialogResult = DialogResult.OK;
        }
    }
}