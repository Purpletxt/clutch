using System;
using System.Drawing;
using System.Windows.Forms;

namespace Clutch
{
    class TopBar : Ctl
    {
        public const int Tall = 60;
        readonly MainForm main;
        public readonly Field Search = new Field();
        int capHot = -1; bool maxHot, backHot;

        public TopBar(MainForm m)
        {
            main = m; BackColor = C.Bg;
            Search.Box.TabStop = false; Search.Box.BackColor = C.Card; Search.Icon = Glyph.Search; Search.Placeholder = "Search clips, games or settings"; Search.Keys = new[] { "Ctrl", "K" };
            Search.Box.TextChanged += delegate { main.SearchChanged(Search.Box.Text); };
            Search.Box.LostFocus += delegate { if (main.Suggest != null) main.Suggest.Visible = false; };
            Search.Box.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Search.Box.Text = ""; main.Focus(); }
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; main.Focus(); }
            };
            Controls.Add(Search);
        }

        int CapW { get { return S(46); } }
        int CapH { get { return S(34); } }
        public Rectangle MinRect { get { return new Rectangle(Width - CapW * 3, 0, CapW, CapH); } }
        public Rectangle MaxRect { get { return new Rectangle(Width - CapW * 2, 0, CapW, CapH); } }
        public Rectangle CloseRect { get { return new Rectangle(Width - CapW, 0, CapW, CapH); } }
        public void SetMaxHot(bool on) { if (on != maxHot) { maxHot = on; Invalidate(MaxRect); } }

        bool HasBack { get { return main.Current != null && main.Current.CanGoBack; } }
        string Heading { get { return main.Current != null ? main.Current.Heading : ""; } }
        string Detail { get { return main.Current != null ? main.Current.Detail : ""; } }
        Rectangle BackRect { get { return HasBack ? new Rectangle(S(14), (Height - S(34)) / 2, S(34), S(34)) : Rectangle.Empty; } }
        int TitleX { get { return HasBack ? S(56) : S(20); } }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84)
            {
                long lp = m.LParam.ToInt64();
                Point p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                bool over = MinRect.Contains(p) || CloseRect.Contains(p) || BackRect.Contains(p);
                bool edge = main.WindowState != FormWindowState.Maximized && p.Y < S(6);
                m.Result = over && !edge ? (IntPtr)1 : (IntPtr)(-1);
                return;
            }
            base.WndProc(ref m);
        }

        public string Query { get { return Search.Box.Text.Trim(); } }
        public void ClearSearch() { if (Search.Box.Text.Length > 0) Search.Box.Text = ""; }
        public void FocusSearch() { Search.Box.Focus(); Search.Box.SelectAll(); }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Search == null) return;
            int right = Width - CapW * 3 - S(16), h = S(36), sw = Math.Max(S(200), Math.Min(S(420), Width * 2 / 5));
            int sx = Math.Min((Width - sw) / 2, right - sw);
            Search.SetBounds(sx, (Height - h) / 2, sw, h);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool b = BackRect.Contains(e.Location);
            int c = MinRect.Contains(e.Location) ? 0 : CloseRect.Contains(e.Location) ? 2 : -1;
            if (maxHot) SetMaxHot(false);
            if (c != capHot || b != backHot) { capHot = c; backHot = b; Cursor = b ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); capHot = -1; backHot = false; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (MinRect.Contains(e.Location)) main.WindowState = FormWindowState.Minimized;
            else if (CloseRect.Contains(e.Location)) main.Close();
            else if (BackRect.Contains(e.Location)) main.Current.GoBack();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = Begin(e);
            for (int i = 0; i < 3; i++)
            {
                Rectangle r = i == 0 ? MinRect : i == 1 ? MaxRect : CloseRect;
                bool on = i == 1 ? maxHot : capHot == i;
                if (on) using (SolidBrush b = new SolidBrush(i == 2 ? Color.FromArgb(232, 17, 35) : C.Control)) g.FillRectangle(b, r);
                string glyph = i == 0 ? "\uE921" : i == 1 ? (main.WindowState == FormWindowState.Maximized ? "\uE923" : "\uE922") : "\uE8BB";
                Ui.DrawIcon(g, glyph, 7.5f, r, on ? C.Text : C.Sub);
            }
            if (HasBack)
            {
                if (backHot) Ui.FillRound(g, BackRect, Ui.R, C.Control);
                Ui.DrawIcon(g, Glyph.Back, 11, BackRect, backHot ? C.Text : C.Sub);
            }
            Font f = Ui.F(15, 4); int x = TitleX, limit = Search.Left - S(20);
            int tw = Math.Min(Ui.Measure(Heading, f).Width + S(2), Math.Max(0, limit - x));
            Ui.TextLeft(g, Heading, f, new Rectangle(x, 0, tw, Height - S(2)), C.Text);
            int dx = x + tw + S(10);
            if (Detail.Length > 0 && limit - dx > S(30)) Ui.TextLeft(g, Detail, Ui.F(9.5f, 1), new Rectangle(dx, S(2), limit - dx, Height - S(2)), C.Faint);
        }
    }
}
