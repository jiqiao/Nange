// ==========================================================================
//  蒲公英 App 信息提取器（窗口版 · 带列表管理）
//
//  功能：
//    1. 左侧列表显示当前 apps.json 的全部条目（名称/版本/大小/更新/图标/下载地址）
//    2. 支持 添加、修改、删除、上移下移排序，全部在内存中操作
//    3. 「保存到 apps.json」把列表顺序与内容写回配置文件（保留 _readme 等顶层字段）
//    4. 顶部粘贴蒲公英分享页可自动提取 名称/图标/版本/大小/更新时间 填入编辑器
//
//  编译：tools\pgyer-apps\Build.cmd（系统自带 .NET Framework 4.8 的 csc，无需 SDK）
//  运行：双击 tools\pgyer-apps\pgyer-apps.exe
// ==========================================================================

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PgyerApps
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            // .NET Framework 4.x 默认只协商 TLS 1.0/SSL3，蒲公英站点要求 TLS 1.2+，
            // 不显式打开会报「未能创建 SSL/TLS 安全通道」。
            try
            {
                ServicePointManager.SecurityProtocol =
                    SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; // Tls12 | Tls13
            }
            catch (NotSupportedException)
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            }
            ServicePointManager.Expect100Continue = false;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    internal sealed class MainForm : Form
    {
        private const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
            "(KHTML, like Gecko) Chrome/120.0 Safari/537.36";

        private readonly string _root;
        private readonly List<AppItem> _items = new List<AppItem>();
        private readonly ImageList _thumbs = new ImageList();

        private Dictionary<string, object> _rootJson = new Dictionary<string, object>();
        private string _configPath;
        private bool _dirty;
        private bool _loadingList;

        // 顶部：提取
        private TextBox _pgyerUrlBox;
        private Button _extractButton;

        // 左侧：列表
        private ListView _list;
        private Button _upButton;
        private Button _downButton;
        private Button _deleteButton;
        private Button _newButton;

        // 右侧：编辑器
        private TextBox _nameBox;
        private TextBox _versionBox;
        private TextBox _sizeBox;
        private TextBox _updatedBox;
        private TextBox _appUrlBox;
        private TextBox _iconClassBox;
        private TextBox _imgBox;
        private PictureBox _iconPreview;
        private CheckBox _downloadIconCheck;
        private Button _applyButton;
        private Button _clearButton;
        private Label _modeLabel;

        // 底部
        private Button _saveButton;
        private Button _reloadButton;
        private Button _chooseConfigButton;
        private Button _openConfigButton;
        private Label _configLabel;
        private Label _dirtyLabel;
        private TextBox _logBox;

        // 编辑器状态
        private AppItem _selected;      // null 表示正在「新建草稿」
        private byte[] _draftIcon;      // 从蒲公英新下载、尚未落盘的图标
        private string _draftIconUrl;   // 该图标的外链

        public MainForm()
        {
            _root = FindProjectRoot();
            _configPath = Path.Combine(_root, "assets", "data", "apps.json");

            Text = "蒲公英 App 信息提取器";
            ClientSize = new Size(1040, 770);
            MinimumSize = new Size(940, 680);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Font;

            BuildUi();
            LoadConfig();
        }

        // ==============================================================
        // 界面
        // ==============================================================
        private void BuildUi()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(10),
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48F));   // 提取行
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));   // 列表 + 编辑器
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));   // 底部按钮
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 128F));  // 日志
            Controls.Add(root);

            root.Controls.Add(BuildExtractRow(), 0, 0);
            root.Controls.Add(BuildMainArea(), 0, 1);
            root.Controls.Add(BuildBottomRow(), 0, 2);
            root.Controls.Add(BuildLogArea(), 0, 3);
        }

        // --- 顶部提取行 ---
        private Control BuildExtractRow()
        {
            var panel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0),
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            panel.Controls.Add(new Label
            {
                Text = "蒲公英地址",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 4, 10, 0),
            }, 0, 0);

            _pgyerUrlBox = new TextBox
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 7, 10, 0),
                Text = "https://www.pgyer.com/beiliaodengji",
            };
            _pgyerUrlBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OnExtract(); }
            };
            panel.Controls.Add(_pgyerUrlBox, 1, 0);

            _extractButton = new Button
            {
                Text = "提取并填入右侧",
                Size = new Size(130, 30),
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0, 2, 0, 0),
            };
            _extractButton.Click += (s, e) => OnExtract();
            panel.Controls.Add(_extractButton, 2, 0);
            return panel;
        }

        // --- 中部：列表 + 编辑器 ---
        private Control BuildMainArea()
        {
            var split = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 4, 0, 4),
            };
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60F));
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40F));
            split.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            // ---- 左：列表 ----
            var left = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0, 0, 8, 0),
            };
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));

            _thumbs.ColorDepth = ColorDepth.Depth32Bit;
            _thumbs.ImageSize = new Size(26, 26);

            _list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                SmallImageList = _thumbs,
                BorderStyle = BorderStyle.FixedSingle,
            };
            _list.Columns.Add("名称", 170);
            _list.Columns.Add("版本", 74);
            _list.Columns.Add("大小", 80);
            _list.Columns.Add("更新", 90);
            _list.Columns.Add("图标", 64);
            _list.Columns.Add("下载地址", 220);
            _list.SelectedIndexChanged += (s, e) => OnListSelectionChanged();
            _list.KeyDown += OnListKeyDown;
            _list.Resize += (s, e) => AdjustColumns();
            left.Controls.Add(_list, 0, 0);

            var listBtns = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 6, 0, 0),
            };
            _newButton = MakeButton("新建条目", 96);
            _newButton.Click += (s, e) => StartNewDraft();
            _upButton = MakeButton("上移", 74);
            _upButton.Click += (s, e) => MoveSelected(-1);
            _downButton = MakeButton("下移", 74);
            _downButton.Click += (s, e) => MoveSelected(1);
            _deleteButton = MakeButton("删除", 74);
            _deleteButton.Click += (s, e) => DeleteSelected();
            listBtns.Controls.Add(_newButton);
            listBtns.Controls.Add(_upButton);
            listBtns.Controls.Add(_downButton);
            listBtns.Controls.Add(_deleteButton);
            left.Controls.Add(listBtns, 0, 1);

            split.Controls.Add(left, 0, 0);

            // ---- 右：编辑器 ----
            split.Controls.Add(BuildEditor(), 1, 0);
            return split;
        }

        private Control BuildEditor()
        {
            var group = new GroupBox { Text = "条目编辑", Dock = DockStyle.Fill, Margin = new Padding(0) };

            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 9,
                Padding = new Padding(8, 6, 8, 6),
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int i = 0; i < 7; i++)
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));  // 预览
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));  // 按钮
            group.Controls.Add(table);

            _nameBox = AddField(table, 0, "名称");
            _versionBox = AddField(table, 1, "版本");
            _sizeBox = AddField(table, 2, "大小");
            _updatedBox = AddField(table, 3, "更新日期");
            _appUrlBox = AddField(table, 4, "下载地址");
            _iconClassBox = AddField(table, 5, "图标类名");
            _imgBox = AddField(table, 6, "图标图片");

            var previewPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 4, 0, 0),
            };
            _iconPreview = new PictureBox
            {
                Size = new Size(84, 84),
                BorderStyle = BorderStyle.FixedSingle,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.White,
                Margin = new Padding(0, 0, 10, 0),
            };
            _downloadIconCheck = new CheckBox
            {
                Text = "把图标存到 assets\\icons\\\r\n（勾选后写本地相对路径，\r\n不勾选则写图片外链）",
                AutoSize = true,
                Checked = true,
                Margin = new Padding(0, 4, 0, 0),
            };
            previewPanel.Controls.Add(_iconPreview);
            previewPanel.Controls.Add(_downloadIconCheck);
            table.Controls.Add(previewPanel, 0, 7);
            table.SetColumnSpan(previewPanel, 2);

            var actionPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0),
            };
            _applyButton = MakeButton("应用到选中项", 140);
            _applyButton.Click += (s, e) => OnApply();
            _clearButton = MakeButton("清空 / 新建", 110);
            _clearButton.Click += (s, e) => StartNewDraft();
            _modeLabel = new Label
            {
                AutoSize = true,
                ForeColor = Color.Gray,
                Margin = new Padding(8, 8, 0, 0),
                Text = "",
            };
            actionPanel.Controls.Add(_applyButton);
            actionPanel.Controls.Add(_clearButton);
            actionPanel.Controls.Add(_modeLabel);
            table.Controls.Add(actionPanel, 0, 8);
            table.SetColumnSpan(actionPanel, 2);

            return group;
        }

        private static TextBox AddField(TableLayoutPanel table, int row, string label)
        {
            table.Controls.Add(new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 4, 8, 0),
            }, 0, row);

            var box = new TextBox
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 3, 0, 3),
            };
            table.Controls.Add(box, 1, row);
            return box;
        }

        // --- 底部按钮 ---
        private Control BuildBottomRow()
        {
            var panel = new Panel { Dock = DockStyle.Fill };

            _saveButton = new Button
            {
                Text = "保存到 apps.json",
                Location = new Point(0, 2),
                Size = new Size(150, 32),
            };
            _saveButton.Click += (s, e) => OnSave();

            _reloadButton = new Button
            {
                Text = "放弃修改并重载",
                Location = new Point(160, 2),
                Size = new Size(130, 32),
            };
            _reloadButton.Click += (s, e) => OnReload();

            _chooseConfigButton = new Button
            {
                Text = "更换配置文件…",
                Location = new Point(300, 2),
                Size = new Size(126, 32),
            };
            _chooseConfigButton.Click += (s, e) => ChooseConfig();

            _openConfigButton = new Button
            {
                Text = "用记事本打开",
                Location = new Point(436, 2),
                Size = new Size(120, 32),
            };
            _openConfigButton.Click += (s, e) => OpenConfig();

            _configLabel = new Label
            {
                Location = new Point(568, 9),
                Size = new Size(300, 20),
                AutoEllipsis = true,
                ForeColor = Color.Gray,
            };
            _dirtyLabel = new Label
            {
                Location = new Point(0, 36),
                AutoSize = true,
                ForeColor = Color.DarkOrange,
                Text = "",
            };

            panel.Controls.Add(_saveButton);
            panel.Controls.Add(_reloadButton);
            panel.Controls.Add(_chooseConfigButton);
            panel.Controls.Add(_openConfigButton);
            panel.Controls.Add(_configLabel);
            panel.Controls.Add(_dirtyLabel);
            return panel;
        }

        private Control BuildLogArea()
        {
            var group = new GroupBox { Text = "日志", Dock = DockStyle.Fill, Padding = new Padding(8) };
            _logBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(250, 250, 250),
                BorderStyle = BorderStyle.None,
                Font = new Font("Consolas", 9F),
            };
            group.Controls.Add(_logBox);
            return group;
        }

        private static Button MakeButton(string text, int width)
        {
            return new Button { Text = text, Width = width, Height = 30, Margin = new Padding(0, 0, 6, 0) };
        }

        // ==============================================================
        // 配置读写
        // ==============================================================
        private void LoadConfig()
        {
            _items.Clear();
            _rootJson = new Dictionary<string, object>();

            if (File.Exists(_configPath))
            {
                try
                {
                    string text = File.ReadAllText(_configPath, Encoding.UTF8);
                    var parsed = SimpleJson.Parse(text) as Dictionary<string, object>;
                    if (parsed != null) _rootJson = parsed;

                    object appsObj;
                    if (_rootJson.TryGetValue("apps", out appsObj) && appsObj != null && !(appsObj is string))
                    {
                        var seq = appsObj as IEnumerable;
                        if (seq != null)
                        {
                            foreach (object o in seq)
                            {
                                var dict = o as Dictionary<string, object>;
                                if (dict != null) _items.Add(AppItem.FromJson(dict));
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log("读取配置失败：" + ex.Message);
                }
            }
            else
            {
                Log("配置文件不存在，保存时会新建：" + _configPath);
            }

            RefreshList(-1);
            SetDirty(false);
            _configLabel.Text = "配置：" + _configPath;
            Log("已加载 " + _items.Count + " 条 → " + _configPath);
            RefreshThumbnails();
        }

        private void OnReload()
        {
            if (_dirty &&
                MessageBox.Show(this, "当前有未保存的改动，确定放弃并重新加载吗？", "确认",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            LoadConfig();
            StartNewDraft();
        }

        private void OnSave()
        {
            // 右侧还有没加入列表的新条目时先提醒，避免用户以为已经保存了
            if (_selected == null && !string.IsNullOrEmpty(_nameBox.Text.Trim()))
            {
                DialogResult answer = MessageBox.Show(this,
                    "右侧还有一个没加入列表的新条目【" + _nameBox.Text.Trim() + "】，要先加入列表再保存吗？",
                    "提示", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel) return;
                if (answer == DialogResult.Yes)
                {
                    OnApply();
                    if (_selected == null) return;   // 校验没过（比如重名），中止保存
                }
            }

            try
            {
                var serialized = new List<object>();
                for (int i = 0; i < _items.Count; i++)
                {
                    AppItem item = _items[i];
                    if (string.IsNullOrEmpty(item.Name))
                        throw new Exception("第 " + (i + 1) + " 条没有名称，无法保存");

                    Dictionary<string, object> dict = item.Raw ?? new Dictionary<string, object>();
                    SetOrRemove(dict, "name", item.Name);
                    SetOrRemove(dict, "url", item.Url);
                    SetOrRemove(dict, "version", item.Version);
                    SetOrRemove(dict, "size", item.Size);
                    SetOrRemove(dict, "updated", item.Updated);
                    SetOrRemove(dict, "icon", item.Icon);
                    SetOrRemove(dict, "img", item.Img);
                    serialized.Add(dict);
                }

                _rootJson["apps"] = serialized.ToArray();

                Directory.CreateDirectory(Path.GetDirectoryName(_configPath));
                var sb = new StringBuilder();
                SimpleJson.Write(_rootJson, sb);
                sb.Append("\n");
                File.WriteAllText(_configPath, sb.ToString(), new UTF8Encoding(false));

                SetDirty(false);
                Log("已保存 " + _items.Count + " 条 → " + _configPath);
                MessageBox.Show(this, "已保存 " + _items.Count + " 条到：\r\n" + _configPath,
                    "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Log("保存失败：" + ex.Message);
                MessageBox.Show(this, "保存失败：\r\n" + ex.Message, "出错了",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void SetOrRemove(Dictionary<string, object> dict, string key, string value)
        {
            if (string.IsNullOrEmpty(value)) dict.Remove(key);
            else dict[key] = value;
        }

        private void ChooseConfig()
        {
            if (_dirty &&
                MessageBox.Show(this, "当前有未保存的改动，切换配置文件会丢失，继续吗？", "确认",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要编辑的 apps.json";
                dlg.Filter = "JSON 配置 (*.json)|*.json|所有文件 (*.*)|*.*";
                dlg.InitialDirectory = Path.GetDirectoryName(_configPath);
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _configPath = dlg.FileName;
                    LoadConfig();
                    StartNewDraft();
                    Log("配置文件切换为：" + _configPath);
                }
            }
        }

        private void OpenConfig()
        {
            try
            {
                if (File.Exists(_configPath)) Process.Start("notepad.exe", "\"" + _configPath + "\"");
                else MessageBox.Show(this, "配置文件还不存在，先点「保存到 apps.json」生成。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { Log("打开失败：" + ex.Message); }
        }

        // ==============================================================
        // 列表
        // ==============================================================
        private void RefreshList(int selectIndex)
        {
            _loadingList = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            _thumbs.Images.Clear();

            for (int i = 0; i < _items.Count; i++)
            {
                AppItem item = _items[i];
                var row = new ListViewItem(item.Name ?? "(未命名)");
                row.SubItems.Add(item.Version ?? "");
                row.SubItems.Add(item.Size ?? "");
                row.SubItems.Add(item.Updated ?? "");
                row.SubItems.Add(IconSourceText(item));
                row.SubItems.Add(item.Url ?? "");
                if (item.Thumb != null)
                {
                    _thumbs.Images.Add(ThumbImage(item.Thumb));
                    row.ImageIndex = _thumbs.Images.Count - 1;
                }
                _list.Items.Add(row);
                item.Row = row;
            }

            _list.EndUpdate();
            _loadingList = false;
            AdjustColumns();

            if (selectIndex >= 0 && selectIndex < _list.Items.Count)
            {
                _list.Items[selectIndex].Selected = true;
                _list.Items[selectIndex].Focused = true;
                _list.EnsureVisible(selectIndex);
            }
            UpdateEditorMode();
        }

        /// <summary>最后一列（下载地址）吃掉剩余宽度，避免出现横向滚动条。</summary>
        private void AdjustColumns()
        {
            if (_list.Columns.Count == 0) return;
            int used = 0;
            for (int i = 0; i < _list.Columns.Count - 1; i++) used += _list.Columns[i].Width;
            int rest = _list.ClientSize.Width - used - 2;
            _list.Columns[_list.Columns.Count - 1].Width = Math.Max(120, rest);
        }

        private static string IconSourceText(AppItem item)
        {
            if (!string.IsNullOrEmpty(item.Img)) return "图片";
            if (!string.IsNullOrEmpty(item.Icon)) return "内置";
            return "—";
        }

        private void OnListSelectionChanged()
        {
            if (_loadingList) return;
            if (_list.SelectedIndices.Count == 0)
            {
                _selected = null;
            }
            else
            {
                _selected = _items[_list.SelectedIndices[0]];
                FillEditor(_selected);
            }
            UpdateEditorMode();
        }

        private void OnListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Delete) { DeleteSelected(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.Up) { MoveSelected(-1); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.Down) { MoveSelected(1); e.Handled = true; }
        }

        private void MoveSelected(int delta)
        {
            if (_selected == null) return;
            int index = _items.IndexOf(_selected);
            int target = index + delta;
            if (index < 0 || target < 0 || target >= _items.Count) return;

            _items.RemoveAt(index);
            _items.Insert(target, _selected);
            SetDirty(true);
            RefreshList(target);
            Log("已移动【" + _selected.Name + "】到第 " + (target + 1) + " 位");
        }

        private void DeleteSelected()
        {
            if (_selected == null) return;
            if (MessageBox.Show(this, "确定从列表删除【" + _selected.Name + "】吗？\r\n（保存后才会真正写入 apps.json）",
                    "确认删除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            int index = _items.IndexOf(_selected);
            _items.Remove(_selected);
            _selected = null;
            SetDirty(true);
            RefreshList(Math.Min(index, _items.Count - 1));
            StartNewDraft();
            Log("已从列表删除一条，剩 " + _items.Count + " 条");
        }

        // ==============================================================
        // 编辑器
        // ==============================================================
        private void FillEditor(AppItem item)
        {
            _nameBox.Text = item.Name ?? "";
            _versionBox.Text = item.Version ?? "";
            _sizeBox.Text = item.Size ?? "";
            _updatedBox.Text = item.Updated ?? "";
            _appUrlBox.Text = item.Url ?? "";
            _iconClassBox.Text = item.Icon ?? "";
            _imgBox.Text = item.Img ?? "";
            _iconPreview.Image = item.Thumb != null ? ThumbImage(item.Thumb) : null;
            _draftIcon = null;
            _draftIconUrl = null;
        }

        private void StartNewDraft()
        {
            _loadingList = true;
            _list.SelectedItems.Clear();
            _loadingList = false;
            _selected = null;

            _nameBox.Text = "";
            _versionBox.Text = "";
            _sizeBox.Text = "";
            _updatedBox.Text = "";
            _appUrlBox.Text = "";
            _iconClassBox.Text = "";
            _imgBox.Text = "";
            _iconPreview.Image = null;
            _draftIcon = null;
            _draftIconUrl = null;
            UpdateEditorMode();
        }

        private void UpdateEditorMode()
        {
            bool hasSelection = _selected != null;
            _applyButton.Text = hasSelection ? "应用到选中项" : "添加到列表";
            _modeLabel.Text = hasSelection
                ? "正在编辑：" + (_selected.Name ?? "")
                : "新条目草稿（点「添加到列表」加入，或粘贴蒲公英地址自动提取）";
            _upButton.Enabled = hasSelection;
            _downButton.Enabled = hasSelection;
            _deleteButton.Enabled = hasSelection;
        }

        private void OnApply()
        {
            string name = _nameBox.Text.Trim();
            if (name.Length == 0)
            {
                MessageBox.Show(this, "名称不能为空。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _nameBox.Focus();
                return;
            }

            foreach (AppItem other in _items)
            {
                if (other != _selected &&
                    string.Equals(other.Name, name, StringComparison.Ordinal))
                {
                    MessageBox.Show(this, "列表里已经有同名条目【" + name + "】，请先改名。", "提示",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            AppItem target = _selected;
            bool isNew = target == null;
            if (isNew) target = new AppItem();

            target.Name = name;
            target.Version = _versionBox.Text.Trim();
            target.Size = _sizeBox.Text.Trim();
            target.Updated = _updatedBox.Text.Trim();
            target.Url = _appUrlBox.Text.Trim();
            target.Icon = _iconClassBox.Text.Trim();

            string img = _imgBox.Text.Trim();
            if (_draftIcon != null)
            {
                if (_downloadIconCheck.Checked)
                {
                    try
                    {
                        string dir = Path.Combine(_root, "assets", "icons");
                        Directory.CreateDirectory(dir);
                        string dest = Path.Combine(dir, Slug(name) + GuessExtension(_draftIcon));
                        File.WriteAllBytes(dest, _draftIcon);
                        img = Relative(_root, dest);
                        Log("图标已保存：" + img);
                    }
                    catch (Exception ex)
                    {
                        Log("图标保存失败，改用外链：" + ex.Message);
                        img = _draftIconUrl ?? img;
                    }
                }
                else
                {
                    img = _draftIconUrl ?? img;
                }
                target.Thumb = _draftIcon;
            }
            target.Img = img;

            if (isNew)
            {
                _items.Add(target);
                _selected = target;
                Log("已添加【" + target.Name + "】，点「保存到 apps.json」写入文件");
            }
            else
            {
                Log("已更新【" + target.Name + "】");
            }

            _draftIcon = null;
            _draftIconUrl = null;
            SetDirty(true);
            RefreshList(_items.IndexOf(target));
        }

        // ==============================================================
        // 蒲公英提取（填入右侧编辑器）
        // ==============================================================
        private async void OnExtract()
        {
            string url = (_pgyerUrlBox.Text ?? "").Trim();
            if (url.Length == 0)
            {
                MessageBox.Show(this, "请先填写蒲公英下载页地址。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "地址需要以 http:// 或 https:// 开头。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _extractButton.Enabled = false;
            Log("开始提取：" + url);

            try
            {
                string html = await Task.Run(() => FetchText(url));
                AppEntry entry = Extract(html, url);
                if (string.IsNullOrEmpty(entry.Name))
                    throw new Exception("没能解析出应用名称，页面结构可能已改版");

                StartNewDraft();
                _nameBox.Text = entry.Name;
                _versionBox.Text = entry.Version ?? "";
                _sizeBox.Text = entry.Size ?? "";
                _updatedBox.Text = entry.Updated ?? "";
                _appUrlBox.Text = url;
                _iconClassBox.Text = "fa-solid fa-mobile-screen-button";
                _imgBox.Text = entry.IconUrl ?? "";
                _draftIconUrl = entry.IconUrl;
                UpdateEditorMode();

                Log(string.Format("名称={0}  版本={1}  build={2}  大小={3}  更新={4}（原文“{5}”）",
                    entry.Name, entry.Version, entry.Build, entry.Size, entry.Updated, entry.UpdatedRaw));

                if (!string.IsNullOrEmpty(entry.IconUrl))
                {
                    try
                    {
                        byte[] bytes = await Task.Run(() => DownloadBytes(entry.IconUrl));
                        _draftIcon = bytes;
                        _iconPreview.Image = ThumbImage(bytes);
                        Log("图标下载成功，" + bytes.Length + " 字节（" + GuessExtension(bytes) + "），确认无误后点「添加到列表」");
                    }
                    catch (Exception ex)
                    {
                        Log("图标下载失败（会改用外链）：" + ex.Message);
                    }
                }
                else
                {
                    Log("页面里没有找到图标，图标字段留空。");
                }
            }
            catch (Exception ex)
            {
                Log("提取失败：" + ex.Message);
                MessageBox.Show(this, "提取失败：\r\n" + ex.Message, "出错了",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _extractButton.Enabled = true;
            }
        }

        // ==============================================================
        // 图标缩略图
        // ==============================================================
        private async void RefreshThumbnails()
        {
            var snapshot = new List<AppItem>(_items);
            foreach (AppItem item in snapshot)
            {
                if (string.IsNullOrEmpty(item.Img) || item.Thumb != null) continue;
                string src = item.Img;
                byte[] bytes = null;
                try { bytes = await Task.Run(() => TryLoadIconBytes(src)); }
                catch { bytes = null; }
                if (bytes == null) continue;

                item.Thumb = bytes;
                if (item.Row != null && item.Row.ListView == _list)
                {
                    _thumbs.Images.Add(ThumbImage(bytes));
                    item.Row.ImageIndex = _thumbs.Images.Count - 1;
                }
            }
        }

        private byte[] TryLoadIconBytes(string src)
        {
            try
            {
                if (src.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return HttpGet(src);
                string path = Path.IsPathRooted(src) ? src : Path.Combine(_root, src.Replace('/', '\\'));
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch { return null; }
        }

        private static Bitmap ThumbImage(byte[] bytes)
        {
            using (var ms = new MemoryStream(bytes))
            using (Image img = Image.FromStream(ms))
            {
                var bmp = new Bitmap(26, 26);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.Clear(Color.Transparent);
                    float scale = Math.Min(26f / img.Width, 26f / img.Height);
                    int w = Math.Max(1, (int)(img.Width * scale));
                    int h = Math.Max(1, (int)(img.Height * scale));
                    g.DrawImage(img, (26 - w) / 2, (26 - h) / 2, w, h);
                }
                return bmp;
            }
        }

        // ==============================================================
        // 杂项
        // ==============================================================
        private void SetDirty(bool dirty)
        {
            _dirty = dirty;
            _dirtyLabel.Text = dirty ? "● 有未保存的改动（点「保存到 apps.json」写入文件）" : "";
            Text = "蒲公英 App 信息提取器" + (dirty ? " *" : "");
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_dirty)
            {
                DialogResult r = MessageBox.Show(this,
                    "有未保存的改动，关闭前保存吗？", "确认",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) { e.Cancel = true; return; }
                if (r == DialogResult.Yes) { OnSave(); if (_dirty) { e.Cancel = true; return; } }
            }
            base.OnFormClosing(e);
        }

        private void Log(string message)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + "\r\n";
            _logBox.AppendText(line);
            _logBox.SelectionStart = _logBox.TextLength;
            _logBox.ScrollToCaret();
        }

        // ==============================================================
        // 解析与网络
        // ==============================================================
        private static string FindProjectRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "assets")) &&
                    File.Exists(Path.Combine(dir.FullName, "index.html")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            dir = new DirectoryInfo(Directory.GetCurrentDirectory());
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "assets"))) return dir.FullName;
                dir = dir.Parent;
            }
            return Directory.GetCurrentDirectory();
        }

        private static string Relative(string root, string path)
        {
            return path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? path.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/')
                : path;
        }

        private static string Slug(string name)
        {
            string slug = Regex.Replace(name ?? "app", "[^\\w\\u4e00-\\u9fa5]+", "-").Trim('-');
            return slug.Length == 0 ? "app" : slug;
        }

        private static HttpWebRequest NewRequest(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = UserAgent;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.Accept = "text/html,application/xhtml+xml,image/*,*/*";
            req.Headers.Add("Accept-Language", "zh-CN,zh;q=0.9");
            req.Timeout = 40000;
            req.ReadWriteTimeout = 40000;
            return req;
        }

        private static byte[] HttpGet(string url)
        {
            HttpWebRequest req = NewRequest(url);
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                byte[] buffer = new byte[8192];
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0) ms.Write(buffer, 0, n);
                return ms.ToArray();
            }
        }

        private static string FetchText(string url)
        {
            // 蒲公英页面固定 UTF-8，显式解码避免响应头缺 charset 时乱码
            return Encoding.UTF8.GetString(HttpGet(url));
        }

        private static byte[] DownloadBytes(string url)
        {
            return HttpGet(url);
        }

        private static string GuessExtension(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 12) return ".png";
            if (bytes[0] == 0x89 && bytes[1] == 0x50) return ".png";
            if (bytes[0] == 0xFF && bytes[1] == 0xD8) return ".jpg";
            if (bytes[0] == 0x47 && bytes[1] == 0x49) return ".gif";
            if (bytes[0] == 0x52 && bytes[1] == 0x49 &&
                bytes[8] == 0x57 && bytes[9] == 0x45) return ".webp";
            return ".png";
        }

        private static AppEntry Extract(string html, string url)
        {
            var entry = new AppEntry();
            entry.Url = url;

            entry.Name = FirstMatch(html,
                "<meta[^>]+property=[\"']og:title[\"'][^>]+content=[\"']([^\"']+)[\"']",
                "<meta[^>]+content=[\"']([^\"']+)[\"'][^>]+property=[\"']og:title[\"']",
                "<h1[^>]*>\\s*([^<]+?)\\s*</h1>",
                "<title>\\s*(.+?)\\s*[-–|]");

            entry.IconUrl = FirstMatch(html,
                "<meta[^>]+property=[\"']og:image[\"'][^>]+content=[\"']([^\"']+)[\"']",
                "<link[^>]+rel=[\"']apple-touch-icon[\"'][^>]+href=[\"']([^\"']+)[\"']");

            entry.Version = FirstMatch(html, "版本\\s*[：:]\\s*([0-9][0-9A-Za-z._\\-]*)");
            entry.Build = FirstMatch(html, "\\(build\\s*(\\d+)\\)");
            entry.Size = FirstMatch(html, "大小\\s*[：:]\\s*([0-9.]+\\s*[KMGT]i?B)");

            string raw = FirstMatch(html, "更新时间\\s*[：:]\\s*([^<\\s][^<]*)");
            entry.UpdatedRaw = raw == null ? null : raw.Trim();
            entry.Updated = NormalizeUpdated(entry.UpdatedRaw);
            return entry;
        }

        private static string FirstMatch(string text, params string[] patterns)
        {
            foreach (string pattern in patterns)
            {
                Match m = Regex.Match(text, pattern, RegexOptions.Singleline | RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string value = m.Groups[1].Value.Trim();
                    if (value.Length > 0) return value;
                }
            }
            return null;
        }

        /// <summary>「1 天前」「3 小时前」「刚刚」→ yyyy-MM-dd；无法精确换算的原样保留。</summary>
        private static string NormalizeUpdated(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            raw = raw.Trim();
            DateTime today = DateTime.Today;

            if (raw == "刚刚" || raw == "今天" || raw == "今天更新")
                return today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            Match m = Regex.Match(raw, "^(\\d+)\\s*(分钟|小时|天|周|月|年)\\s*前$");
            if (m.Success)
            {
                int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                switch (m.Groups[2].Value)
                {
                    case "分钟":
                    case "小时":
                        return today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    case "天":
                        return today.AddDays(-n).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    case "周":
                        return today.AddDays(-7 * n).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    default:
                        return raw;
                }
            }
            return raw;
        }

        // ==============================================================
        // 数据模型
        // ==============================================================
        private sealed class AppItem
        {
            public string Name;
            public string Url;
            public string Version;
            public string Size;
            public string Updated;
            public string Icon;
            public string Img;

            public byte[] Thumb;                             // 列表缩略图缓存
            public ListViewItem Row;                          // 对应的列表行
            public Dictionary<string, object> Raw;            // 原始 JSON，保留未知字段

            public static AppItem FromJson(Dictionary<string, object> dict)
            {
                var item = new AppItem();
                item.Raw = dict;
                item.Name = Str(dict, "name");
                item.Url = Str(dict, "url");
                item.Version = Str(dict, "version");
                item.Size = Str(dict, "size");
                item.Updated = Str(dict, "updated");
                if (string.IsNullOrEmpty(item.Updated)) item.Updated = Str(dict, "date");
                item.Icon = Str(dict, "icon");
                item.Img = Str(dict, "img");
                return item;
            }

            private static string Str(Dictionary<string, object> dict, string key)
            {
                object value;
                return dict.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : null;
            }
        }

        private sealed class AppEntry
        {
            public string Name;
            public string Url;
            public string IconUrl;
            public string Version;
            public string Build;
            public string Size;
            public string UpdatedRaw;
            public string Updated;
        }
    }

    /// <summary>
    /// 极简 JSON 读写：2 空格缩进、中文不转义，保证 apps.json 可直接人工编辑、git diff 可读。
    /// </summary>
    internal static class SimpleJson
    {
        public static object Parse(string text)
        {
            int i = 0;
            return ParseValue(text, ref i);
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWhitespace(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't') { i += 4; return true; }
            if (c == 'f') { i += 5; return false; }
            if (c == 'n') { i += 4; return null; }
            return ParseNumber(s, ref i);
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            i++;
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return dict; }
            while (i < s.Length)
            {
                SkipWhitespace(s, ref i);
                string key = ParseString(s, ref i);
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                dict[key] = ParseValue(s, ref i);
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') i++;
                break;
            }
            return dict;
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var list = new List<object>();
            i++;
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }
            while (i < s.Length)
            {
                list.Add(ParseValue(s, ref i));
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') i++;
                break;
            }
            return list;
        }

        private static string ParseString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') return "";
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (i + 3 < s.Length)
                            {
                                sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                                i += 4;
                            }
                            break;
                        default: sb.Append(e); break;
                    }
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static object ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && "-+.eE0123456789".IndexOf(s[i]) >= 0) i++;
            string raw = s.Substring(start, i - start);
            long l;
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return l;
            double d;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            return raw;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        public static void Write(object value, StringBuilder sb)
        {
            WriteValue(value, sb, 0);
        }

        private static void WriteValue(object value, StringBuilder sb, int indent)
        {
            if (value == null) { sb.Append("null"); return; }

            var dict = value as IDictionary<string, object>;
            if (dict != null)
            {
                if (dict.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                int idx = 0;
                foreach (KeyValuePair<string, object> kv in dict)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    sb.Append(Quote(kv.Key)).Append(": ");
                    WriteValue(kv.Value, sb, indent + 1);
                    if (++idx < dict.Count) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(' ', indent * 2).Append('}');
                return;
            }

            var arr = value as IEnumerable;
            if (arr != null && !(value is string))
            {
                var items = new List<object>();
                foreach (object o in arr) items.Add(o);
                if (items.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\n");
                for (int i = 0; i < items.Count; i++)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    WriteValue(items[i], sb, indent + 1);
                    if (i < items.Count - 1) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(' ', indent * 2).Append(']');
                return;
            }

            if (value is bool) { sb.Append(((bool)value) ? "true" : "false"); return; }
            if (value is long || value is int || value is double || value is decimal || value is float)
            {
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }

            sb.Append(Quote(Convert.ToString(value)));
        }

        public static string Quote(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
