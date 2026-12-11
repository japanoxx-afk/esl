using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;

namespace Esl {
    // 게임 메인 메뉴(title.spr + TitelMainButton_plus.Spr)를 그대로 그린 런처 화면.
    public sealed class MainForm : Form {
        sealed class MenuButton {
            public string Text; public Rectangle Bounds; public Action Click;
        }

        readonly Settings settings;
        readonly List<MenuButton> buttons=new List<MenuButton>();
        Bitmap background; Bitmap[] buttonFrames;
        string gameFolder;
        int hover=-1,pressed=-1;
        string status="";
        Rectangle folderLink,updateLink;
        Process game;
        readonly Font buttonFont=new Font("맑은 고딕",14f,FontStyle.Bold,GraphicsUnit.Pixel);
        readonly Font smallFont=new Font("맑은 고딕",12f,FontStyle.Regular,GraphicsUnit.Pixel);
        readonly string openReplay;

        public MainForm(Settings settings,string openReplay) {
            this.settings=settings; this.openReplay=openReplay;
            Text="임진록2+ 조선의 반격 · ESL 런처 "+AppInfo.Version;
            ClientSize=new Size(800,600);
            FormBorderStyle=FormBorderStyle.FixedSingle; MaximizeBox=false;
            StartPosition=FormStartPosition.CenterScreen;
            AutoScaleMode=AutoScaleMode.None;
            DoubleBuffered=true; BackColor=Color.Black;
            SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint,true);

            // 원래 메뉴의 8개 버튼(4×2) 배치에 리플레이를 1행 5번째로 추가합니다.
            int[] xs={20,131,243,355,467}; int y1=488,y2=542;
            Add("시나리오",xs[0],y1,StartGame);
            Add("사용자변경",xs[1],y1,StartGame);
            Add("불러오기",xs[2],y1,StartGame);
            Add("카톡오픈방",xs[3],y1,OpenKakao);
            Add("리플레이",xs[4],y1,ShowReplays);
            Add("서    장",xs[0],y2,StartGame);
            Add("임의게임",xs[1],y2,StartGame);
            Add("HQNET",xs[2],y2,StartGame);
            Add("종료하기",xs[3],y2,Close);
            folderLink=new Rectangle(560,578,110,18); updateLink=new Rectangle(680,578,110,18);

            LocateGame(false);
            Shown+=async delegate {
                if(openReplay!=null)ShowReplays();
                if(settings.AutoUpdate)await Updater.CheckAsync(this,false,SetStatus);
            };
        }

        void Add(string text,int x,int y,Action click) {
            buttons.Add(new MenuButton{Text=text,Bounds=new Rectangle(x,y,100,36),Click=click});
        }

        void SetStatus(string text) { status=text??""; Invalidate(new Rectangle(0,560,800,40)); }

        void LocateGame(bool ask) {
            gameFolder=ask?null:GameLocator.Find(settings);
            if(gameFolder==null) {
                using(var dlg=new FolderBrowserDialog{Description=AppInfo.GameExe+"가 있는 게임 폴더를 선택하세요.",ShowNewFolderButton=false}) {
                    if(!String.IsNullOrEmpty(settings.GameFolder)&&Directory.Exists(settings.GameFolder))dlg.SelectedPath=settings.GameFolder;
                    while(dlg.ShowDialog(this.Visible?this:null)==DialogResult.OK) {
                        if(GameLocator.IsGameFolder(dlg.SelectedPath)) { gameFolder=dlg.SelectedPath; break; }
                        MessageBox.Show("선택한 폴더에 "+AppInfo.GameExe+"가 없습니다.","게임 폴더",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    }
                }
                if(gameFolder==null&&ask)gameFolder=GameLocator.Find(settings);
            }
            if(gameFolder!=null&&!String.Equals(settings.GameFolder,gameFolder,StringComparison.OrdinalIgnoreCase)) { settings.GameFolder=gameFolder; settings.Save(); }
            LoadArt();
            SetStatus(gameFolder==null?"게임 폴더를 찾지 못했습니다. 오른쪽 아래 '게임 폴더'를 눌러 지정하세요.":"게임 폴더: "+gameFolder);
        }

        void LoadArt() {
            DisposeArt();
            if(gameFolder==null) { Invalidate(); return; }
            try {
                var pal=Spr.LoadPalette(Path.Combine(gameFolder,"pal","title_plus.PAL"));
                background=Spr.LoadFrame(Path.Combine(gameFolder,"yfnt","title.spr"),pal,0);
                string btn=Path.Combine(gameFolder,"yfnt","TitelMainButton_plus.Spr");
                int n=Math.Min(3,Spr.FrameCount(btn)); buttonFrames=new Bitmap[n];
                for(int i=0;i<n;i++)buttonFrames[i]=Spr.LoadFrame(btn,pal,i);
            } catch(Exception ex) {
                Log.Write("메뉴 그림 읽기 실패: "+ex.Message); DisposeArt();
            }
            try { Icon=Icon.ExtractAssociatedIcon(Path.Combine(gameFolder,AppInfo.GameExe)); } catch {}
            Invalidate();
        }

        void DisposeArt() {
            if(background!=null) { background.Dispose(); background=null; }
            if(buttonFrames!=null) { foreach(var b in buttonFrames)if(b!=null)b.Dispose(); buttonFrames=null; }
        }

        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            g.InterpolationMode=InterpolationMode.NearestNeighbor; g.PixelOffsetMode=PixelOffsetMode.Half;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            if(background!=null)g.DrawImage(background,0,0,800,600);
            else using(var br=new LinearGradientBrush(ClientRectangle,Color.FromArgb(48,40,28),Color.Black,90f))g.FillRectangle(br,ClientRectangle);

            for(int i=0;i<buttons.Count;i++) {
                var b=buttons[i]; int frame=i==pressed&&i==hover?2:i==hover?1:0;
                if(buttonFrames!=null&&buttonFrames.Length>0) g.DrawImage(buttonFrames[Math.Min(frame,buttonFrames.Length-1)],b.Bounds);
                else DrawFallbackButton(g,b.Bounds,frame);
                var r=b.Bounds; if(frame==2)r.Offset(1,1);
                DrawOutlined(g,b.Text,buttonFont,r,frame==0?Color.FromArgb(222,210,180):Color.FromArgb(255,236,170),StringAlignment.Center);
            }
            DrawOutlined(g,"ESL 런처 v"+AppInfo.Version,smallFont,new Rectangle(560,4,232,18),Color.FromArgb(210,200,170),StringAlignment.Far);
            DrawOutlined(g,status,smallFont,new Rectangle(8,578,548,18),Color.FromArgb(200,190,160),StringAlignment.Near);
            DrawOutlined(g,"게임 폴더",smallFont,folderLink,Color.FromArgb(240,210,120),StringAlignment.Far);
            DrawOutlined(g,"업데이트 확인",smallFont,updateLink,Color.FromArgb(240,210,120),StringAlignment.Far);
        }

