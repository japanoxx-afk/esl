using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Esl {
    // 게임을 실행하고 메뉴 확장 DLL(native/esl_menu.c)을 주입합니다. 게임 파일은 바꾸지 않습니다.
    public sealed class GameSession : IDisposable {
        public Process Process { get; private set; }
        public event Action OpenReplaysRequested;
        public event Action Exited;
        readonly ManualResetEvent stop=new ManualResetEvent(false);

        public static string ExtractHookDll() {
            byte[] bytes;
            using(var s=typeof(GameSession).Assembly.GetManifestResourceStream("Esl.MenuHook")) {
                if(s==null)throw new IOException("런처에 메뉴 확장 DLL이 없습니다.");
                bytes=new byte[s.Length]; s.Read(bytes,0,bytes.Length);
            }
            string hash;
            using(var sha=SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").Substring(0,12).ToLowerInvariant();
            string dir=Path.Combine(AppInfo.DataDirectory,"bin"); Directory.CreateDirectory(dir);
            string path=Path.Combine(dir,"esl_menu-"+hash+".dll");
            if(!File.Exists(path)) { string tmp=path+".tmp"; File.WriteAllBytes(tmp,bytes); File.Move(tmp,path); }
            return path;
        }

        public void Start(string gameFolder) {
            string dll=ExtractHookDll();
            var psi=new ProcessStartInfo(Path.Combine(gameFolder,AppInfo.GameExe)){WorkingDirectory=gameFolder,UseShellExecute=false};
            Process=Process.Start(psi);
            Process.EnableRaisingEvents=true;
            Process.Exited+=delegate { stop.Set(); var e=Exited; if(e!=null)e(); };
            Log.Write("게임 실행 pid="+Process.Id);
            WaitForLoader(Process);
            Inject(Process,dll);
            new Thread(Listen){IsBackground=true,Name="ESL replay button"}.Start();
        }

        // 실행 파일이 정적으로 불러오는 [ESL]Syw2plus.dll이 보이면 로더 초기화가 끝난 것입니다.
        static void WaitForLoader(Process p) {
            var clock=Stopwatch.StartNew();
            while(clock.ElapsedMilliseconds<15000) {
                if(p.HasExited)throw new IOException("게임이 바로 종료되었습니다.");
                try {
                    p.Refresh();
                    foreach(ProcessModule m in p.Modules)
                        if(String.Equals(m.ModuleName,"[ESL]Syw2plus.dll",StringComparison.OrdinalIgnoreCase))return;
                } catch(Win32Exception) {} catch(InvalidOperationException) {}
                Thread.Sleep(30);
            }
            Log.Write("ESL DLL 로드를 확인하지 못해 그대로 주입합니다.");
        }

        static void Inject(Process p,string dll) {
            IntPtr h=OpenProcess(0x043A,false,p.Id); // CREATE_THREAD|VM_OPERATION|VM_WRITE|VM_READ|QUERY_INFORMATION
            if(h==IntPtr.Zero)throw new Win32Exception();
            try {
                byte[] path=Encoding.Unicode.GetBytes(dll+"\0");
                IntPtr mem=VirtualAllocEx(h,IntPtr.Zero,(UIntPtr)path.Length,0x3000,4);
                if(mem==IntPtr.Zero)throw new Win32Exception();
                UIntPtr written;
                if(!WriteProcessMemory(h,mem,path,(UIntPtr)path.Length,out written))throw new Win32Exception();
                IntPtr load=GetProcAddress(GetModuleHandle("kernel32.dll"),"LoadLibraryW");
                IntPtr t=CreateRemoteThread(h,IntPtr.Zero,UIntPtr.Zero,load,mem,0,IntPtr.Zero);
                if(t==IntPtr.Zero)throw new Win32Exception();
                WaitForSingleObject(t,10000); uint code; GetExitCodeThread(t,out code); CloseHandle(t);
                VirtualFreeEx(h,mem,UIntPtr.Zero,0x8000);
                if(code==0)throw new IOException("메뉴 확장 DLL을 불러오지 못했습니다.");
                Log.Write("메뉴 확장 주입 완료 0x"+code.ToString("X8"));
            } finally { CloseHandle(h); }
        }

        void Listen() {
            string name=@"Local\ESL.Launcher.OpenReplays."+Process.Id;
            EventWaitHandle ev=null;
            for(int i=0;i<100&&ev==null;i++) {
                try { ev=EventWaitHandle.OpenExisting(name); }
                catch(WaitHandleCannotBeOpenedException) { if(stop.WaitOne(100))return; }
            }
            if(ev==null) { Log.Write("리플레이 버튼 신호를 찾지 못했습니다(메뉴 확장 미설치)."); return; }
            using(ev) {
                var handles=new WaitHandle[]{ev,stop};
                while(WaitHandle.WaitAny(handles)==0) { var e=OpenReplaysRequested; if(e!=null)e(); }
            }
        }

        public void Dispose() { stop.Set(); }

        [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
        [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr VirtualAllocEx(IntPtr h,IntPtr addr,UIntPtr size,uint type,uint protect);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool VirtualFreeEx(IntPtr h,IntPtr addr,UIntPtr size,uint type);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool WriteProcessMemory(IntPtr h,IntPtr addr,byte[] buf,UIntPtr size,out UIntPtr written);
        [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr CreateRemoteThread(IntPtr h,IntPtr attr,UIntPtr stack,IntPtr start,IntPtr param,uint flags,IntPtr id);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h,uint ms);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeThread(IntPtr h,out uint code);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll",CharSet=CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr mod,string name);
    }
}
