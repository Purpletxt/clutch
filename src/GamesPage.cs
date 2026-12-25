using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;

namespace Clutch
{
    class GamesPage : Page
    {
        readonly Lbl hint = new Lbl("Pick a game to see its clips.", 10, 0, C.Sub);
        string count = "";
        readonly Btn manage = new Btn("Auto-start settings", Glyph.Settings, BtnStyle.Standard);
        readonly GameGrid grid;

        public GamesPage(MainForm m) : base(m)
        {
            manage.Click += delegate { Main.Go(Main.SettingsP); Main.SettingsP.ScrollTo("settings-games"); };
            grid = new GameGrid(m);
            foreach (Control c in new Control[] { hint, manage, grid }) Controls.Add(c);
        }

        public override void Relayout()
        {
            int pad = S(20), w = ClientSize.Width, y = S(6), h = S(36);
            manage.Height = h; manage.Width = manage.PreferredWidth() + S(6); manage.Location = new Point(w - pad - manage.Width, y);
            hint.SetBounds(pad, y, Math.Max(0, manage.Left - pad - S(10)), h);
            y += h + S(16);
            grid.SetBounds(pad - S(4), y, w - pad * 2 + S(16), ClientSize.Height - y);
        }

        public new void Refresh()
        {
            grid.Build();
            int n = grid.Count;
            count = n == 1 ? "1 game" : n + " games";
            Main.Bar.Invalidate(); grid.Invalidate();
        }

        public override string Heading { get { return "Games"; } }
        public override string Detail { get { return count; } }
        public override void Entered() { Refresh(); Relayout(); }
        public override void Leaving() { grid.FreeBanners(); }
    }

    class GameGrid : Ctl
    {
        class Game { public string Name, Exe; public int Clips; public double Seconds; public DateTime Last; public bool AutoStart; }
        readonly MainForm main;
        readonly List<Game> games = new List<Game>();
        readonly Dictionary<string, Bitmap> banners = new Dictionary<string, Bitmap>();
        Size bannerSize;
        int scroll, hot = -1, cols = 1, tileW, tileH, bannerH, gap;
        static readonly Queue<string> fetchQueue = new Queue<string>(); static Thread fetcher;

        public GameGrid(MainForm m) { main = m; }
        public int Count { get { return games.Count; } }

