using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace WCS_TASK_Display
{
    /*
     * cIniOpener :: 이 프로그램이 맨 처음 참조하는 INI 파일을 메모장으로 열어 주는 버튼.
     *                 그 옆에 "실행폴더 열기" 버튼도 함께 붙인다. (2026-12-08)
     *                 지금 돌고 있는 실행 파일이 있는 폴더를 탐색기로 연다. 같은 프로그램이 여러 곳에
     *                 복사돼 있을 때 어느 것이 돌고 있는지 바로 확인할 수 있다.
     *
     *   현장에서 설정을 확인하거나 고칠 때 탐색기로 실행 폴더를 찾아 들어가야 했다.
     *   화면에 버튼 하나를 두어 바로 열 수 있게 한다.
     *
     *   버튼 자리는 디자이너에 박지 않고 폼이 뜬 뒤에 잡는다. 프로그램마다 폼 크기와
     *   컨트롤 배치가 달라서 좌표를 하나로 정할 수 없고, 잘못 박으면 기존 컨트롤을
     *   가리기 때문이다. 오른쪽 아래에서부터 훑어 비어 있는 자리에 놓는다.
     *
     *   경로는 GetPrivateProfileString 이 쓰는 것과 같은 상대경로를 그대로 받아
     *   Path.GetFullPath 로 푼다. 프로그램이 실제로 읽는 그 파일이 열린다.
     */
    public static class cIniOpener
    {
        private const int BTN_W = 96;       // 버튼 크기
        private const int BTN_H = 25;
        private const int MARGIN = 8;       // 폼 가장자리에서 띄울 간격
        private const int GAP = 6;          // 다른 컨트롤과 띄울 간격
        private const int STEP = 8;         // 빈 자리를 찾을 때 옮겨 볼 간격

        /*
         * Attach :: 폼에 INI 열기 버튼을 붙인다.
         *   frm         버튼을 붙일 폼
         *   strIniPath  프로그램이 쓰는 INI 경로 (상대경로 그대로 넘기면 된다)
         */
        public static void Attach(Form frm, string strIniPath)
        {
            if (frm == null)
                return;

            // 두 번 부르더라도 버튼이 겹쳐 쌓이지 않게 한다
            if (frm.Controls.ContainsKey("btnOpenIni"))
                return;

            // 자리를 잡는 일은 Shown 까지 미룬다.
            //   Load 안에서는 아직 컨트롤이 다 보이지 않거나 크기가 잡히지 않은 것이 있어,
            //   그 시점에 빈 자리를 찾으면 나중에 나타난 컨트롤과 겹칠 수 있다.
            if (!frm.Visible)
            {
                Form frmTarget = frm;
                string strPath = strIniPath;
                EventHandler onShown = null;
                onShown = delegate(object sender, EventArgs e)
                {
                    frmTarget.Shown -= onShown;
                    Place(frmTarget, strPath);
                };
                frm.Shown += onShown;
                return;
            }

            Place(frm, strIniPath);
        }

        private static void Place(Form frm, string strIniPath)
        {
            if (frm.Controls.ContainsKey("btnOpenIni"))
                return;

            Button btn = new Button();
            btn.Name = "btnOpenIni";
            btn.Text = "INI 열기";
            btn.Size = new Size(BTN_W, BTN_H);
            btn.TabStop = false;
            btn.UseVisualStyleBackColor = true;
            btn.Tag = strIniPath;
            btn.Click += new EventHandler(OnClickOpenIni);

            // 빽빽한 화면도 있어서 큰 크기로 안 되면 조금씩 줄여 가며 자리를 찾는다.
            Size[] sizes = new Size[] { new Size(BTN_W, BTN_H), new Size(78, 22), new Size(64, 20) };
            Point pt = Point.Empty;
            bool bFound = false;
            for (int i = 0; i < sizes.Length && !bFound; i++)
            {
                if (FindFreeSpot(frm, sizes[i], out pt))
                {
                    btn.Size = sizes[i];
                    bFound = true;
                }
            }

            if (bFound)
            {
                // 놓인 쪽 모서리를 따라가게 한다. 창 크기가 바뀌어도 자리를 지킨다.
                btn.Location = pt;
                AnchorStyles anchor = AnchorStyles.None;
                anchor |= (pt.X > frm.ClientSize.Width / 2) ? AnchorStyles.Right : AnchorStyles.Left;
                anchor |= (pt.Y > frm.ClientSize.Height / 2) ? AnchorStyles.Bottom : AnchorStyles.Top;
                btn.Anchor = anchor;

                frm.Controls.Add(btn);
                btn.BringToFront();
                PlaceFolderButton(frm, btn);
                return;
            }

            // 그래도 자리가 없으면 폼을 키워 아래에 전용 띠를 만든다.
            PlaceInNewStrip(frm, btn);
            PlaceFolderButton(frm, btn);
        }

        /*
         * PlaceFolderButton :: "실행폴더 열기" 버튼을 붙인다.
         *   INI 열기 버튼을 먼저 놓은 뒤에 부른다. 빈 자리를 같은 방법으로 찾으므로 보통은 INI 열기 왼쪽에 놓인다.
         *   INI 열기가 전용 띠에 놓였으면 같은 띠의 왼쪽에 둔다.
         */
        private static void PlaceFolderButton(Form frm, Button btnIni)
        {
            Button btn = new Button();
            btn.Name = "btnOpenExeDir";
            btn.TabStop = false;
            btn.UseVisualStyleBackColor = true;
            btn.Click += new EventHandler(OnClickOpenExeDir);

            Panel pnl = btnIni.Parent as Panel;
            if (pnl != null && pnl.Name == "pnlOpenIni")
            {
                btn.Size = new Size(BTN_W, BTN_H);
                btn.Text = "실행폴더 열기";
                btn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                btn.Location = new Point(btnIni.Left - BTN_W - GAP, btnIni.Top);
                pnl.Controls.Add(btn);
                return;
            }

            // 놓을 크기와 글자를 정한다. 좁은 자리에서는 글자를 줄이고, 그래도 안 되면 글꼴을 조금 작게 한다.
            Point pt = Point.Empty;
            bool bFound = false;
            Font fntSmall = new Font(frm.Font.FontFamily, 8f, FontStyle.Regular);

            // 먼저 INI 열기 바로 옆(왼쪽, 오른쪽, 위, 아래)이 비어 있는지 본다.
            Size[] beside = new Size[] { new Size(BTN_W, BTN_H), new Size(78, 22), new Size(72, 22), new Size(64, BTN_H) };
            Font[] fonts = new Font[] { frm.Font, frm.Font, frm.Font, fntSmall };
            for (int i = 0; i < beside.Length && !bFound; i++)
            {
                string strLabel = LabelFor(fonts[i], beside[i]);
                if (strLabel != null && FindSpotBeside(frm, btnIni, beside[i], out pt))
                {
                    btn.Size = beside[i];
                    btn.Font = fonts[i];
                    btn.Text = strLabel;
                    bFound = true;
                }
            }

            // 옆에 자리가 없으면 화면 전체에서 빈 자리를 찾는다.
            Size[] sizes = new Size[] { new Size(BTN_W, BTN_H), new Size(78, 22), new Size(64, 20) };
            for (int i = 0; i < sizes.Length && !bFound; i++)
            {
                Font fnt = (sizes[i].Width > 64) ? frm.Font : fntSmall;
                string strLabel = LabelFor(fnt, sizes[i]);
                if (strLabel != null && FindFreeSpot(frm, sizes[i], out pt))
                {
                    btn.Size = sizes[i];
                    btn.Font = fnt;
                    btn.Text = strLabel;
                    bFound = true;
                }
            }

            new ToolTip().SetToolTip(btn, "지금 돌고 있는 프로그램의 폴더를 연다");

            if (bFound)
            {
                btn.Location = pt;
                AnchorStyles anchor = AnchorStyles.None;
                anchor |= (pt.X > frm.ClientSize.Width / 2) ? AnchorStyles.Right : AnchorStyles.Left;
                anchor |= (pt.Y > frm.ClientSize.Height / 2) ? AnchorStyles.Bottom : AnchorStyles.Top;
                btn.Anchor = anchor;
                frm.Controls.Add(btn);
                btn.BringToFront();
                return;
            }

            // 빈 자리가 없으면 폼을 키워 아래에 전용 띠를 만든다.
            btn.Size = new Size(BTN_W, BTN_H);
            btn.Text = "실행폴더 열기";
            PlaceInNewStrip(frm, btn);
        }

        // 이 크기에 잘리지 않고 들어가는 버튼 글자. 폼마다 글꼴이 달라 재서 정한다. 둘 다 안 들어가면 null.
        private static string LabelFor(Font fnt, Size sz)
        {
            string[] labels = new string[] { "실행폴더 열기", "폴더 열기" };
            for (int i = 0; i < labels.Length; i++)
            {
                if (TextRenderer.MeasureText(labels[i], fnt).Width + 6 <= sz.Width)
                    return labels[i];
            }
            return null;
        }

        // 기준 버튼의 왼쪽 / 오른쪽 / 위 / 아래 중 다른 컨트롤과 겹치지 않고 화면 안에 드는 자리.
        private static bool FindSpotBeside(Form frm, Button anchorBtn, Size sz, out Point result)
        {
            result = Point.Empty;
            if (anchorBtn.Parent != frm)
                return false;

            List<Rectangle> used = new List<Rectangle>();
            CollectBlockers(frm, Point.Empty, used);

            Rectangle a = anchorBtn.Bounds;
            Point[] cand = new Point[]
            {
                new Point(a.Left - sz.Width - GAP, a.Top),
                new Point(a.Right + GAP, a.Top),
                new Point(a.Right - sz.Width, a.Top - sz.Height - GAP),
                new Point(a.Right - sz.Width, a.Bottom + GAP)
            };

            for (int i = 0; i < cand.Length; i++)
            {
                Rectangle r = new Rectangle(cand[i], sz);
                if (!frm.ClientRectangle.Contains(r))
                    continue;

                // 옆자리는 간격을 조금만 두고 본다
                Rectangle probe = Rectangle.Inflate(r, 2, 2);
                bool bHit = false;
                for (int k = 0; k < used.Count; k++)
                {
                    if (used[k].IntersectsWith(probe))
                    {
                        bHit = true;
                        break;
                    }
                }
                if (!bHit)
                {
                    result = cand[i];
                    return true;
                }
            }
            return false;
        }

        private static void OnClickOpenExeDir(object sender, EventArgs e)
        {
            try
            {
                // 지금 돌고 있는 실행 파일의 폴더. (작업 폴더가 아니라 exe 가 있는 곳)
                string strDir = Application.StartupPath;
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + strDir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show("실행 폴더를 열지 못했습니다." + Environment.NewLine + ex.Message,
                                "실행폴더 열기", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void PlaceInNewStrip(Form frm, Button btn)
        {
            Panel pnl = new Panel();
            pnl.Name = "pnlOpenIni";
            pnl.Height = BTN_H + MARGIN;
            pnl.Dock = DockStyle.Bottom;

            if (frm.WindowState == FormWindowState.Normal)
                frm.Height += pnl.Height;       // 기존 영역이 줄지 않게 폼을 키운다

            frm.Controls.Add(pnl);
            pnl.BringToFront();

            btn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btn.Location = new Point(pnl.ClientSize.Width - BTN_W - MARGIN, 2);
            pnl.Controls.Add(btn);
        }

        /*
         * FindFreeSpot :: 실제 컨트롤과 겹치지 않는 자리를 찾는다.
         *
         *   폼이 커다란 Panel 하나로 덮여 있는 경우가 많다. 그 Panel 을 피하려 들면
         *   놓을 자리가 없다. 컨테이너의 빈 곳에는 놓아도 되므로, 자식이 있는
         *   컨테이너는 통과해 들어가고 실제로 뭔가 그려지는 잎 컨트롤만 피한다.
         *
         *   다만 탭은 통째로 피한다. 탭을 바꾸면 그 자리에 다른 내용이 올라와
         *   버튼이 그 위를 덮게 되기 때문이다. 메뉴/상태바/툴바도 같은 이유로 피한다.
         */
        private static bool FindFreeSpot(Form frm, Size sz, out Point result)
        {
            result = Point.Empty;
            Rectangle client = frm.ClientRectangle;

            List<Rectangle> used = new List<Rectangle>();
            CollectBlockers(frm, Point.Empty, used);

            for (int y = client.Bottom - sz.Height - MARGIN; y >= client.Top + MARGIN; y -= STEP)
            {
                for (int x = client.Right - sz.Width - MARGIN; x >= client.Left + MARGIN; x -= STEP)
                {
                    Rectangle probe = new Rectangle(x - GAP, y - GAP,
                                                    sz.Width + GAP * 2, sz.Height + GAP * 2);
                    bool bHit = false;
                    for (int i = 0; i < used.Count; i++)
                    {
                        if (used[i].IntersectsWith(probe))
                        {
                            bHit = true;
                            break;
                        }
                    }
                    if (!bHit)
                    {
                        result = new Point(x, y);
                        return true;
                    }
                }
            }

            return false;       // 놓을 자리가 없다
        }

        /*
         * CollectBlockers :: 피해야 할 컨트롤들의 자리를 폼 기준 좌표로 모은다.
         *   pt 는 parent 의 클라이언트 원점이 폼 기준 어디인지를 나타낸다.
         */
        private static void CollectBlockers(Control parent, Point pt, List<Rectangle> list)
        {
            foreach (Control c in parent.Controls)
            {
                if (c == null || !c.Visible)
                    continue;

                Rectangle abs = new Rectangle(pt.X + c.Left, pt.Y + c.Top, c.Width, c.Height);

                if (IsAlwaysAvoid(c))
                {
                    list.Add(abs);
                    continue;
                }

                if (c.Controls.Count > 0)
                {
                    // 컨테이너는 통과한다. 빈 곳에는 놓아도 되기 때문이다.
                    Point inner = new Point(abs.X + c.ClientRectangle.X, abs.Y + c.ClientRectangle.Y);
                    CollectBlockers(c, inner, list);
                }
                else
                {
                    list.Add(abs);
                }
            }
        }

        private static bool IsAlwaysAvoid(Control c)
        {
            // 탭은 내용이 바뀌므로 통째로 피한다. 메뉴/상태바/툴바도 마찬가지다.
            if (c is TabControl) return true;
            if (c is MenuStrip) return true;
            if (c is StatusStrip) return true;
            if (c is ToolStrip) return true;
            return false;
        }

        private static void OnClickOpenIni(object sender, EventArgs e)
        {
            Button btn = sender as Button;
            if (btn == null)
                return;

            string strPath = btn.Tag as string;
            if (string.IsNullOrEmpty(strPath))
                return;

            try
            {
                // 프로그램이 INI 를 읽을 때와 같은 기준(현재 작업 폴더)으로 푼다
                string strFull = Path.GetFullPath(strPath);

                if (!File.Exists(strFull))
                {
                    MessageBox.Show("INI 파일이 없습니다." + Environment.NewLine + strFull,
                                    "INI 열기", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                Process.Start(new ProcessStartInfo("notepad.exe", "\"" + strFull + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show("INI 파일을 열지 못했습니다." + Environment.NewLine + ex.Message,
                                "INI 열기", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
