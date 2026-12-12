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
                    if(OpenRequest.Send(replay))return;  // 실행 중인 런처가 창(또는 리플레이 목록)을 앞으로 띄웁니다
                    if(replay==null) { MessageBox.Show("ESL 런처가 이미 실행 중입니다.","ESL 런처"); return; }
                }
                Application.Run(new LauncherContext(Settings.Load(),replay));
            }
        }
    }

    // 이미 실행 중인 런처에 리플레이 파일(없으면 빈 줄 = 런처 창 열기)을 넘깁니다(파일 + 이름 있는 이벤트).
    static class OpenRequest {
        const string EventName="Local\\ESL.Launcher.OpenReplay";
        static string FilePath { get { return Path.Combine(AppInfo.DataDirectory,"open-request.txt"); } }
        public static bool Send(string path) {
            try {
                EventWaitHandle ev;
                if(!EventWaitHandle.TryOpenExisting(EventName,out ev))return false;
                using(ev) { Directory.CreateDirectory(AppInfo.DataDirectory); File.WriteAllText(FilePath,path==null?"":Path.GetFullPath(path),System.Text.Encoding.UTF8); ev.Set(); }
                return true;
            } catch(Exception ex) { Log.Write("리플레이 열기 요청 실패: "+ex.Message); return false; }
        }
        public static void Listen(Action<string> open) {
            var ev=new EventWaitHandle(false,EventResetMode.AutoReset,EventName);
            var t=new Thread(()=>{
                while(ev.WaitOne()) {
                    try { string p=File.ReadAllText(FilePath,System.Text.Encoding.UTF8).Trim(); File.Delete(FilePath); if(p=="")open(null); else if(File.Exists(p))open(p); }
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

    // 런처 창(옵션 선택) → '게임 시작' → 게임 실행(메뉴 확장 주입) → 게임 종료 → 다시 런처 창.
    // 게임 안 '리플레이' 버튼은 목록 창을 게임 위에 띄웁니다.
    sealed class LauncherContext : ApplicationContext {
        readonly Settings settings;
        readonly NotifyIcon tray=new NotifyIcon();
        readonly Control ui=new Control();
        readonly LauncherForm main;
        GameSession session;
        ReplayListForm replays;
        string gameFolder;
        bool checking,exiting;

        public LauncherContext(Settings settings,string replay) {
            this.settings=settings;
            ui.CreateControl();
            main=new LauncherForm(settings);
            main.StartRequested+=()=>StartGame(null);
            main.ReplaysRequested+=()=>ShowReplays(null);
            main.FolderRequested+=()=>ChooseFolder();
            main.UpdateRequested+=()=>CheckUpdate(true);
            main.FormClosing+=(s,e)=>{
                if(exiting||e.CloseReason!=CloseReason.UserClosing)return;
                if(GameRunning) { e.Cancel=true; main.Hide(); } // 게임 중에는 창만 숨깁니다
            };
            main.FormClosed+=delegate { if(!exiting)ExitThread(); };

            var menu=new ContextMenuStrip();
            menu.Items.Add("런처 창 열기",null,delegate { ShowMain(); });
            menu.Items.Add("리플레이 목록",null,delegate { ShowReplays(null); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("런처 종료",null,delegate { ExitThread(); });
            tray.ContextMenuStrip=menu; tray.Text="ESL 런처 "+AppInfo.Version; tray.Icon=SystemIcons.Application; tray.Visible=true;
            tray.DoubleClick+=delegate { ShowMain(); };
            ReplayEngine.Launch=PlayReplay;
            OpenRequest.Listen(p=>ui.BeginInvoke((Action)(()=>{ if(p==null)ShowMain(); else ShowReplays(p); })));

            gameFolder=GameLocator.Find(settings); main.SetFolder(gameFolder); UseGameIcon();
            ShowMain();
            if(replay!=null)ShowReplays(replay);
            if(settings.AutoUpdate)ui.BeginInvoke((Action)(()=>CheckUpdate(false)));
            ArenaUpload.StatusChanged+=s=>{ try { ui.BeginInvoke((Action)(()=>Status(s))); } catch {} };
            main.ArenaUploadChanged+=ApplyArenaUpload;
            ApplyArenaUpload();
        }

        // 전적 사이트 자동 업로드: 설정이 켜져 있으면 런처가 떠 있는 동안 30초마다 리플레이 폴더를 살핍니다.
        void ApplyArenaUpload() {
            if(settings.ArenaUpload) { if(!ArenaUpload.Running)ArenaUpload.Start(()=>ReplayLibrary.UserFolder,null); }
            else ArenaUpload.Stop();
        }

        void UseGameIcon() {
            if(gameFolder==null)return;
            try { tray.Icon=main.Icon=Icon.ExtractAssociatedIcon(Path.Combine(gameFolder,AppInfo.GameExe)); } catch {}
        }

        void Status(string s) { if(String.IsNullOrEmpty(s))return; Log.Write(s); if(!main.IsDisposed)main.SetStatus(s); }

        async void CheckUpdate(bool interactive) {
            if(checking)return;
            checking=true; main.SetState(GameRunning,true);
            try { await Updater.CheckAsync(main,interactive,Status); } // 업데이트하면 새 버전으로 다시 시작합니다
            finally { checking=false; if(!main.IsDisposed)main.SetState(GameRunning,false); }
        }

        void ShowMain() {
            if(main.IsDisposed)return;
            main.SetState(GameRunning,checking);
            main.TopMost=GameRunning;
            main.Show();
            if(main.WindowState==FormWindowState.Minimized)main.WindowState=FormWindowState.Normal;
            main.Activate(); main.BringToFront();
        }

        bool ChooseFolder() {
            using(var dlg=new FolderBrowserDialog{Description=AppInfo.GameExe+"가 있는 게임 폴더를 선택하세요.",ShowNewFolderButton=false}) {
                if(gameFolder!=null)dlg.SelectedPath=gameFolder;
                while(dlg.ShowDialog()==DialogResult.OK) {
                    if(GameLocator.IsGameFolder(dlg.SelectedPath)) {
                        gameFolder=Path.GetFullPath(dlg.SelectedPath); settings.GameFolder=gameFolder; settings.Save(); main.SetFolder(gameFolder); UseGameIcon(); return true;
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
            if(gameFolder==null&&!ChooseFolder())return;
            if(!String.Equals(settings.GameFolder,gameFolder,StringComparison.OrdinalIgnoreCase)) { settings.GameFolder=gameFolder; settings.Save(); }
            main.Hide();
            var s=new GameSession();
            s.OpenReplaysRequested+=()=>ui.BeginInvoke((Action)(()=>ShowReplays(null)));
            s.Exited+=()=>{ try { ui.BeginInvoke((Action)OnGameExited); } catch {} };
            Environment.SetEnvironmentVariable("ESL_REPLAY_SPEED",settings.ReplaySpeed.ToString());
            try { s.Start(gameFolder,settings.RecordReplays,playReplay,settings); session=s; }
            catch(Exception ex) {
                Log.Write("게임 실행/메뉴 확장 실패: "+ex);
                MessageBox.Show("게임 실행 중 문제가 생겼습니다.\n"+ex.Message+"\n\n게임이 실행되었다면 리플레이 버튼 없이 계속 진행됩니다.","ESL 런처",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                session=s;
            }
            if(!GameRunning)ShowMain();
        }

        void OnGameExited() {
            if(replays!=null&&!replays.IsDisposed&&replays.Visible) { replays.TopMost=false; replays.RefreshList(); } // 리플레이 목록은 그대로 둡니다
            main.SetStatus(""); ShowMain();
            if(settings.AutoUpdate)CheckUpdate(false); // 런처를 켜 둔 채 게임만 다시 켜도 새 버전을 받도록
        }

        void ShowReplays(string select) {
            if(replays==null||replays.IsDisposed) {
                replays=new ReplayListForm(()=>gameFolder,select); replays.SettingsRequested+=ShowMain;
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
            exiting=true;
            tray.Visible=false; tray.Dispose();
            ArenaUpload.Stop();
            if(session!=null)session.Dispose();
            base.ExitThreadCore();
        }
    }
}
