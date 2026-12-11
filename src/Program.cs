using System;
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
                Application.Run(new MainForm(Settings.Load(),replay));
            }
        }
    }
}
