using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using static AdvancedSenderRouting.Texts;

namespace AdvancedSenderRouting
{
    internal sealed class Manager : Form, IView
    {
        private static readonly Color Ink = Color.FromArgb(25, 45, 70);
        private static readonly Color Accent = Color.FromArgb(8, 102, 102);
        private static readonly Color Paper = Color.FromArgb(243, 247, 250);
        private static readonly Color Muted = Color.FromArgb(66, 87, 107);
        private readonly MenuStrip menus = new MenuStrip();
        private readonly DataGridView grid = new DataGridView();
        private readonly FlowLayoutPanel commands = Bar(), actions = Bar();
        private readonly Label user = new Label(), state = new Label(), help = new Label();
        private readonly Button language = MakeButton("");
        private readonly Dictionary<string, Command> available = new Dictionary<string, Command>();
        private Session session;

        [STAThread]
        public static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                SetLanguage(args);
                using (var app = new Manager()) Application.Run(app);
                return 0;
            }
            catch (Exception ex) { Error(ex); return 1; }
        }

        private static void Error(Exception ex)
        {
            MessageBox.Show(ex.Message, "Advanced Sender Routing", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private static FlowLayoutPanel Bar()
        {
            return new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, Padding = new Padding(12, 4, 12, 4), AutoSize = true,
                WrapContents = true, Margin = Padding.Empty, BackColor = Paper
            };
        }

        private static Button MakeButton(string caption, bool primary = false)
        {
            var button = new Button
            {
                Text = caption, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(10, 4, 10, 4), FlatStyle = FlatStyle.Flat,
                MinimumSize = new Size(68, 34),
                ForeColor = primary ? Color.White : Ink, BackColor = primary ? Accent : Color.White
            };
            button.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(197, 211, 221);
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(5, 80, 84) : Color.FromArgb(229, 241, 247);
            return button;
        }

        private Manager()
        {
            Font = new Font("Segoe UI", 10);
            Text = "Advanced Sender Routing  •  " + Environment.MachineName;
            BackColor = Paper;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            MinimumSize = new Size(810, 520);
            ClientSize = new Size(1170, 715);
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = Padding.Empty
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < layout.RowCount; i++)
                layout.RowStyles.Add(new RowStyle(i == 3 ? SizeType.Percent : SizeType.AutoSize, 100));
            Controls.Add(layout);

            var header = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, AutoSize = true,
                BackColor = Ink, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(16, 8, 16, 8) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(new Label { Text = "Advanced Sender Routing", ForeColor = Color.White, AutoSize = true,
                Anchor = AnchorStyles.Left, Font = new Font("Segoe UI Semibold", 15) }, 0, 0);
            user.TextAlign = ContentAlignment.MiddleRight;
            user.AutoEllipsis = true;
            user.ForeColor = Color.FromArgb(219, 237, 247);
            user.Dock = DockStyle.Fill;
            header.Controls.Add(user, 1, 0);
            language.Click += (s, e) => { Russian = !Russian; RefreshView(); };
            header.Controls.Add(language, 2, 0);
            layout.Controls.Add(header, 0, 0);

            MainMenuStrip = menus;
            menus.BackColor = Color.White;
            menus.Padding = new Padding(12, 5, 12, 5);
            menus.Font = Font;
            layout.Controls.Add(menus, 0, 1);
            layout.Controls.Add(commands, 0, 2);

            grid.Dock = DockStyle.Fill;
            grid.Margin = new Padding(16, 0, 16, 0);
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.BackgroundColor = Color.White;
            grid.BorderStyle = BorderStyle.None;
            grid.ReadOnly = true;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.RowHeadersVisible = false;
            grid.RowTemplate.Height = Font.Height + 15;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.GridColor = Color.FromArgb(226, 233, 239);
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(226, 236, 243),
                ForeColor = Ink, Padding = new Padding(3, 8, 3, 8), Font = new Font(Font, FontStyle.Bold) };
            grid.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.White, ForeColor = Ink,
                SelectionBackColor = Accent, SelectionForeColor = Color.White, Padding = new Padding(4, 0, 4, 0) };
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(247, 250, 252);
            grid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) InvokeCommand("edit"); };
            layout.Controls.Add(grid, 0, 3);

            var statusBar = Bar();
            statusBar.Padding = new Padding(16, 5, 16, 5);
            state.AutoSize = help.AutoSize = true;
            state.Font = new Font(Font, FontStyle.Bold);
            state.ForeColor = Accent; help.ForeColor = Muted;
            statusBar.Controls.Add(state); statusBar.Controls.Add(help);
            layout.Controls.Add(statusBar, 0, 4);
            layout.Controls.Add(actions, 0, 5);
            Shown += (s, e) =>
            {
                try { session = new Session(this, Client.Call); RefreshView(); }
                catch (Exception ex) { Error(ex); Close(); }
            };
            FormClosing += (s, e) =>
            {
                if (session != null && session.Dirty)
                    e.Cancel = !Confirm(T("Выход", "Quit"),
                        T("Отменить несохранённые изменения?", "Discard unsaved changes?"));
            };
        }

        private void InvokeCommand(string key)
        {
            Command cmd;
            if (!available.TryGetValue(key, out cmd)) return;
            int index = grid.CurrentRow == null ? -1 : grid.CurrentRow.Index;
            if (cmd.NeedsRule && index < 0) return;
            session.Selection = index;
            try { cmd.Execute(index); }
            catch (Exception ex) { Error(ex); }
            RefreshView();
        }

        private static void EmptyBar(FlowLayoutPanel row)
        {
            while (row.Controls.Count != 0) row.Controls[0].Dispose();
        }

        private void Buttons(FlowLayoutPanel row, params string[] keys)
        {
            EmptyBar(row);
            foreach (string key in keys)
            {
                Command item;
                if (!available.TryGetValue(key, out item)) continue;
                var button = MakeButton(item.Name, key == "publish" || key == "test");
                button.Enabled = !item.NeedsRule || grid.Rows.Count != 0;
                button.Click += (s, e) => InvokeCommand(key);
                row.Controls.Add(button);
            }
            row.Visible = row.Controls.Count > 0;
        }

        private static Keys Shortcut(string key)
        {
            switch (key)
            {
                case "add": return Keys.Control | Keys.N;
                case "edit": return Keys.Control | Keys.E;
                case "reload": return Keys.F5;
                case "save": return Keys.Control | Keys.S;
                case "test": return Keys.Control | Keys.T;
                case "diff": return Keys.Control | Keys.D;
                default: return Keys.None;
            }
        }

        private void RefreshView()
        {
            if (session == null) return;
            SuspendLayout();
            try
            {
                user.Text = session.User;
                language.Text = T("English", "Русский");
                var rules = session.Rules;
                state.Text = session.State + "    •    " + rules.Length + T(" правил", " rules");
                help.Text = T("Приоритет сверху вниз. Применяется первое совпадение.",
                              "Rules run from top to bottom. First match wins.");
                if (session.Admin && !string.IsNullOrEmpty(session.Web)) help.Text += "    •    " + session.Web;
                available.Clear();
                while (menus.Items.Count != 0) menus.Items[0].Dispose();
                foreach (var group in session.Commands().GroupBy(c => c.Group))
                {
                    var top = new ToolStripMenuItem(group.Key);
                    foreach (var item in group)
                    {
                        available[item.Key] = item;
                        var option = new ToolStripMenuItem(item.Name) { ShortcutKeys = Shortcut(item.Key),
                            Enabled = !item.NeedsRule || rules.Length != 0 };
                        option.Click += (s, e) => InvokeCommand(item.Key);
                        top.DropDownItems.Add(option);
                    }
                    menus.Items.Add(top);
                }
                grid.Rows.Clear();
                grid.Columns.Clear();
                var names = new[] { "#", T("Статус", "State"), T("Правило", "Rule"), T("Отправитель", "Sender"),
                    T("Получатель", "Recipient"), T("Маршрут", "Route"), T("Псевдоним", "Alias") };
                int[] widths = { 48, 80, 155, 175, 175, 155, 145 };
                for (int i = 0; i < names.Length; i++)
                    grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = names[i],
                        SortMode = DataGridViewColumnSortMode.NotSortable, MinimumWidth = widths[i],
                        FillWeight = widths[i], AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
                for (int i = 0; i < rules.Length; i++)
                {
                    var r = rules[i];
                    bool active = Session.Enabled(r);
                    grid.Rows.Add(i + 1, active ? T("Вкл.", "On") : T("Выкл.", "Off"), Session.Attr(r, "name"),
                        Session.Condition(r, "sender"), Session.Condition(r, "recipient"),
                        Session.Attr(r, "addressSpace"), Session.Attr(r, "sendAsAlias"));
                    if (!active) grid.Rows[i].DefaultCellStyle.ForeColor = Muted;
                }
                if (rules.Length > 0)
                    grid.CurrentCell = grid.Rows[Math.Max(0, Math.Min(session.Selection, rules.Length - 1))].Cells[0];
                Buttons(commands, "test", "add", "edit", "copy", "toggle", "up", "down", "delete", "reload");
                Buttons(actions, "save", "draft", "diff", "history", "publish");
            }
            finally { ResumeLayout(true); }
        }

        public TResult Wait<TResult>(Func<TResult> operation)
        {
            var job = Task.Run(operation);
            if (!((IAsyncResult)job).AsyncWaitHandle.WaitOne(120))
            {
                using (var busy = Dialog(T("Ожидание ответа…", "Waiting for a response…"), 430, 50))
                {
                    busy.ControlBox = false;
                    busy.FormBorderStyle = FormBorderStyle.FixedDialog;
                    busy.Controls.Add(new ProgressBar { Style = ProgressBarStyle.Marquee, Dock = DockStyle.Top });
                    busy.Shown += async (s, e) =>
                    {
                        // Allow the dialog's message loop to start even for an already-completed task.
                        await Task.Yield();
                        try { await job; }
                        catch (Exception) { /* GetResult below rethrows on the owning UI thread. */ }
                        busy.Close();
                    };
                    busy.ShowDialog(this);
                }
            }
            return job.GetAwaiter().GetResult();
        }

        private Form Dialog(string title, int width, int height)
        {
            var bounds = Screen.FromControl(this).WorkingArea;
            return new Form
            {
                Text = title, Font = Font, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false,
                ShowInTaskbar = false, BackColor = Color.White, ForeColor = Ink, Padding = new Padding(14),
                ClientSize = new Size(Math.Min(bounds.Width - 48, width), Math.Min(bounds.Height - 90, height))
            };
        }

        private static FlowLayoutPanel DialogButtons(Form box, string primary, string secondary)
        {
            var bar = Bar();
            bar.Dock = DockStyle.Bottom;
            bar.BackColor = Color.White;
            bar.FlowDirection = FlowDirection.RightToLeft;
            bar.Padding = new Padding(0, 8, 0, 0);
            var confirm = MakeButton(primary, true);
            confirm.DialogResult = DialogResult.OK;
            box.AcceptButton = confirm;
            bar.Controls.Add(confirm);
            if (secondary != null)
            {
                var cancel = MakeButton(secondary);
                cancel.DialogResult = DialogResult.Cancel;
                box.CancelButton = cancel;
                bar.Controls.Add(cancel);
            }
            else box.CancelButton = confirm;
            box.Controls.Add(bar);
            return bar;
        }

        public bool Ask(string title, string hint, params Field[] fields)
        {
            using (var box = Dialog(title, 795, 160 + fields.Length * (Font.Height + 27)))
            {
                var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
                var table = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true };
                table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var inputs = new List<Control>();
                for (int i = 0; i < fields.Length; i++)
                {
                    var f = fields[i];
                    table.Controls.Add(new Label { Text = f.Label, AutoSize = true, Anchor = AnchorStyles.Left,
                        UseMnemonic = false, Margin = new Padding(0, 7, 18, 7) }, 0, i);
                    Control input;
                    if (f.Choices == null)
                        input = new TextBox { Text = f.Value, MaxLength = 524288 };
                    else
                    {
                        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                            DropDownWidth = 740, IntegralHeight = false, DropDownHeight = 250 };
                        combo.Items.AddRange(f.Captions);
                        combo.SelectedIndex = Math.Max(0, Array.IndexOf(f.Choices, f.Value));
                        input = combo;
                    }
                    input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                    input.Margin = new Padding(0, 7, 4, 7);
                    input.AccessibleName = f.Label;
                    table.Controls.Add(input, 1, i);
                    inputs.Add(input);
                }
                scroll.Controls.Add(table);
                box.Controls.Add(scroll);
                box.Controls.Add(new Label { Text = hint, Dock = DockStyle.Top, Height = Font.Height * 4,
                    ForeColor = Muted, UseMnemonic = false });
                DialogButtons(box, T("Продолжить", "Continue"), T("Отмена", "Cancel"));
                if (box.ShowDialog(this) != DialogResult.OK) return false;
                for (int i = 0; i < fields.Length; i++)
                {
                    var combo = inputs[i] as ComboBox;
                    fields[i].Value = combo == null ? inputs[i].Text.Trim() : fields[i].Choices[combo.SelectedIndex];
                }
                return true;
            }
        }

        public void Display(string title, string body) { ShowDetails(title, body, false); }
        public bool Confirm(string title, string body) { return ShowDetails(title, body, true); }

        private bool ShowDetails(string title, string body, bool confirm)
        {
            using (var box = Dialog(title, 930, body.Length > 320 ? 580 : 215))
            {
                var text = new TextBox
                {
                    Text = body.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
                    Multiline = true, ReadOnly = true, Font = new Font("Consolas", 10),
                    BackColor = Paper, ForeColor = Ink, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both,
                    WordWrap = body.Length <= 320, BorderStyle = BorderStyle.FixedSingle
                };
                box.Controls.Add(text);
                var bar = DialogButtons(box, confirm ? T("Подтвердить", "Confirm") : T("Закрыть", "Close"),
                    confirm ? T("Отмена", "Cancel") : null);
                if (confirm) box.AcceptButton = box.CancelButton;
                if (body.Length > 320)
                {
                    var search = new TextBox { Width = 205, Margin = new Padding(6, 8, 6, 0),
                        AccessibleName = T("Поиск", "Search") };
                    var next = MakeButton(T("Найти далее", "Find next"));
                    next.Click += (s, e) =>
                    {
                        if (search.Text == "") return;
                        int index = text.Text.IndexOf(search.Text, text.SelectionStart + text.SelectionLength,
                            StringComparison.OrdinalIgnoreCase);
                        if (index < 0) index = text.Text.IndexOf(search.Text, StringComparison.OrdinalIgnoreCase);
                        if (index >= 0)
                        {
                            text.Select(index, search.TextLength);
                            text.Focus();
                            text.ScrollToCaret();
                        }
                        else System.Media.SystemSounds.Beep.Play();
                    };
                    bar.Controls.Add(next); bar.Controls.Add(search);
                }
                box.Shown += (s, e) => { text.Select(0, 0); text.ScrollToCaret(); };
                return box.ShowDialog(this) == DialogResult.OK;
            }
        }
    }
}
