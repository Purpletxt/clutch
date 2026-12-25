using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace Clutch
{
    class ClipsPage : Page
    {
        readonly Btn save = new Btn("Save clip", Glyph.Film, BtnStyle.Accent), import = new Btn("", Glyph.Download, BtnStyle.Standard);
        readonly Lbl picked = new Lbl("", 11, 4, C.Text);
        string count = "";
        readonly Drop game = new Drop(), sort = new Drop();
        bool favOnly;
        readonly SetupBanner banner;
        readonly ClipGrid grid;
        readonly GameChips chips = new GameChips();
        readonly Btn selDiscord = new Btn("Discord", Glyph.Discord, BtnStyle.Standard), selGame = new Btn("Game", Glyph.Game, BtnStyle.Standard), selMove = new Btn("Move", Glyph.Folder, BtnStyle.Standard);
        readonly Btn selFav = new Btn("Favourite", Glyph.Star, BtnStyle.Standard), selCopy = new Btn("Copy", Glyph.Copy, BtnStyle.Standard),
                     selDelete = new Btn("Delete", Glyph.Delete, BtnStyle.Danger), selClear = new Btn("Cancel", Glyph.Close, BtnStyle.Subtle);
        List<string> gameNames = new List<string>();
        static readonly string[] Sorts = { "Newest first", "Oldest first", "Longest first", "Biggest first", "Name A\u2013Z" };

        public ClipsPage(MainForm m) : base(m)
        {
            save.Click += delegate { Main.SaveClip(); };
            import.Tip = "Import videos";
            import.Click += delegate { ImportMenu(import, new Point(0, import.Height + S(4))); };
            chips.Picked += delegate (string n) { game.Index = n == null ? 0 : gameNames.IndexOf(n) + 1; Refresh(); };
            chips.AddGame += delegate { Main.Go(Main.SettingsP); Main.SettingsP.ScrollTo("games"); };
            game.Changed += delegate { Refresh(); };
            sort.Items.AddRange(Sorts); sort.Index = 0; sort.Changed += delegate { Refresh(); };
            sort.IconAt = delegate (int i) { return "\uE8CB"; };
            banner = new SetupBanner(m);
            grid = new ClipGrid(m);
            grid.SelectionChanged += delegate { Relayout(); };
            selFav.Click += delegate { List<Clip> l = Sel(); bool all = l.TrueForAll(delegate (Clip c) { return c.Favorite; }); foreach (Clip c in l) c.Favorite = !all; Library.Save(); grid.ClearSelection(); Refresh(); };
            selCopy.Click += delegate { Main.CopyClips(Sel()); };
            selDiscord.Click += delegate { DiscordShare.Menu(Main, Sel(), selDiscord, new Point(0, selDiscord.Height + S(4))); };
            selGame.Click += delegate { BulkGame(); };
            selMove.Click += delegate { BulkMove(); };
            selDelete.Click += delegate { List<Clip> l = Sel(); grid.ClearSelection(); Main.DeleteClips(l); };
            selClear.Click += delegate { grid.ClearSelection(); };
            foreach (Control c in new Control[] { save, import, sort, game, picked, selFav, selCopy, selDiscord, selGame, selMove, selDelete, selClear, chips, banner, grid }) Controls.Add(c);
        }

        public bool FavouritesOnly { get { return favOnly; } }
        List<Clip> Sel() { return new List<Clip>(grid.Selected); }
        public void SelectAll() { grid.SelectAll(); }
#if DEV
        public void DemoHover(int i, int part) { grid.DemoHover(i, part); }
#endif
        public bool ClearSelection() { bool had = grid.Selected.Count > 0; grid.ClearSelection(); return had; }
        public void DeleteSelected() { if (grid.Selected.Count == 0) return; List<Clip> l = Sel(); grid.ClearSelection(); Main.DeleteClips(l); }

        public Clip Neighbor(Clip c, int dir)
        {
            List<Clip> l = grid.Items.Contains(c) ? grid.Items : Library.Clips;
            int i = l.IndexOf(c) + dir;
            return i >= 0 && i < l.Count ? l[i] : null;
        }

        public void ShowGame(string name)
        {
            favOnly = false; Main.Bar.ClearSearch();
            Refresh();
            int i = gameNames.IndexOf(name); game.Index = i >= 0 ? i + 1 : 0;
            Refresh();
        }
        public void ShowFavourites(bool on) { favOnly = on; Refresh(); }
        public void LayoutChanged() { Refresh(); }
        public override string Heading { get { return favOnly ? "Favourites" : "Clips"; } }
        public override string Detail { get { return count; } }

        public override void Relayout()
        {
            int pad = S(20), w = ClientSize.Width, y = S(6), h = S(36), right = w - pad;
            bool selecting = grid.Selected.Count > 0, byChip = Settings.Cur.GameChips;
            Btn[] bulk = { selClear, selDelete, selMove, selGame, selDiscord, selCopy, selFav };
            foreach (Btn b in bulk) b.Visible = selecting;
            picked.Visible = selecting;
            save.Visible = import.Visible = sort.Visible = !selecting;
            chips.Visible = !selecting && byChip; game.Visible = !selecting && !byChip;
            if (selecting)
            {
                foreach (Btn b in bulk) { b.Height = h; b.Width = b.PreferredWidth(); b.Location = new Point(right - b.Width, y); right = b.Left - S(8); }
                picked.Text = grid.Selected.Count + " selected";
                picked.SetBounds(pad, y, Math.Max(0, right - pad), h); picked.Visible = right - pad > Ui.Measure(picked.Text, Ui.F(11, 4)).Width;
            }
            else
            {
                save.Height = h; save.Width = save.PreferredWidth() + S(4); save.Location = new Point(right - save.Width, y); right = save.Left - S(8);
                import.SetBounds(right - h, y, h, h); right = import.Left - S(8);
                sort.SetBounds(right - S(160), y, S(160), h); right = sort.Left - S(16);
                if (byChip) chips.SetBounds(pad, y, Math.Max(0, right - pad), h); else game.SetBounds(pad, y, S(190), h);
            }
            y += h + S(16);
            bool setup = !FFmpeg.Ready; banner.Visible = setup;
            if (setup) { banner.SetBounds(pad, y, w - pad * 2, S(118)); y += S(118) + S(16); }
            grid.SetBounds(pad - S(4), y, w - pad * 2 + S(16), ClientSize.Height - y);
        }

        public new void Refresh()
        {
            List<string> names = new List<string>();
            foreach (Clip c in Library.Clips) if (c.Game.Length > 0 && !names.Contains(c.Game)) names.Add(c.Game);
            names.Sort(StringComparer.OrdinalIgnoreCase);
            string chosen = game.Index > 0 && game.Index <= gameNames.Count ? gameNames[game.Index - 1] : null;
            gameNames = names;
            game.Items.Clear(); game.Items.Add("All games"); game.Items.AddRange(names);
            game.Index = chosen != null && names.Contains(chosen) ? names.IndexOf(chosen) + 1 : 0;
            Dictionary<string, int> per = new Dictionary<string, int>();
            foreach (Clip c in Library.Clips) if (c.Game.Length > 0) { int k; per.TryGetValue(c.Game, out k); per[c.Game] = k + 1; }
            List<string> byCount = new List<string>(names);
            byCount.Sort(delegate (string a, string b) { int d = per[b].CompareTo(per[a]); return d != 0 ? d : string.Compare(a, b, StringComparison.OrdinalIgnoreCase); });
            List<int> counts = new List<int>(); foreach (string gn in byCount) counts.Add(per[gn]);
            chips.Set(byCount, counts, Library.Clips.Count, game.Index > 0 ? names[game.Index - 1] : null);

            string q = Main.Bar.Query;
            List<Clip> list = new List<Clip>();
            foreach (Clip c in Library.Clips)
            {
                if (favOnly && !c.Favorite) continue;
                if (game.Index > 0 && c.Game != gameNames[game.Index - 1]) continue;
                if (q.Length > 0 && c.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && c.Game.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                list.Add(c);
            }
            switch (sort.Index)
            {
                case 1: list.Sort(delegate (Clip a, Clip b) { return a.Created.CompareTo(b.Created); }); break;
                case 2: list.Sort(delegate (Clip a, Clip b) { return b.Duration.CompareTo(a.Duration); }); break;
                case 3: list.Sort(delegate (Clip a, Clip b) { return b.Size.CompareTo(a.Size); }); break;
                case 4: list.Sort(delegate (Clip a, Clip b) { return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase); }); break;
            }
            grid.Set(list, q.Length > 0 || favOnly || game.Index > 0, favOnly, sort.Index <= 1);
            int n = list.Count;
            count = n == 1 ? "1 clip" : n + " clips";
            Relayout();
            banner.Invalidate(true); banner.Sync();
            game.Invalidate(); Main.Bar.Invalidate();
        }

        public override void Entered() { Refresh(); }
        public void FreeMemory() { grid.FreeCache(null); }

        void BulkGame()
        {
            List<Clip> l = Sel(); if (l.Count == 0) return;
            string g = RenameDialog.AskGame(Main, l[0].Game, Library.KnownGames());
            if (g == null) return;
            foreach (Clip c in l) c.Game = Games.Clean(g);
            Library.Save(); grid.ClearSelection(); Refresh(); Main.GamesP.Refresh();
            Main.Toast.Show(Glyph.Game, (l.Count == 1 ? "1 clip" : l.Count + " clips") + (g.Trim().Length > 0 ? " now belong to " + Games.Clean(g) + "." : " no longer have a game."), null, null, 4000);
        }

        void BulkMove()
        {
            List<Clip> l = Sel(); if (l.Count == 0) return;
            string dir = FolderPicker.Pick(Main, "Move clips to", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
            if (dir == null) return;
            if (string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetFullPath(Settings.Cur.Folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { Main.Toast.Show(Glyph.Info, "Those clips are already in that folder.", null, null, 4000); return; }
            if (ChoiceDialog.Ask(Main, "Move " + (l.Count == 1 ? "1 clip" : l.Count + " clips") + "?", "They'll move to " + dir + " and leave Clutch's library. Favourites and game names stay behind.", Glyph.Folder, "Move", "Cancel") != 0) return;
            grid.ClearSelection();
            if (Main.Viewer.Clip != null && l.Contains(Main.Viewer.Clip)) Main.Viewer.Video.Close();
            if (Main.Trim.Clip != null && l.Contains(Main.Trim.Clip)) Main.Trim.Video.Close();
            List<string> paths = new List<string>(); foreach (Clip c in l) paths.Add(c.Path);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                int moved = 0, failed = 0;
                foreach (string p in paths)
                {
                    try { MedalImport.Transfer(p, Library.UniquePath(Path.Combine(dir, Path.GetFileName(p))), true); moved++; }
                    catch (Exception ex) { failed++; Log.Info("Move clips", Path.GetFileName(p) + ": " + ex.Message); }
                }
                DiscordFit.Post(Main, delegate
                {
                    Library.Rescan();
                    Main.Toast.Show(failed > 0 ? Glyph.Warning : Glyph.Folder, "Moved " + (moved == 1 ? "1 clip" : moved + " clips") + " to " + dir + "." + (failed > 0 ? " " + failed + " couldn't be moved." : ""), "Show", delegate { try { System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\""); } catch { } }, 7000);
                });
            });
        }

        public void ImportMenu(Control anchor, Point at)
        {
            ContextMenuStrip m = Menus.Make();
            Menus.Item(m, "Video files\u2026", Glyph.Film, delegate { Import(); });
            Menus.Item(m, "From Medal\u2026", Glyph.Download, delegate { MedalImport.Start(Main); });
            m.Show(anchor, at);
        }

        public void Import()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = "MP4 videos (*.mp4)|*.mp4"; d.Multiselect = true; d.Title = "Import clips into Clutch";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                int n = 0;
                try
                {
                    Directory.CreateDirectory(Settings.Cur.Folder);
                    foreach (string f in d.FileNames)
                    {
                        string same = Path.Combine(Settings.Cur.Folder, Path.GetFileName(f));
                        if (string.Equals(Path.GetFullPath(f), Path.GetFullPath(same), StringComparison.OrdinalIgnoreCase)) continue;
                        File.Copy(f, Library.UniquePath(same)); n++;
                    }
                }
                catch (Exception ex) { Main.Toast.Show(Glyph.Warning, "Couldn't import: " + ex.Message, null, null, 5000); }
                Library.Rescan();
                if (n > 0) Main.Toast.Show(Glyph.Check, n == 1 ? "Imported 1 clip." : "Imported " + n + " clips.", null, null, 3000);
            }
        }
    }

    class SetupBanner : Ctl
    {
        readonly MainForm main; readonly Btn go, cancel;
        public SetupBanner(MainForm m)
        {
            main = m;
            go = new Btn("Download FFmpeg", Glyph.Download, BtnStyle.Accent);
            go.Click += delegate { main.StartDownload(); Sync(); };
            cancel = new Btn("Cancel", "", BtnStyle.Standard);
            cancel.Click += delegate { main.CancelDownload(); };
            Controls.Add(go); Controls.Add(cancel);
        }
        public void Sync() { go.Visible = !main.Downloading; cancel.Visible = main.Downloading; PerformLayout(); Invalidate(); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (go == null || cancel == null) return;
            go.Height = cancel.Height = S(36);
            go.Width = go.PreferredWidth() + S(8); cancel.Width = cancel.PreferredWidth() + S(12);
            go.Location = new Point(Width - go.Width - S(22), (Height - go.Height) / 2);
            cancel.Location = new Point(Width - cancel.Width - S(22), (Height - cancel.Height) / 2);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = Begin(e);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Ui.FillRound(g, r, Ui.R, C.Card);
            Ui.StrokeRound(g, r, Ui.R, C.Stroke, 1);
            Rectangle ic = new Rectangle(S(22), (Height - S(48)) / 2, S(48), S(48));
            Ui.DrawIcon(g, Glyph.Download, 20, ic, C.Text);
            int tx = S(88), tw = Width - tx - S(240);
            Ui.TextLeft(g, "One-time setup: download FFmpeg", Ui.F(12, 4), new Rectangle(tx, S(22), tw, S(26)), C.Text);
            string body;
            if (main.Downloading) body = "Downloading from " + FFmpeg.Source + " and checking its fingerprint\u2026  " + main.DownloadPercent + "%";
            else if (main.DownloadError.Length > 0) body = main.DownloadError;
            else body = "Clutch records with FFmpeg, the free open-source (GPLv3) video tool. It's about 90 MB from " + FFmpeg.Source + " (an official FFmpeg build source), checked against a SHA-256 fingerprint built into Clutch, and kept in your AppData folder.";
            Ui.Wrap(g, body, Ui.F(9.5f, 0), new Rectangle(tx, S(52), tw, Height - S(60)), main.DownloadError.Length > 0 && !main.Downloading ? C.Danger : C.Sub);
            if (main.Downloading)
            {
                RectangleF bar = new RectangleF(tx, Height - S(22), tw, S(5));
                Ui.FillRound(g, bar, S(2.5f), C.Control);
                Ui.FillRound(g, new RectangleF(bar.X, bar.Y, Math.Max(S(5), bar.Width * main.DownloadPercent / 100f), bar.Height), S(2.5f), C.Accent);
                Invalidate();
            }
        }
    }
}
