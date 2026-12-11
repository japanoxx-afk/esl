using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Esl {
    static class Program {
        [STAThread]
        static void Main(string[] args) {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException+=(s,e)=>{ Log.Write("오류: "+e.Exception); MessageBox.Show(e.Exception.Message,"ESL 런처 오류",MessageBoxButtons.OK,MessageBoxIcon.Error); };
            Updater.CleanupOld();
            FileAssociation.Register();
            string replay=args.FirstOrDefault(a=>a.EndsWith(AppInfo.ReplayExtension,StringComparison.OrdinalIgnoreCase)&&File.Exists(a));
            bool created;
            using(new Mutex(true,"ESL.Launcher.Singleton",out created)) {
                if(!created&&!args.Contains("--updated")) {
                    if(replay!=null&&OpenRequest.Send(replay))return;  // 실행 중인 런처가 목록에서 엽니다
                    if(replay==null) { MessageBox.Show("ESL 런처가 이미 실행 중입니다.","ESL 런처"); return; }
                }
                Application.Run(new LauncherContext(Settings.Load(),replay,args.Contains("--no-game")));
            }
        }
    }

    // 이미 실행 중인 런처에 리플레이 파일을 넘깁니다(파일 + 이름 있는 이벤트).
    static class OpenRequest {
        const string EventName="Local\\ESL.Launcher.OpenReplay";
        static string FilePath { get { return Path.Combine(AppInfo.DataDirectory,"open-request.txt"); } }
        public static bool Send(string path) {
            try {
                EventWaitHandle ev;
                if(!EventWaitHandle.TryOpenExisting(EventName,out ev))return false;
                using(ev) { Directory.CreateDirectory(AppInfo.DataDirectory); File.WriteAllText(FilePath,Path.GetFullPath(path),System.Text.Encoding.UTF8); ev.Set(); }
                return true;
            } catch(Exception ex) { Log.Write("리플레이 열기 요청 실패: "+ex.Message); return false; }
        }
        public static void Listen(Action<string> open) {
            var ev=new EventWaitHandle(false,EventResetMode.AutoReset,EventName);
            var t=new Thread(()=>{
                while(ev.WaitOne()) {
                    try { string p=File.ReadAllText(FilePath,System.Text.Encoding.UTF8).Trim(); File.Delete(FilePath); if(File.Exists(p))open(p); }
                    catch(Exception ex) { Log.Write("리플레이 열기 요청 읽기 실패: "+ex.Message); }
                }
            }){IsBackground=true,Name="open-request"};
            t.Start();
        }
    }

    // 탐색기에서 .eslreplay를 더블클릭하면 이 런처가 열리도록 현재 사용자 범위(HKCU)에 등록합니다.
    static class FileAssociation {
        const string ProgId="ESL.Replay";
        public static void Register() {
            try {
                string exe=Application.ExecutablePath;
                string command="\""+exe+"\" \"%1\"";
                using(var cmd=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\"+ProgId+@"\shell\open\command"))
                    if(cmd!=null&&String.Equals(cmd.GetValue("") as string,command,StringComparison.OrdinalIgnoreCase))return;
                using(var ext=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\"+AppInfo.ReplayExtension))ext.SetValue("",ProgId);
                using(var p=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\"+ProgId)) {
                    p.SetValue("","ESL 리플레이");
                    using(var icon=p.CreateSubKey("DefaultIcon"))icon.SetValue("","\""+exe+"\",0");
                    using(var c=p.CreateSubKey(@"shell\open\command"))c.SetValue("",command);
                }
                SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);
                Log.Write("리플레이 파일 연결 등록: "+exe);
            } catch(Exception ex) { Log.Write("리플레이 파일 연결 실패: "+ex.Message); }
        }
        [System.Runtime.InteropServices.DllImport("shell32.dll")]
        static extern void SHChangeNotify(int eventId,int flags,IntPtr item1,IntPtr item2);
    }

    // 창 없이 동작합니다: 업데이트 확인 → 게임 실행(메뉴 확장 주입) → 게임 안 '리플레이' 버튼 → 목록 창.
    sealed class LauncherContext : ApplicationContext {
        readonly Settings settings;
        readonly NotifyIcon tray=new NotifyIcon();
        readonly Control ui=new Control();
        GameSession session;
        ReplayListForm replays;
        string gameFolder;

        public LauncherContext(Settings settings,string replay,bool noGame) {
            this.settings=settings;
            ui.CreateControl();
            var menu=new ContextMenuStrip();
            menu.Items.Add("리플레이 목록",null,delegate { ShowReplays(null); });
            menu.Items.Add("게임 실행",null,delegate { StartGame(null); });
            var rec=new ToolStripMenuItem("전투 자동 녹화"){Checked=settings.RecordReplays,CheckOnClick=true};
            rec.CheckedChanged+=delegate { settings.RecordReplays=rec.Checked; settings.Save(); if(session!=null&&session.Process!=null&&!session.Process.HasExited)tray.ShowBalloonTip(3000,"ESL 런처","녹화 설정은 다음 게임 실행부터 적용됩니다.",ToolTipIcon.Info); };
            menu.Items.Add(rec);
            var intro=new ToolStripMenuItem("인트로 영상 건너뛰기"){Checked=settings.SkipIntro,CheckOnClick=true};
            intro.CheckedChanged+=delegate { settings.SkipIntro=intro.Checked; settings.Save(); };
            menu.Items.Add(intro);
            var wide=new ToolStripMenuItem("와이드 화면 (1024×600)"){Checked=settings.WideScreen,CheckOnClick=true};
            wide.CheckedChanged+=delegate { settings.WideScreen=wide.Checked; settings.Save(); if(GameRunning)tray.ShowBalloonTip(3000,"ESL 런처","화면 크기는 다음 게임 실행부터 적용됩니다.",ToolTipIcon.Info); };
            menu.Items.Add(wide);
            var speed=new ToolStripMenuItem("리플레이 시작 배속");
            foreach(int sp in new[]{100,200,400,800}) {
                int v=sp; var it=new ToolStripMenuItem((v/100)+"배"){Checked=settings.ReplaySpeed==v};
                it.Click+=delegate { settings.ReplaySpeed=v; settings.Save(); foreach(ToolStripMenuItem o in speed.DropDownItems)o.Checked=o==it; };
                speed.DropDownItems.Add(it);
            }
            menu.Items.Add(speed);
            menu.Items.Add("게임 폴더 변경",null,delegate { ChooseFolder(); });
            menu.Items.Add("업데이트 확인",null,async delegate { await Updater.CheckAsync(null,true,Status); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("런처 종료",null,delegate { ExitThread(); });
            tray.ContextMenuStrip=menu; tray.Text="ESL 런처 "+AppInfo.Version; tray.Icon=SystemIcons.Application; tray.Visible=true;
            tray.DoubleClick+=delegate { ShowReplays(null); };
            ReplayEngine.Launch=PlayReplay;
            OpenRequest.Listen(p=>ui.BeginInvoke((Action)(()=>ShowReplays(p))));
            Start(replay,noGame);
        }

        void Status(string s) { if(!String.IsNullOrEmpty(s))Log.Write(s); }

        async void Start(string replay,bool noGame) {
            gameFolder=GameLocator.Find(settings);
            if(gameFolder==null&&!ChooseFolder()) { ExitThread(); return; }
            try { tray.Icon=Icon.ExtractAssociatedIcon(Path.Combine(gameFolder,AppInfo.GameExe)); } catch {}
            if(settings.AutoUpdate&&await Updater.CheckAsync(null,false,Status))return; // 새 버전으로 다시 시작
            if(replay!=null||noGame) { ShowReplays(replay); return; }
            StartGame(null);
        }

        bool ChooseFolder() {
            using(var dlg=new FolderBrowserDialog{Description=AppInfo.GameExe+"가 있는 게임 폴더를 선택하세요.",ShowNewFolderButton=false}) {
                if(gameFolder!=null)dlg.SelectedPath=gameFolder;
                while(dlg.ShowDialog()==DialogResult.OK) {
                    if(GameLocator.IsGameFolder(dlg.SelectedPath)) {
                        gameFolder=Path.GetFullPath(dlg.SelectedPath); settings.GameFolder=gameFolder; settings.Save(); return true;
                    }
                    MessageBox.Show("선택한 폴더에 "+AppInfo.GameExe+"가 없습니다.","게임 폴더",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                }
            }
            return false;
        }

        bool GameRunning { get { return session!=null&&session.Process!=null&&!session.Process.HasExited; } }

        void PlayReplay(IWin32Window owner,string path) {
            if(GameRunning) {
                if(!session.RequestPlay(path)) {
                    MessageBox.Show(owner,"실행 중인 게임에 리플레이 기능이 설치되지 않았습니다.\n게임을 종료한 뒤 다시 재생해 주세요.","리플레이",MessageBoxButtons.OK,MessageBoxIcon.Warning); return;
                }
                if(replays!=null&&!replays.IsDisposed)replays.Hide();
                tray.ShowBalloonTip(5000,"리플레이","게임 메인 메뉴에서 재생이 시작됩니다. 전투 중이면 메인 메뉴로 나가면 시작됩니다.",ToolTipIcon.Info);
                return;
            }
            if(replays!=null&&!replays.IsDisposed)replays.Hide();
            StartGame(path);
        }

        void StartGame(string playReplay) {
            if(GameRunning) { tray.ShowBalloonTip(3000,"ESL 런처","게임이 이미 실행 중입니다.",ToolTipIcon.Info); return; }
            if(Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AppInfo.GameExe)).Length>0) {
                MessageBox.Show("다른 곳에서 실행한 게임이 이미 켜져 있습니다.\n그 게임을 끈 뒤 다시 시도해 주세요.","ESL 런처",MessageBoxButtons.OK,MessageBoxIcon.Information);
                return;
            }
            if(!String.Equals(settings.GameFolder,gameFolder,StringComparison.OrdinalIgnoreCase)) { settings.GameFolder=gameFolder; settings.Save(); }
            var s=new GameSession();
            s.OpenReplaysRequested+=()=>ui.BeginInvoke((Action)(()=>ShowReplays(null)));
            s.Exited+=()=>{ try { ui.BeginInvoke((Action)OnGameExited); } catch {} };
            Environment.SetEnvironmentVariable("ESL_REPLAY_SPEED",settings.ReplaySpeed.ToString());
            try { s.Start(gameFolder,settings.RecordReplays,playReplay,settings.SkipIntro,settings.WideScreen); session=s; }
            catch(Exception ex) {
                Log.Write("게임 실행/메뉴 확장 실패: "+ex);
                MessageBox.Show("게임 실행 중 문제가 생겼습니다.\n"+ex.Message+"\n\n게임이 실행되었다면 리플레이 버튼 없이 계속 진행됩니다.","ESL 런처",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                session=s;
            }
        }

        void OnGameExited() {
            if(replays!=null&&!replays.IsDisposed&&replays.Visible) { replays.TopMost=false; replays.RefreshList(); return; } // 목록을 보고 있으면 닫을 때 종료
            ExitThread();
        }

        void ShowReplays(string select) {
            if(replays==null||replays.IsDisposed) {
                replays=new ReplayListForm(()=>gameFolder,select);
                replays.FormClosed+=delegate { if(session==null||session.Process==null||session.Process.HasExited)ExitThread(); };
            }
            else if(select!=null)replays.SelectFile(select);
            bool overGame=session!=null&&session.Process!=null&&!session.Process.HasExited;
            replays.TopMost=overGame;
            if(!replays.Visible)replays.Show();
            replays.RefreshList();
            if(replays.WindowState==FormWindowState.Minimized)replays.WindowState=FormWindowState.Normal;
            replays.Activate(); replays.BringToFront();
        }

        protected override void ExitThreadCore() {
            tray.Visible=false; tray.Dispose();
            if(session!=null)session.Dispose();
            base.ExitThreadCore();
        }
    }
}
