using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace NetInfoCheckerX
{
    public partial class TerminalCommandsForm : Form
    {
        internal List<string[]> Result { get; private set; }

        private readonly Dictionary<string, string> scopeKeys = new Dictionary<string, string>();
        private float layoutScale = 1f;

        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            if ((specified & BoundsSpecified.Width) != 0) layoutScale *= factor.Width;
            base.ScaleControl(factor, specified);
        }

        private int Px(int value) => (int)Math.Round(value * layoutScale);

        private const int ProfileWidth = 180;
        private readonly bool allProfiles;
        private string defaultScope = "本机";
        private DataGridViewRow dragged;
        private Rectangle dragThreshold;

        public TerminalCommandsForm()
        {
            InitializeComponent();
            TerminalTheme.Apply(this);
        }

        private void EditorHandleCreated(object sender, EventArgs e) => WindowCaptionTheme.Apply(this);
        private void EditorActivated(object sender, EventArgs e) => TerminalTheme.Apply(this);
        private void SetDefaultScope(object sender, DataGridViewRowEventArgs e) =>
            e.Row.Cells[scopeColumn.Index].Value = defaultScope;

        private void BeginRowDrag(object sender, MouseEventArgs e)
        {
            dragged = null;
            var hit = grid.HitTest(e.X, e.Y);
            if (e.Button != MouseButtons.Left || hit.Type != DataGridViewHitTestType.RowHeader ||
                grid.Rows[hit.RowIndex].IsNewRow || !grid.EndEdit()) return;
            dragged = grid.Rows[hit.RowIndex];
            Size size = SystemInformation.DragSize;
            dragThreshold = new Rectangle(e.X - size.Width / 2, e.Y - size.Height / 2, size.Width, size.Height);
        }

        private void DragRow(object sender, MouseEventArgs e)
        {
            if (dragged == null || e.Button != MouseButtons.Left || dragThreshold.Contains(e.Location)) return;
            try { grid.DoDragDrop(dragged, DragDropEffects.Move); }
            finally { dragged = null; }
        }

        private int DropIndex(DragEventArgs e)
        {
            Point point = grid.PointToClient(new Point(e.X, e.Y));
            int index = grid.HitTest(point.X, point.Y).RowIndex;
            return index < 0 && point.Y < grid.ColumnHeadersHeight ? -1 :
                index < 0 ? grid.NewRowIndex - 1 : Math.Min(index, grid.NewRowIndex - 1);
        }

        private void PreviewDrop(object sender, DragEventArgs e)
        {
            if (dragged == null || !ReferenceEquals(e.Data.GetData(typeof(DataGridViewRow)), dragged)) return;
            int index = DropIndex(e);
            if (index < 0) { e.Effect = DragDropEffects.None; return; }
            e.Effect = DragDropEffects.Move;
            if (index == grid.FirstDisplayedScrollingRowIndex && index > 0)
                grid.FirstDisplayedScrollingRowIndex--;
            else if (index >= grid.FirstDisplayedScrollingRowIndex + grid.DisplayedRowCount(false) - 1 &&
                     grid.Rows.Count > grid.DisplayedRowCount(true) && index < grid.NewRowIndex - 1)
                grid.FirstDisplayedScrollingRowIndex++;
            grid.ClearSelection();
            grid.Rows[index].Selected = true;
        }

        private void MoveRow(object sender, DragEventArgs e)
        {
            int index = DropIndex(e);
            if (dragged == null || index < 0 || index == dragged.Index) return;
            grid.Rows.Remove(dragged);
            grid.Rows.Insert(index, dragged);
            grid.CurrentCell = dragged.Cells[0];
            dragged.Selected = true;
        }

        internal TerminalCommandsForm(IEnumerable<string[]> commands, string profile, string sessionTitle) : this()
        {
            scopeKeys.Add("本机", profile);
            Text = "快捷指令 " + sessionTitle + TerminalTheme.TitleSuffix;
            foreach (var row in commands) grid.Rows.Add(row[0], row[1], row.Length == 2 ? "全局" : "本机");
        }

        // The login page edits every profile, including commands from unsaved sessions.
        internal TerminalCommandsForm(IEnumerable<string[]> commands, Dictionary<string, string> profiles, string selected) : this()
        {
            Text = "全部快捷指令" + TerminalTheme.TitleSuffix;
            allProfiles = true;
            Width += Px(ProfileWidth);
            scopeColumn.Items.Clear();
            scopeColumn.Items.Add("全局");
            defaultScope = "全局";
            var labels = new Dictionary<string, string>();
            foreach (var pair in profiles)
            {
                string label = "本机 " + pair.Value;
                labels.Add(pair.Key, label);
                scopeKeys.Add(label, pair.Key);
                scopeColumn.Items.Add(label);
                if (pair.Key == selected) defaultScope = label;
            }
            foreach (var row in commands)
            {
                string label = "全局";
                if (row.Length == 3 && !labels.TryGetValue(row[2], out label))
                {
                    label = "本机 " + row[2];
                    labels.Add(row[2], label);
                    scopeKeys.Add(label, row[2]);
                    scopeColumn.Items.Add(label);
                }
                grid.Rows.Add(row[0], row[1], label);
            }
        }

        private void Remove_Click(object sender, EventArgs e)
        {
            if (grid.CurrentRow != null && !grid.CurrentRow.IsNewRow)
                grid.Rows.Remove(grid.CurrentRow);
        }

        private void Save_Click(object sender, EventArgs e)
        {
            if (!grid.EndEdit()) return;
            var result = new List<string[]>();
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow) continue;
                string title = Convert.ToString(row.Cells[0].Value).Trim();
                string line = Convert.ToString(row.Cells[1].Value);
                if (title == "" && line == "") continue;
                if (title == "" || string.IsNullOrWhiteSpace(line) || line.Contains("\r") || line.Contains("\n"))
                {
                    MessageBox.Show(this, "第 " + (row.Index + 1) + " 行请填写名称和单行指令。");
                    return;
                }
                var scope = row.Cells[scopeColumn.Index].Value as string ?? defaultScope;
                result.Add(scope == "全局" ? new[] { title, line } : new[] { title, line, scopeKeys[scope] });
            }
            Result = result;
            DialogResult = DialogResult.OK;
        }

        private void TerminalCommandsForm_Load(object sender, EventArgs e)
        {
            TerminalTheme.FitWorkingArea(this);
            SizeGrid();
            MinimumSize = Size;
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            BeginInvoke(new Action(SizeGrid));
        }

        private void SizeGrid()
        {
            if (IsDisposed) return;
            int rowHeight = Math.Max(Px(23), grid.Font.Height + Px(6));
            grid.SuspendLayout();
            try
            {
                grid.RowHeadersWidth = Px(30);
                grid.ColumnHeadersHeight = Math.Max(Px(25), grid.ColumnHeadersDefaultCellStyle.Font.Height + Px(6));
                scopeColumn.Width = allProfiles ? Math.Min(Px(94 + ProfileWidth), grid.ClientSize.Width * 2 / 5) : Px(94);
                grid.RowTemplate.Height = rowHeight;
                foreach (DataGridViewRow row in grid.Rows) row.Height = rowHeight;
                hint.Height = Math.Max(Px(38), hint.GetPreferredSize(new Size(hint.Width, 0)).Height);
            }
            finally { grid.ResumeLayout(); }
        }
    }
}
