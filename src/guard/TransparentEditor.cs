using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using System.Windows.Forms;

namespace ClaudeGuard
{
    internal sealed class TransparentEditor : UserControl
    {
        private const int LocalPortDefault = 19981;
        private const int NodePortDefault = 8388;
        private const string DefaultCipher = "aes-256-gcm";
        private const string HiddenUuid = "********";

        private readonly TextBox desktopBox = new TextBox();
        private readonly TextBox coreBox = new TextBox();
        private readonly ComboBox interfaceCombo = new ComboBox();
        private readonly TextBox exitIPBox = new TextBox();
        private readonly NumericUpDown portBox = new NumericUpDown();
        private readonly ComboBox protocolCombo = new ComboBox();
        private readonly TextBox nameBox = new TextBox();
        private readonly TextBox hostBox = new TextBox();
        private readonly NumericUpDown nodePortBox = new NumericUpDown();
        private readonly ComboBox cipherCombo = new ComboBox();
        private readonly TextBox passwordBox = new TextBox();
        private readonly TextBox vlessBox = new TextBox();
        private readonly Label uuidStatus = new Label();
        private readonly Button editUuidButton = new Button();
        private readonly Button detectExitButton = new Button();
        private readonly Label exitIpReview = new Label();
        private readonly TableLayoutPanel root = new TableLayoutPanel();
        private readonly TableLayoutPanel nodeTable = new TableLayoutPanel();

        private Control[] ssControls;
        private Control[] vlessControls;
        private bool loading;
        private string vlessUuid = "";

        internal event EventHandler DetectExitRequested;

        internal TransparentEditor()
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScroll = true;
            BackColor = Color.White;
            ForeColor = Color.FromArgb(36, 50, 68);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            Size = new Size(740, 415);
            DoubleBuffered = true;

            root.ColumnCount = 2;
            root.RowCount = 1;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.Padding = new Padding(8);
            root.Margin = Padding.Empty;
            root.Location = new Point(0, 0);
            root.MinimumSize = new Size(660, 390);

            GroupBox basicGroup = new GroupBox();
            basicGroup.Text = "程序与网络";
            basicGroup.Dock = DockStyle.Fill;
            basicGroup.Margin = new Padding(0, 0, 4, 0);
            basicGroup.Padding = new Padding(8, 4, 8, 6);

            GroupBox nodeGroup = new GroupBox();
            nodeGroup.Text = "节点";
            nodeGroup.Dock = DockStyle.Fill;
            nodeGroup.Margin = new Padding(4, 0, 0, 0);
            nodeGroup.Padding = new Padding(8, 4, 8, 6);