        public void Build()
        {
            games.Clear();
            Dictionary<string, Game> by = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase);
            foreach (Clip c in Library.Clips)
            {
                if (c.Game.Length == 0) continue;
                Game g; if (!by.TryGetValue(c.Game, out g)) { g = new Game(); g.Name = c.Game; by[c.Game] = g; games.Add(g); }
                g.Clips++; g.Seconds += Math.Max(0, c.Duration); if (c.Created > g.Last) g.Last = c.Created;
            }
            foreach (GameEntry e in Settings.Cur.Games)
            {
                string n = Games.Clean(e.Name.Length > 0 ? e.Name : System.IO.Path.GetFileNameWithoutExtension(e.Exe));
                Game g; if (!by.TryGetValue(n, out g)) { g = new Game(); g.Name = n; by[n] = g; games.Add(g); }
                g.AutoStart = true;
            }
            foreach (Game g in games) g.Exe = GameIcons.ExeFor(g.Name);
            games.Sort(delegate (Game a, Game b) { int c = b.Last.CompareTo(a.Last); return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            hot = -1; Clamp();
            foreach (Game g in games) { bool tried; if (g.Exe != null && GameArt.BannerFile(g.Exe, out tried) == null && !tried) Fetch(g.Exe); }
        }

        void Fetch(string exe)
        {
            if (Program.DevRun && !Program.Demo) return;
            lock (fetchQueue)
            {
                if (fetchQueue.Contains(exe)) return;
                fetchQueue.Enqueue(exe);
                if (fetcher != null && fetcher.IsAlive) return;
                fetcher = new Thread(delegate ()
                {
                    while (true)
                    {
                        string next; lock (fetchQueue) { if (fetchQueue.Count == 0) { fetcher = null; return; } next = fetchQueue.Peek(); }
                        GameArt.FetchBanner(next);
                        lock (fetchQueue) fetchQueue.Dequeue();
                        try { BeginInvoke((MethodInvoker)delegate { FreeBanners(); Invalidate(); }); } catch { }
                    }
                });
                fetcher.IsBackground = true; fetcher.Priority = ThreadPriority.BelowNormal; fetcher.Start();
            }
        }

        public void FreeBanners() { foreach (Bitmap b in banners.Values) if (b != null) b.Dispose(); banners.Clear(); }

        Bitmap Banner(Game g, Size s)
        {
            if (s != bannerSize) { FreeBanners(); bannerSize = s; }
            Bitmap b;
            if (banners.TryGetValue(g.Name, out b)) return b;
            bool tried; string f = g.Exe == null ? null : GameArt.BannerFile(g.Exe, out tried);
            Bitmap src = f != null ? Library.LoadImage(f) : null;
            if (src != null)
            {
                b = new Bitmap(s.Width, s.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (Graphics gr = Graphics.FromImage(b))
                {
                    gr.InterpolationMode = InterpolationMode.HighQualityBicubic; gr.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    float sc = Math.Max(s.Width / (float)src.Width, s.Height / (float)src.Height);
                    gr.DrawImage(src, (s.Width - src.Width * sc) / 2, (s.Height - src.Height * sc) / 2, src.Width * sc, src.Height * sc);
                }
                src.Dispose();
            }
            banners[g.Name] = b;
            return b;
        }

        void Measure()
        {
            gap = S(16);
            int avail = Width - S(20);
            cols = Math.Max(1, (avail + gap) / (S(300) + gap));
            tileW = (avail - gap * (cols - 1)) / cols; bannerH = tileW * 9 / 16; tileH = bannerH + S(68);
        }
        int ContentH { get { Measure(); return (games.Count + cols - 1) / cols * (tileH + gap) + S(20); } }
        void Clamp() { scroll = Math.Max(0, Math.Min(scroll, ContentH - Height)); }
        Rectangle TileRect(int i) { return new Rectangle(S(4) + i % cols * (tileW + gap), S(2) + i / cols * (tileH + gap) - scroll, tileW, tileH); }
        int HitTest(Point p) { Measure(); for (int i = 0; i < games.Count; i++) if (TileRect(i).Contains(p)) return i; return -1; }

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); scroll -= e.Delta * S(100) / 120; Clamp(); hot = HitTest(PointToClient(Cursor.Position)); Invalidate(); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = HitTest(e.Location); if (h != hot) { hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = -1; Invalidate(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Clamp(); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = HitTest(e.Location);
            if (i < 0 || e.Button != MouseButtons.Left) return;
            main.Clips.ShowGame(games[i].Name); main.Go(main.Clips);
        }

        static string Footage(double s)
        {
            int t = (int)Math.Round(s);
            return t < 60 ? t + " s" : t < 3600 ? (t / 60) + " min" : (t / 3600) + " h " + (t % 3600 / 60) + " min";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = Begin(e); Measure();
            if (games.Count == 0) { Empty(g); return; }
            for (int i = 0; i < games.Count; i++)
            {
                Rectangle r = TileRect(i);
                if (r.Bottom < 0) continue; if (r.Top > Height) break;
                DrawTile(g, games[i], r, i == hot);
            }
        }

        void DrawTile(Graphics g, Game gm, Rectangle r, bool h)
        {
            Rectangle pic = new Rectangle(r.X, r.Y, r.Width, bannerH);
            RectangleF rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            Ui.FillRound(g, rf, Ui.R, h ? C.CardHi : C.Card);
            Bitmap b = Banner(gm, pic.Size), gi = GameIcons.Get(gm.Name);
            using (GraphicsPath p = Ui.RoundTop(pic, Ui.R))
            {
                if (b != null) using (TextureBrush tb = new TextureBrush(b, WrapMode.Clamp)) { tb.TranslateTransform(pic.X, pic.Y); g.FillPath(tb, p); }
                else
                {
                    using (SolidBrush sb = new SolidBrush(h ? C.Control : C.CardHi)) g.FillPath(sb, p);
                    int s = S(56); ClipGrid.GameBadge(g, gm.Name, new Rectangle(pic.X + (pic.Width - s) / 2, pic.Y + (pic.Height - s) / 2, s, s));
                }
            }
            if (gm.AutoStart)
            {
                string badge = "Auto-start"; Font bf = Ui.F(8.5f, 5); int bw = Ui.Measure(badge, bf).Width + S(14);
                Rectangle pill = new Rectangle(pic.Right - S(8) - bw, pic.Y + S(8), bw, S(24));
                Ui.FillRound(g, pill, Ui.Rs, Color.FromArgb(215, 0, 0, 0));
                Ui.TextCenter(g, badge, bf, pill, Color.White);
            }
            Ui.StrokeRound(g, rf, Ui.R, h ? C.ControlHi : C.CardHi, 1);
            Rectangle ic = new Rectangle(r.X + S(14), pic.Bottom + (r.Height - pic.Height - S(36)) / 2, S(36), S(36));
            int tx = r.X + S(14);
            if (gi != null) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(gi, ic); tx = ic.Right + S(12); }
            int tw = r.Right - tx - S(12);
            Ui.TextLeft(g, gm.Name, Ui.F(11, 4), new Rectangle(tx, ic.Y - S(4), tw, S(24)), C.Text);
            string sub = gm.Clips == 0 ? (gm.AutoStart ? "Recording starts when it opens" : "No clips yet")
                : (gm.Clips == 1 ? "1 clip" : gm.Clips + " clips") + "  \u00B7  " + Footage(gm.Seconds) + "  \u00B7  " + Library.NiceDate(gm.Last);
            Ui.TextLeft(g, sub, Ui.F(9, 0), new Rectangle(tx, ic.Y + S(20), tw, S(20)), C.Sub);
        }

        void Empty(Graphics g)
        {
            int w = S(460), x = (Width - w) / 2, y = Math.Max(S(30), Height / 2 - S(150));
            Rectangle ic = new Rectangle((Width - S(64)) / 2, y + S(10), S(64), S(64));
            RailIcons.Draw(g, "games", ic, C.Text, BackColor);
            Ui.TextCenter(g, "No games yet", Ui.F(15, 4), new Rectangle(x, ic.Bottom + S(18), w, S(32)), C.Text);
            TextRenderer.DrawText(g, "Clips you save are grouped by game here. Add your games under Auto-start settings to record only while they run.",
                Ui.F(10, 0), new Rectangle(x, ic.Bottom + S(56), w, S(60)), C.Sub, TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
        }
    }
}
