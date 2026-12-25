using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Clutch
{
    class NavRail : Ctl
    {
        class Item { public string Icon, Label; public Rectangle R; public Action Click; public Func<bool> Active; }
        readonly MainForm main;
        readonly List<Item> items = new List<Item>();
        readonly ToolTip tip = new ToolTip { InitialDelay = 300 };
        int hot = -1;

        public NavRail(MainForm m)
        {
            main = m; BackColor = C.Chrome;
            Add("clips", "Clips", delegate { main.Clips.ShowFavourites(false); main.Go(main.Clips); },
                delegate { return (main.Current == main.Clips && !main.Clips.FavouritesOnly) || main.Current == main.Viewer || main.Current == main.Trim; });
            Add("star", "Favourites", delegate { main.Clips.ShowFavourites(true); main.Go(main.Clips); },
                delegate { return main.Current == main.Clips && main.Clips.FavouritesOnly; });
            Add("games", "Games", delegate { main.Go(main.GamesP); }, delegate { return main.Current == main.GamesP; });
            Add("settings", "Settings", delegate { main.Go(main.SettingsP); }, delegate { return main.Current == main.SettingsP; });
        }

        void Add(string icon, string label, Action click, Func<bool> active)
        {
            Item i = new Item(); i.Icon = icon; i.Label = label; i.Click = click; i.Active = active; items.Add(i);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84)
            {
                long lp = m.LParam.ToInt64();
                Point p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                if (p.Y < S(TopBar.Tall)) { m.Result = (IntPtr)(-1); return; }
            }
            base.WndProc(ref m);
        }

        void Place()
        {
            int s = S(42), x = (Width - s) / 2, y = S(TopBar.Tall + 6);
            for (int i = 0; i < items.Count; i++)
            {
                if (i == items.Count - 1) items[i].R = new Rectangle(x, Height - S(12) - s, s, s);
                else { items[i].R = new Rectangle(x, y, s, s); y += s + S(8); }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); Place();
            int h = items.FindIndex(delegate (Item i) { return i.R.Contains(e.Location); });
            if (h == hot) return;
            hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; tip.SetToolTip(this, h >= 0 ? items[h].Label : null); Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = -1; Invalidate(); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            Place();
            foreach (Item i in items) if (i.R.Contains(e.Location)) { i.Click(); Invalidate(); return; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = Begin(e); Place();
            int ls = S(30);
            Ui.DrawLogo(g, new Rectangle((Width - ls) / 2, (S(TopBar.Tall) - ls) / 2, ls, ls));
            for (int i = 0; i < items.Count; i++)
            {
                Item it = items[i]; bool act = it.Active(), h = hot == i;
                Color back = act ? C.Control : h ? C.CardHi : C.Chrome;
                if (act || h) Ui.FillRound(g, it.R, Ui.R, back);
                float s = S(20);
                RailIcons.Draw(g, it.Icon, new RectangleF(it.R.X + (it.R.Width - s) / 2, it.R.Y + (it.R.Height - s) / 2, s, s), act ? C.Accent : h ? C.Text : C.Sub, back);
            }
            if (main.Current != main.Welcome) using (Pen p = new Pen(C.CardHi)) g.DrawLine(p, Width - 1, 0, Width - 1, Height);
        }
    }

    class StatusBar : Ctl
    {
        public const int Tall = 44;
        readonly MainForm main;
        readonly ToolTip tip = new ToolTip();
        readonly Rectangle[] spots = new Rectangle[4];
        int hot = -1; string last = "", tipText = "";

        public StatusBar(MainForm m) { main = m; BackColor = C.Chrome; }

        public void Tick()
        {
            string now = StatusText() + "|" + (int)Recorder.SecondsHeld + "|" + Settings.Cur.BufferSeconds + "|" + Settings.Cur.Fps + "|" + MainForm.HotkeyName() + "|" + main.DownloadPercent + "|" + Recorder.Struggling;
            if (now != last) { last = now; Invalidate(); }
        }

        public string StatusText()
        {
            Settings s = Settings.Cur;
            if (!FFmpeg.Ready) return main.Downloading ? "Setting up\u2026 " + main.DownloadPercent + "%" : "Setup needed";
            if (!s.Enabled) return "Replay buffer off";
            if (s.GamesOnly && Games.Running == "") return s.Games.Count == 0 ? "Pick a game to record" : "Start your game to record";
            switch (Recorder.Now)
            {
                case Recorder.State.Recording: return Games.Running != "" ? "Recording \u00B7 " + Games.Running : "Recording";
                case Recorder.State.Starting: return Recorder.Status;
                case Recorder.State.Error: return Recorder.Status;
            }
            return "Replay buffer off";
        }

        static string Secs(double s) { int t = (int)s; return t < 60 ? t + "s" : (t / 60) + ":" + (t % 60).ToString("00"); }
        static string LengthName(int s) { return s < 120 ? s + "s" : (s / 60) + " min"; }

        static string QualityText()
        {
            Size o = Recorder.OutputSize();
            int h = o.IsEmpty ? Recorder.MonitorBounds(Settings.Cur.Monitor).Height : o.Height;
            return h + "p \u00B7 " + Settings.Cur.Fps + " fps";
        }

        int At(Point p) { for (int i = 0; i < spots.Length; i++) if (spots[i].Contains(p)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = At(e.Location); if (h == hot) return;
            hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; ShowTip(); Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = -1; Invalidate(); }
        void ShowTip() { tip.SetToolTip(this, hot == 0 ? tipText : hot == 1 ? "Clip key" : hot == 2 ? "Clip length" : hot == 3 ? "Quality" : null); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = At(e.Location);
            if (e.Button != MouseButtons.Left || i < 0) return;
            if (i == 0) { main.ShowStatusMenu(this, new Point(spots[0].X, spots[0].Y - S(4))); return; }
            Settings s = Settings.Cur; ContextMenuStrip m = Menus.Make();
            if (i == 1)
            {
                Menus.Item(m, "Save a clip now", Glyph.Film, delegate { main.SaveClip(); });
                Menus.Item(m, "Change clip key\u2026", Glyph.Keyboard, delegate { main.Go(main.SettingsP); main.SettingsP.ScrollTo("settings"); });
            }
            else if (i == 2)
            {
                foreach (int len in new[] { 30, 60, 120, 180 })
                {
                    int l = len;
                    Check(m, "Save the last " + (l < 120 ? l + " seconds" : (l / 60) + " minutes"), s.BufferSeconds == l, delegate { s.BufferSeconds = l; Changed(); });
                }
            }
            else
            {
                Check(m, "60 fps", s.Fps == 60, delegate { s.Fps = 60; Changed(); });
                Check(m, "30 fps", s.Fps == 30, delegate { s.Fps = 30; Changed(); });
                m.Items.Add(new ToolStripSeparator());
                string[] q = { "Low quality", "Standard quality", "High quality" };
                for (int k = 2; k >= 0; k--) { int v = k; Check(m, q[k], s.Quality == k, delegate { s.Quality = v; Changed(); }); }
                m.Items.Add(new ToolStripSeparator());
                string[] res = { "Native resolution", "1080p (uses more CPU)", "720p (uses more CPU)" };
                for (int k = 0; k < 3; k++) { int v = k; Check(m, res[k], s.Resolution == k, delegate { s.Resolution = v; Changed(); }); }
            }
            m.Show(this, new Point(spots[i].Right, spots[i].Y - S(4)), ToolStripDropDownDirection.AboveLeft);
        }

        void Changed() { Settings.Save(); main.RestartRecorder(); main.SettingsP.Reload(); Invalidate(); }

        static void Check(ContextMenuStrip m, string text, bool on, Action a)
        {
            ToolStripMenuItem it = new ToolStripMenuItem(text); it.Checked = on; it.Click += delegate { a(); }; m.Items.Add(it);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = Begin(e);
            using (Pen p = new Pen(C.CardHi)) g.DrawLine(p, 0, 0, Width, 0);
            int h = S(30), y = (Height - h) / 2 + 1, x = Width - S(12), pad = S(10);

            Font f = Ui.F(9.5f, 1), kf = Ui.F(9, 5);
            string key = MainForm.HotkeyName();
            int keyW = Ui.Measure(key, kf).Width + S(14);
            string[] text = { QualityText(), LengthName(Settings.Cur.BufferSeconds) };
            for (int i = 0; i < 2; i++)
            {
                int w = Ui.Measure(text[i], f).Width + pad * 2;
                Rectangle r = spots[3 - i] = new Rectangle(x - w, y, w, h);
                if (hot == 3 - i) Ui.FillRound(g, r, Ui.R, C.CardHi);
                Ui.TextCenter(g, text[i], f, r, hot == 3 - i ? C.Text : C.Sub);
                x = r.X - S(2);
            }
            Rectangle kr = spots[1] = new Rectangle(x - keyW - pad * 2, y, keyW + pad * 2, h);
            if (hot == 1) Ui.FillRound(g, kr, Ui.R, C.CardHi);
            Rectangle cap = new Rectangle(kr.X + pad, kr.Y + S(4), keyW, h - S(8));
            Ui.FillRound(g, cap, Ui.Rs, C.Control); Ui.TextCenter(g, key, kf, cap, C.Text);

            bool rec = Recorder.Now == Recorder.State.Recording && Settings.Cur.Enabled && FFmpeg.Ready;
            int len = Settings.Cur.BufferSeconds;
            double held = rec ? Math.Min(len, Recorder.SecondsHeld) : 0;
            string game = Games.Running, state = StatusText();
            if (Program.Demo) { rec = true; held = Math.Min(len, 42); game = "Counter-Strike 2"; }
            bool slow = rec && Recorder.Struggling, bad = slow || (Recorder.Now == Recorder.State.Error && !rec && Settings.Cur.Enabled && FFmpeg.Ready);
            if (rec) state = slow ? "Struggling to keep up" : "Recording";
            int left = S(12), dot = S(8), tx = left + pad + dot + S(10), limit = kr.X - S(16);
            string time = rec ? Secs(held) + " / " + Secs(len) : "";
            int barW = rec ? S(96) : 0, timeW = rec ? Ui.Measure(time, f).Width : 0;
            int sw = Math.Min(Ui.Measure(state, f).Width + S(2), Math.Max(S(40), limit - tx - (rec ? barW + timeW + S(36) : pad)));
            int end = tx + sw + (rec ? S(12) + barW + S(10) + timeW : 0) + pad;
            Rectangle box = spots[0] = new Rectangle(left, y, end - left, h);
            if (hot == 0) Ui.FillRound(g, box, Ui.R, C.CardHi);
            using (SolidBrush b = new SolidBrush(rec || bad ? C.Live : C.Faint)) g.FillEllipse(b, left + pad, y + (h - dot) / 2f, dot, dot);
            Ui.TextLeft(g, state, f, new Rectangle(tx, y, sw, h), bad ? C.Danger : rec ? C.Text : C.Sub);
            if (rec)
            {
                RectangleF bar = new RectangleF(tx + sw + S(12), y + (h - S(4)) / 2f, barW, S(4));
                Ui.FillRound(g, bar, S(2), C.Control);
                float frac = len > 0 ? (float)(held / len) : 0;
                if (frac > 0) Ui.FillRound(g, new RectangleF(bar.X, bar.Y, Math.Max(S(4), bar.Width * frac), bar.Height), S(2), C.Accent);
                Ui.TextLeft(g, time, f, new Rectangle((int)bar.Right + S(10), y, timeW + S(2), h), C.Sub);
                int gx = end + S(8);
                if (game.Length > 0 && limit - gx > S(80))
                {
                    ClipGrid.GameBadge(g, game, new Rectangle(gx, y + (h - S(16)) / 2, S(16), S(16)));
                    Ui.TextLeft(g, game, f, new Rectangle(gx + S(24), y, limit - gx - S(24), h), C.Sub);
                }
            }
            string t = (slow ? Recorder.HealthNote + "\n\n" : "") + StatusText() + (rec ? "\nHolding " + Secs(held) + " of " + Secs(len) + ". Press " + key + " to save it." : "") + "\nClick for options.";
            if (t != tipText) { tipText = t; if (hot == 0) ShowTip(); }
        }
    }
}