            TableLayoutPanel left = new TableLayoutPanel();
            left.Dock = DockStyle.Fill;
            left.ColumnCount = 3;
            left.RowCount = 9;
            left.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            left.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (int i = 0; i < 8; i++) left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.Percent,100F));
            basicGroup.Controls.Add(left);

            SetupTextBox(desktopBox);
            SetupTextBox(coreBox);
            SetupTextBox(exitIPBox);
            SetupTextBox(hostBox);
            SetupTextBox(nameBox);
            SetupTextBox(passwordBox);
            passwordBox.UseSystemPasswordChar = true;

            left.Controls.Add(MakeLabel("Claude.exe"), 0, 0);
            left.Controls.Add(desktopBox, 1, 0);
            left.Controls.Add(MakeBrowse(delegate
            {
                Browse(desktopBox, "选择 Claude Desktop 主程序",
                    "Claude Desktop (Claude.exe)|Claude.exe|可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*");
            }), 2, 0);

            left.Controls.Add(MakeLabel("mihomo.exe"), 0, 1);
            left.Controls.Add(coreBox, 1, 1);
            left.Controls.Add(MakeBrowse(delegate
            {
                Browse(coreBox, "选择 mihomo 内核",
                    "mihomo (mihomo.exe)|mihomo.exe|可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*");
            }), 2, 1);

            interfaceCombo.DropDownStyle = ComboBoxStyle.DropDown;
            interfaceCombo.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
            interfaceCombo.AutoCompleteSource = AutoCompleteSource.ListItems;
            interfaceCombo.Dock = DockStyle.Fill;
            interfaceCombo.Margin = new Padding(2);
            FillAdapters();
            left.Controls.Add(MakeLabel("适配器"), 0, 2);
            left.Controls.Add(interfaceCombo, 1, 2);
            left.SetColumnSpan(interfaceCombo, 2);

            exitIPBox.TextChanged += delegate
            {
                if (loading) return;
                if (exitIpReview.Visible) exitIpReview.Visible = false;
            };
            left.Controls.Add(MakeLabel("预期出口 IP"), 0, 3);
            left.Controls.Add(exitIPBox, 1, 3);
            detectExitButton.Text = "检测出口 IP";
            detectExitButton.AutoSize = true;
            detectExitButton.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            detectExitButton.UseVisualStyleBackColor = true;
            detectExitButton.Margin = new Padding(2, 1, 0, 1);
            detectExitButton.Click += delegate
            {
                EventHandler handler = DetectExitRequested;
                if (handler != null) handler(this, EventArgs.Empty);
            };
            left.Controls.Add(detectExitButton, 2, 3);

            portBox.Minimum = 1024;
            portBox.Maximum = 65535;
            portBox.Value = LocalPortDefault;
            portBox.Anchor = AnchorStyles.Left;
            portBox.Width = 120;
            portBox.Margin = new Padding(2, 1, 2, 1);
            left.Controls.Add(MakeLabel("本地端口"), 0, 4);
            left.Controls.Add(portBox, 1, 4);
            left.SetColumnSpan(portBox, 2);
            exitIpReview.AutoSize = true;
            exitIpReview.MaximumSize = new Size(305, 0);
            exitIpReview.Visible = false;
            exitIpReview.ForeColor = Color.FromArgb(146, 64, 14);
            exitIpReview.Text = "已填入检测结果，请核对后保存。";
            exitIpReview.Margin = new Padding(3, 2, 3, 2);
            left.Controls.Add(exitIpReview, 0, 5);
            left.SetColumnSpan(exitIpReview, 3);
            var import = new Button { AutoSize=true, Text="从 Clash 配置导入 SS 节点…", Margin=new Padding(2,16,2,6) };
            import.Click += delegate { ImportProfile(); };
            left.Controls.Add(import,0,6);
            left.SetColumnSpan(import,3);
            var note = new Label { Dock=DockStyle.Fill, AutoSize=true, MaximumSize=new Size(305,0),
                Text="仅导入支持 UDP 的 AES-GCM 节点。预期出口是代理对外显示的 IP，可能与节点主机不同。\r\n192.0.2.10 是保留示例地址，不能用于实际配置。请先填写专用节点，再点击“检测出口 IP”，核对检测结果后再保存。",
                ForeColor=Color.DimGray, Margin=new Padding(3,4,3,3) };
            left.Controls.Add(note,0,7);
            left.SetColumnSpan(note,3);

            nodeTable.Dock = DockStyle.Fill;
            nodeTable.ColumnCount = 2;
            nodeTable.RowCount = 8;
            nodeTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            nodeTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int i = 0; i < 8; i++) nodeTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            nodeGroup.Controls.Add(nodeTable);

            protocolCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            protocolCombo.Items.Add("SS");
            protocolCombo.Items.Add("VLESS");
            protocolCombo.SelectedIndex = 0;
            protocolCombo.Dock = DockStyle.Fill;
            protocolCombo.Margin = new Padding(2);
            nodeTable.Controls.Add(MakeLabel("协议"), 0, 0);
            nodeTable.Controls.Add(protocolCombo, 1, 0);

            Label hostLabel = MakeLabel("主机");
            Label nodePortLabel = MakeLabel("端口");
            Label cipherLabel = MakeLabel("加密方式");
            Label passwordLabel = MakeLabel("密码");
            Label nameLabel = MakeLabel("名称（可选）");

            nodePortBox.Minimum = 1;
            nodePortBox.Maximum = 65535;
            nodePortBox.Value = NodePortDefault;
            nodePortBox.Anchor = AnchorStyles.Left;
            nodePortBox.Width = 120;
            nodePortBox.Margin = new Padding(2, 1, 2, 1);

            cipherCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            cipherCombo.Items.Add("aes-128-gcm");
            cipherCombo.Items.Add(DefaultCipher);
            cipherCombo.Items.Add("2022-blake3-aes-256-gcm");
            cipherCombo.SelectedItem = DefaultCipher;
            cipherCombo.Dock = DockStyle.Fill;
            cipherCombo.Margin = new Padding(2);

            nodeTable.Controls.Add(hostLabel, 0, 1);
            nodeTable.Controls.Add(hostBox, 1, 1);
            nodeTable.Controls.Add(nodePortLabel, 0, 2);
            nodeTable.Controls.Add(nodePortBox, 1, 2);
            nodeTable.Controls.Add(cipherLabel, 0, 3);
            nodeTable.Controls.Add(cipherCombo, 1, 3);
            nodeTable.Controls.Add(passwordLabel, 0, 4);
            nodeTable.Controls.Add(passwordBox, 1, 4);
            nodeTable.Controls.Add(nameLabel, 0, 5);
            nodeTable.Controls.Add(nameBox, 1, 5);

            Label vlessLabel = MakeLabel("节点 JSON");
            vlessLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            vlessLabel.Margin = new Padding(0, 4, 6, 0);

            vlessBox.Multiline = true;
            vlessBox.AcceptsReturn = true;
            vlessBox.AutoSize = false;
            vlessBox.ScrollBars = ScrollBars.Vertical;
            vlessBox.WordWrap = true;
            vlessBox.BorderStyle = BorderStyle.FixedSingle;
            vlessBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            vlessBox.MinimumSize = new Size(0, 180);
            vlessBox.Size = new Size(260, 180);
            vlessBox.Margin = new Padding(2);

            FlowLayoutPanel uuidPanel = new FlowLayoutPanel();
            uuidPanel.FlowDirection = FlowDirection.LeftToRight;
            uuidPanel.WrapContents = false;
            uuidPanel.AutoSize = true;
            uuidPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            uuidPanel.Dock = DockStyle.Fill;
            uuidPanel.Margin = new Padding(2, 4, 2, 2);
            uuidPanel.Padding = Padding.Empty;

            uuidStatus.Text = "UUID：未设置";
            uuidStatus.AutoSize = true;
            uuidStatus.ForeColor = Color.FromArgb(100, 116, 139);
            uuidStatus.Margin = new Padding(0, 4, 10, 0);

            editUuidButton.Text = "编辑 UUID…";
            editUuidButton.AutoSize = true;
            editUuidButton.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            editUuidButton.UseVisualStyleBackColor = true;
            editUuidButton.Margin = new Padding(0);
            editUuidButton.Click += delegate { EditUuid(); };

            uuidPanel.Controls.Add(uuidStatus);
            uuidPanel.Controls.Add(editUuidButton);

            nodeTable.Controls.Add(vlessLabel, 0, 6);
            nodeTable.Controls.Add(vlessBox, 1, 6);
            nodeTable.Controls.Add(uuidPanel, 0, 7);
            nodeTable.SetColumnSpan(uuidPanel, 2);

            ssControls = new Control[] {
                hostLabel, hostBox, nodePortLabel, nodePortBox,
                cipherLabel, cipherCombo, passwordLabel, passwordBox,
                nameLabel, nameBox
            };
            vlessControls = new Control[] { vlessLabel, vlessBox, uuidPanel };

            root.Controls.Add(basicGroup, 0, 0);
            root.Controls.Add(nodeGroup, 1, 0);
            Controls.Add(root);

            protocolCombo.SelectedIndexChanged += delegate
            {
                if (loading) return;
                ApplyProtocolVisibility(true);
            };

            ResetFields();
        }

        private void ImportProfile()
        {
            using (var open = new OpenFileDialog { Filter="Clash 配置 (*.yaml;*.yml)|*.yaml;*.yml", Title="选择本机节点文件" })
            {
                var profiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "io.github.clash-verge-rev.clash-verge-rev", "profiles");
                if (Directory.Exists(profiles)) open.InitialDirectory = profiles;
                if (open.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    if (new FileInfo(open.FileName).Length > 4194304) throw new InvalidDataException();
                    var nodes = ClashImport.Read(File.ReadAllText(open.FileName, new UTF8Encoding(false,true)));
                    if (nodes.Count == 0) throw new InvalidDataException();
                    using (var picker = new Form { Text="选择一个专用 SS 节点", StartPosition=FormStartPosition.CenterParent,
                        ClientSize=new Size(420,270), Font=Font, MinimizeBox=false, MaximizeBox=false, FormBorderStyle=FormBorderStyle.FixedDialog })
                    {
                        var list = new ListBox { Dock=DockStyle.Fill, HorizontalScrollbar=true };
                        foreach (var node in nodes) list.Items.Add(node.ContainsKey("name") ? node["name"] : "SS 节点 " + (list.Items.Count+1));
                        list.SelectedIndex = 0;
                        var ok = new Button { Dock=DockStyle.Bottom, Height=38, Text="填入选中节点", DialogResult=DialogResult.OK };
                        picker.Controls.Add(list);
                        picker.Controls.Add(ok);
                        picker.AcceptButton=ok;
                        if (picker.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return;
                        protocolCombo.SelectedIndex=0;
                        LoadSsNode(nodes[list.SelectedIndex]);
                        exitIPBox.Clear();
                        exitIPBox.Focus();
                    }
                }
                catch { MessageBox.Show(this,"未找到兼容节点。支持分行 YAML、IPv4、AES-GCM、UDP 开启的 SS 节点。","ClaudeGuard"); }
            }
        }

        internal void LoadJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                ResetFields();
                return;
            }
            object parsed = StrictJson.Parse(json);
            Dictionary<string, object> rootFields = parsed as Dictionary<string, object>;
            if (rootFields == null) throw new InvalidDataException("配置顶层必须是 JSON 对象。");
            ResetFields();
            loading = true;
            try
            {
                desktopBox.Text = ReadString(rootFields, "desktop");
                coreBox.Text = ReadString(rootFields, "core");
                interfaceCombo.Text = ReadString(rootFields, "interface");
                exitIPBox.Text = ReadString(rootFields, "expectedExitIP");
                object portValue;
                if (rootFields.TryGetValue("port", out portValue) && portValue is int)
                    SetPort(portBox, (int)portValue, LocalPortDefault);
                else
                    SetPort(portBox, LocalPortDefault, LocalPortDefault);

                Dictionary<string, object> node = null;
                object nodeValue;
                if (rootFields.TryGetValue("node", out nodeValue))
                    node = nodeValue as Dictionary<string, object>;
                if (node != null && ReadString(node, "type") == "vless")
                {
                    protocolCombo.SelectedIndex = 1;
                    vlessUuid = "";
                    vlessBox.Text = "";
                    RenderVlessNode(node);
                }
                else
                {
                    protocolCombo.SelectedIndex = 0;
                    if (node != null) LoadSsNode(node);
                }
            }
            finally { loading = false; }
            ApplyProtocolVisibility(false);
        }

        internal string ToJson()
        {
            Dictionary<string, object> rootFields = new Dictionary<string, object>();
            rootFields["desktop"] = desktopBox.Text;
            rootFields["core"] = coreBox.Text;
            rootFields["interface"] = interfaceCombo.Text;
            rootFields["port"] = (int)portBox.Value;
            rootFields["expectedExitIP"] = exitIPBox.Text;
            rootFields["node"] = BuildNode();
            return SerializeObject(rootFields);
        }

        internal void SetExitIp(string ip)
        {
            string value = (ip ?? "").Trim();
            bool previous = loading;
            loading = true;
            try { exitIPBox.Text = value; }
            finally { loading = previous; }
            exitIpReview.Text = value.Length == 0
                ? "未获取到出口 IP，请手动填写并核对后保存。"
                : "已填入检测结果，请核对后保存。";
            exitIpReview.Visible = true;
            if (exitIpReview.Parent != null) exitIpReview.Parent.PerformLayout();
            root.PerformLayout();
            SyncLayoutSize();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            SyncLayoutSize();
        }

        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            SyncLayoutSize();
        }

        private void SyncLayoutSize()
        {
            if (root == null) return;
            Size minimum = root.MinimumSize;
            int width = Math.Max(minimum.Width, ClientSize.Width);
            int height = Math.Max(minimum.Height, ClientSize.Height);
            if (root.Width != width || root.Height != height)
                root.Size = new Size(width, height);
            if (AutoScrollMinSize != minimum)
                AutoScrollMinSize = minimum;
        }

        private void ResetFields()
        {
            loading = true;
            try
            {
                desktopBox.Text = "";
                coreBox.Text = "";
                interfaceCombo.Text = "";
                exitIPBox.Text = "";
                SetPort(portBox, LocalPortDefault, LocalPortDefault);
                protocolCombo.SelectedIndex = 0;
                hostBox.Text = "";
                SetPort(nodePortBox, NodePortDefault, NodePortDefault);
                cipherCombo.SelectedItem = DefaultCipher;
                passwordBox.Text = "";
                nameBox.Text = "";
                vlessUuid = "";
                vlessBox.Text = "";
                exitIpReview.Visible = false;
            }
            finally { loading = false; }
            ApplyProtocolVisibility(false);
        }

        private void LoadSsNode(Dictionary<string, object> node)
        {
            nameBox.Text = ReadString(node, "name");
            hostBox.Text = ReadString(node, "server");
            object value;
            int port = NodePortDefault;
            if (node.TryGetValue("port", out value) && value is int) port = (int)value;
            SetPort(nodePortBox, port, NodePortDefault);
            SetCipher(ReadString(node, "cipher"));
            passwordBox.Text = ReadString(node, "password");
        }

        private void RenderVlessNode(Dictionary<string, object> node)
        {
            Dictionary<string, object> display = new Dictionary<string, object>();
            string storedUuid = "";
            foreach (KeyValuePair<string, object> pair in node)
            {
                if (pair.Key == "uuid")
                {
                    storedUuid = (pair.Value as string) ?? "";
                    display["uuid"] = HiddenUuid;
                }
                else
                {
                    display[pair.Key] = pair.Value;
                }
            }
            if (!display.ContainsKey("uuid")) display["uuid"] = HiddenUuid;
            vlessUuid = storedUuid;
            vlessBox.Text = SerializeObject(display);
        }

        private Dictionary<string, object> ParseVlessNode()
        {
            object parsed;
            try { parsed = StrictJson.Parse(vlessBox.Text); }
            catch (InvalidDataException)
            {
                throw new InvalidDataException("VLESS 节点 JSON 格式无效，请检查后重试。");
            }
            Dictionary<string, object> node = parsed as Dictionary<string, object>;
            if (node == null) throw new InvalidDataException("VLESS 节点 JSON 必须是对象。");
            object value;
            string edited = node.TryGetValue("uuid", out value) ? value as string : null;
            if (!string.IsNullOrEmpty(edited) && edited != HiddenUuid)
            {
                vlessUuid = edited;
                UpdateUuidStatus();
            }
            node["uuid"] = string.IsNullOrEmpty(vlessUuid) ? "" : vlessUuid;
            node["type"] = "vless";
            return node;
        }

        private Dictionary<string, object> BuildNode()
        {
            if (IsVless()) return ParseVlessNode();
            Dictionary<string, object> node = new Dictionary<string, object>();
            node["type"] = "ss";
            if (!string.IsNullOrEmpty(nameBox.Text)) node["name"] = nameBox.Text;
            node["server"] = hostBox.Text;
            node["port"] = (int)nodePortBox.Value;
            node["cipher"] = (cipherCombo.SelectedItem as string) ?? DefaultCipher;
            node["password"] = passwordBox.Text;
            node["udp"] = true;
            return node;
        }

        private bool IsVless()
        {
            return protocolCombo.SelectedIndex == 1;
        }

        private void ApplyProtocolVisibility(bool seed)
        {
            bool vless = IsVless();
            if (vless && seed && string.IsNullOrWhiteSpace(vlessBox.Text))
                SeedVlessFromSs();
            for (int i = 0; i < ssControls.Length; i++) ssControls[i].Visible = !vless;
            for (int i = 0; i < vlessControls.Length; i++) vlessControls[i].Visible = vless;
            UpdateUuidStatus();
            nodeTable.PerformLayout();
            root.PerformLayout();
            SyncLayoutSize();
        }

        private void SeedVlessFromSs()
        {
            Dictionary<string, object> node = new Dictionary<string, object>();
            node["type"] = "vless";
            if (!string.IsNullOrEmpty(nameBox.Text)) node["name"] = nameBox.Text;
            node["server"] = hostBox.Text;
            node["port"] = (int)nodePortBox.Value;
            node["uuid"] = HiddenUuid;
            node["network"] = "tcp";
            node["tls"] = true;
            node["udp"] = true;
            node["servername"] = "";
            vlessBox.Text = SerializeObject(node);
        }

        private void UpdateUuidStatus()
        {
            uuidStatus.Text = string.IsNullOrEmpty(vlessUuid) ? "UUID：未设置" : "UUID：已隐藏";
        }

        private void EditUuid()
        {
            using (Form dialog = new Form())
            using (Font dialogFont = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point))
            {
                dialog.AutoScaleMode = AutoScaleMode.Dpi;
                dialog.AutoScaleDimensions = new SizeF(96F, 96F);
                dialog.Font = dialogFont;
                dialog.Text = "编辑 UUID";
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.MinimizeBox = false;
                dialog.MaximizeBox = false;
                dialog.ShowInTaskbar = false;
                dialog.ClientSize = new Size(360, 116);

                Label caption = new Label();
                caption.Text = "UUID";
                caption.AutoSize = true;
                caption.Location = new Point(12, 12);

                TextBox uuidBox = new TextBox();
                uuidBox.UseSystemPasswordChar = true;
                uuidBox.Location = new Point(12, 36);
                uuidBox.Width = 336;
                uuidBox.Text = vlessUuid ?? "";

                Button ok = new Button();
                ok.Text = "确定";
                ok.DialogResult = DialogResult.OK;
                ok.Location = new Point(190, 76);
                ok.Size = new Size(76, 28);
                ok.UseVisualStyleBackColor = true;

                Button cancel = new Button();
                cancel.Text = "取消";
                cancel.DialogResult = DialogResult.Cancel;
                cancel.Location = new Point(272, 76);
                cancel.Size = new Size(76, 28);
                cancel.UseVisualStyleBackColor = true;

                dialog.Controls.Add(caption);
                dialog.Controls.Add(uuidBox);
                dialog.Controls.Add(ok);
                dialog.Controls.Add(cancel);
                dialog.AcceptButton = ok;
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
                {
                    vlessUuid = uuidBox.Text.Trim();
                    UpdateUuidStatus();
                }
            }
        }

        private void FillAdapters()
        {
            try
            {
                NetworkInterface[] adapters = NetworkInterface.GetAllNetworkInterfaces();
                Array.Sort(adapters, delegate(NetworkInterface a, NetworkInterface b)
                {
                    string left = a == null ? "" : a.Name;
                    string right = b == null ? "" : b.Name;
                    return string.Compare(left, right, StringComparison.CurrentCultureIgnoreCase);
                });
                for (int i = 0; i < adapters.Length; i++)
                {
                    NetworkInterface adapter = adapters[i];
                    if (adapter == null || string.IsNullOrEmpty(adapter.Name)) continue;
                    if (interfaceCombo.Items.IndexOf(adapter.Name) < 0)
                        interfaceCombo.Items.Add(adapter.Name);
                }
            }
            catch { }
        }

        private void Browse(TextBox target, string title, string filter)
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = title;
                dialog.Filter = filter;
                dialog.CheckFileExists = true;
                dialog.Multiselect = false;
                try
                {
                    string current = target.Text.Trim();
                    if (current.Length > 0)
                    {
                        string directory = Path.GetDirectoryName(current);
                        string file = Path.GetFileName(current);
                        if (!string.IsNullOrEmpty(directory)) dialog.InitialDirectory = directory;
                        if (!string.IsNullOrEmpty(file)) dialog.FileName = file;
                    }
                }
                catch { }
                if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
                    target.Text = dialog.FileName;
            }
        }

        private static void SetupTextBox(TextBox box)
        {
            box.BorderStyle = BorderStyle.FixedSingle;
            box.Dock = DockStyle.Fill;
            box.Margin = new Padding(2);
        }

        private static Label MakeLabel(string text)
        {
            Label label = new Label();
            label.Text = text;
            label.AutoSize = true;
            label.Anchor = AnchorStyles.Left;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.ForeColor = Color.FromArgb(36, 50, 68);
            label.Margin = new Padding(0, 0, 6, 0);
            return label;
        }

        private static Button MakeBrowse(EventHandler click)
        {
            Button button = new Button();
            button.Text = "浏览…";
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.UseVisualStyleBackColor = true;
            button.Margin = new Padding(2, 1, 0, 1);
            button.Click += click;
            return button;
        }

        private static void SetPort(NumericUpDown box, int value, int fallback)
        {
            int minimum = (int)box.Minimum;
            int maximum = (int)box.Maximum;
            if (value < minimum || value > maximum) value = fallback;
            if (value < minimum) value = minimum;
            if (value > maximum) value = maximum;
            box.Value = value;
        }

        private void SetCipher(string cipher)
        {
            if (string.IsNullOrEmpty(cipher)) cipher = DefaultCipher;
            int index = cipherCombo.FindStringExact(cipher);
            if (index < 0)
            {
                cipherCombo.Items.Add(cipher);
                index = cipherCombo.Items.Count - 1;
            }
            cipherCombo.SelectedIndex = index;
        }

        private static string ReadString(Dictionary<string, object> fields, string key)
        {
            if (fields == null) return "";
            object value;
            if (!fields.TryGetValue(key, out value)) return "";
            return (value as string) ?? "";
        }

        private static string SerializeObject(Dictionary<string, object> value)
        {
            StringBuilder builder = new StringBuilder();
            WriteValue(builder, value, 0);
            builder.AppendLine();
            return builder.ToString();
        }

        private static void WriteValue(StringBuilder builder, object value, int indent)
        {
            if (value == null)
            {
                builder.Append("null");
                return;
            }
            string text = value as string;
            if (text != null)
            {
                WriteString(builder, text);
                return;
            }
            if (value is bool)
            {
                builder.Append((bool)value ? "true" : "false");
                return;
            }
            if (value is int)
            {
                builder.Append(((int)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            Dictionary<string, object> map = value as Dictionary<string, object>;
            if (map != null)
            {
                builder.Append('{');
                bool first = true;
                foreach (KeyValuePair<string, object> pair in map)
                {
                    if (!first) builder.Append(',');
                    first = false;
                    builder.AppendLine();
                    AppendIndent(builder, indent + 1);
                    WriteString(builder, pair.Key);
                    builder.Append(": ");
                    WriteValue(builder, pair.Value, indent + 1);
                }
                if (!first)
                {
                    builder.AppendLine();
                    AppendIndent(builder, indent);
                }
                builder.Append('}');
                return;
            }
            object[] list = value as object[];
            if (list != null)
            {
                builder.Append('[');
                for (int i = 0; i < list.Length; i++)
                {
                    if (i > 0) builder.Append(", ");
                    WriteValue(builder, list[i], indent + 1);
                }
                builder.Append(']');
                return;
            }
            WriteString(builder, Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        private static void AppendIndent(StringBuilder builder, int indent)
        {
            builder.Append(' ', indent * 2);
        }

        private static void WriteString(StringBuilder builder, string value)
        {
            builder.Append('"');
            if (value != null)
            {
                for (int i = 0; i < value.Length; i++)
                {
                    char ch = value[i];
                    switch (ch)
                    {
                        case '"': builder.Append("\\\""); break;
                        case '\\': builder.Append("\\\\"); break;
                        case '\b': builder.Append("\\b"); break;
                        case '\f': builder.Append("\\f"); break;
                        case '\n': builder.Append("\\n"); break;
                        case '\r': builder.Append("\\r"); break;
                        case '\t': builder.Append("\\t"); break;
                        default:
                            if (ch < ' ')
                                builder.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                            else
                                builder.Append(ch);
                            break;
                    }
                }
            }
            builder.Append('"');
        }
    }
}