        static void DrawFallbackButton(Graphics g,Rectangle r,int frame) {
            using(var path=new GraphicsPath()) {
                int d=r.Height-4; var rr=Rectangle.Inflate(r,-2,-2);
                path.AddArc(rr.X,rr.Y,d,d,90,180); path.AddArc(rr.Right-d,rr.Y,d,d,270,180); path.CloseFigure();
                g.SmoothingMode=SmoothingMode.AntiAlias;
                using(var br=new SolidBrush(frame==0?Color.FromArgb(30,28,24):Color.FromArgb(45,38,30)))g.FillPath(br,path);
                using(var pen=new Pen(Color.FromArgb(176,132,60),2f))g.DrawPath(pen,path);
                g.SmoothingMode=SmoothingMode.None;
            }
        }

        static void DrawOutlined(Graphics g,string text,Font font,Rectangle r,Color color,StringAlignment align) {
            if(String.IsNullOrEmpty(text))return;
            using(var sf=new StringFormat{Alignment=align,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
            using(var shadow=new SolidBrush(Color.FromArgb(220,0,0,0)))using(var fg=new SolidBrush(color)) {
                for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)if(dx!=0||dy!=0) { var s=r; s.Offset(dx,dy); g.DrawString(text,font,shadow,s,sf); }
                g.DrawString(text,font,fg,r,sf);
            }
        }

        int HitTest(Point p) { for(int i=0;i<buttons.Count;i++)if(buttons[i].Bounds.Contains(p))return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e); int h=HitTest(e.Location);
            bool link=folderLink.Contains(e.Location)||updateLink.Contains(e.Location);
            Cursor=h>=0||link?Cursors.Hand:Cursors.Default;
            if(h!=hover) { hover=h; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if(hover!=-1) { hover=-1; Invalidate(); } }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e); if(e.Button!=MouseButtons.Left)return;
            pressed=HitTest(e.Location); Invalidate();
        }
        protected override async void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e); if(e.Button!=MouseButtons.Left)return;
            int h=HitTest(e.Location),p=pressed; pressed=-1; Invalidate();
            if(h>=0&&h==p) { buttons[h].Click(); return; }
            if(folderLink.Contains(e.Location))LocateGame(true);
            else if(updateLink.Contains(e.Location))await Updater.CheckAsync(this,true,SetStatus);
        }

        bool EnsureGame() {
            if(gameFolder!=null&&GameLocator.IsGameFolder(gameFolder))return true;
            LocateGame(true); return gameFolder!=null;
        }

        void StartGame() {
            if(!EnsureGame())return;
            if(game!=null&&!game.HasExited) { SetStatus("게임이 이미 실행 중입니다."); return; }
            try {
                var psi=new ProcessStartInfo(Path.Combine(gameFolder,AppInfo.GameExe)){WorkingDirectory=gameFolder,UseShellExecute=true};
                game=Process.Start(psi);
                Log.Write("게임 실행: "+psi.FileName);
                SetStatus("게임을 실행했습니다.");
                if(game!=null) {
                    game.EnableRaisingEvents=true;
                    game.Exited+=delegate { try { BeginInvoke((Action)OnGameExited); } catch {} };
                    WindowState=FormWindowState.Minimized;
                }
            } catch(Exception ex) {
                Log.Write("게임 실행 실패: "+ex);
                MessageBox.Show(this,"게임을 실행하지 못했습니다.\n"+ex.Message,"실행 오류",MessageBoxButtons.OK,MessageBoxIcon.Error);
            }
        }

        void OnGameExited() {
            SetStatus("게임이 종료되었습니다.");
            if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
            Activate();
        }

        void OpenKakao() {
            try { Process.Start(new ProcessStartInfo(AppInfo.KakaoUrl){UseShellExecute=true}); }
            catch(Exception ex) { MessageBox.Show(this,"링크를 열지 못했습니다.\n"+AppInfo.KakaoUrl+"\n"+ex.Message,"카톡오픈방"); }
        }

        ReplayListForm replays;
        void ShowReplays() {
            if(replays==null||replays.IsDisposed) {
                replays=new ReplayListForm(()=>gameFolder,openReplay);
                replays.Show(this);
            } else { replays.Activate(); replays.RefreshList(); }
        }

        protected override void Dispose(bool disposing) {
            if(disposing) { DisposeArt(); buttonFont.Dispose(); smallFont.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
