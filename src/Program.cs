using System;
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
            string replay=args.FirstOrDefault(a=>a.EndsWith(AppInfo.ReplayExtension,StringComparison.OrdinalIgnoreCase)&&File.Exists(a));
            bool created;
            using(new Mutex(true,"ESL.Launcher.Singleton",out created)) {
                if(!created&&!args.Contains("--updated")&&replay==null) {
                    MessageBox.Show("ESL 런처가 이미 실행 중입니다.","ESL 런처"); return;
                }
                Application.Run(new LauncherContext(Settings.Load(),replay,args.Contains("--no-game")));
            }
        }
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
            menu.Items.Add("게임 폴더 변경",null,delegate { ChooseFolder(); });
            menu.Items.Add("업데이트 확인",null,async delegate { await Updater.CheckAsync(null,true,Status); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("런처 종료",null,delegate { ExitThread(); });
            tray.ContextMenuStrip=menu; tray.Text="ESL 런처 "+AppInfo.Version; tray.Icon=SystemIcons.Application; tray.Visible=true;
            tray.DoubleClick+=delegate { ShowReplays(null); };
            ReplayEngine.Launch=PlayReplay;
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
            if(!String.Equals(settings.GameFolder,gameFolder,StringComparison.OrdinalIgnoreCase)) { settings.GameFolder=gameFolder; settings.Save(); }
            var s=new GameSession();
            s.OpenReplaysRequested+=()=>ui.BeginInvoke((Action)(()=>ShowReplays(null)));
            s.Exited+=()=>{ try { ui.BeginInvoke((Action)OnGameExited); } catch {} };
            try { s.Start(gameFolder,settings.RecordReplays,playReplay,settings.SkipIntro); session=s; }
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
            bool overGame=session!=null&&session.Process!=null&&!session.Process.HasExited;
            replays.TopMost=overGame;
            if(!replays.Visible)replays.Show(); else replays.RefreshList();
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
