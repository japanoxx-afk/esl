using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

// 게임이 바로 끝날 때의 진단(GameSession·LaunchTrace·GameInstance)과 에러리포트(ErrorReport) 시험. run.py 가 부릅니다.
//   ReportTest <가짜 게임 폴더> <리포트 주소> [리플레이]
namespace Esl {
    static class ReportTest {
        static LaunchTrace Launch(string folder,string mode) {
            Environment.SetEnvironmentVariable("FAKE_GAME",mode);
            using(var s=new GameSession()) {
                try { s.Start(folder,false,null,new Settings{SkipIntro=false,WideScreen=false,Windowed=false}); Console.WriteLine(mode+": started"); }
                catch(GameExitedException ex) { Console.WriteLine(mode+": code="+ex.Trace.ExitCode+" self="+ex.Trace.SelfExit+" held="+ex.Trace.HeldAfter+" core="+ex.Trace.CoreError); Console.WriteLine("  "+ex.Message.Replace("\n"," | ")); }
                return s.Trace;
            }
        }
        [DllImport("kernel32.dll")] static extern IntPtr CreateFileMappingA(IntPtr file,IntPtr sec,uint protect,uint high,uint low,byte[] name);

        static int Main(string[] args) {
            Console.OutputEncoding=new UTF8Encoding(false);
            LaunchTrace last=null;
            if(args[0]!="-") {
                Console.WriteLine("held before: "+GameInstance.Held());
                Launch(args[0],"exit0"); Launch(args[0],"core"); Launch(args[0],"crash");
                CreateFileMappingA(new IntPtr(-1),IntPtr.Zero,4,0,1024,new byte[]{0xC1,0xB6,0xBC,0xB1,0xC0,0xC7,0xB9,0xDD,0xB0,0xDD,0});
                Console.WriteLine("held after: "+GameInstance.Held());
                last=Launch(args[0],"single");
            }
            var source=new ReportSource{GameFolder=args[0]=="-"?null:args[0],Settings=new Settings(),Launch=last};
            var report=ErrorReport.Build(source,"error","시험 설명",new ReportError{Title="게임 실행 중 문제가 생겼습니다.",Message="시험"},args.Length>2?args[2]:null);
            Console.WriteLine(ErrorReport.Preview(report));
            var sent=ErrorReport.Send(report,args[1]);
            Console.WriteLine("SENT "+sent.Id+" "+sent.Share);
            try { ErrorReport.Send(report,args[1]+"/none"); Console.WriteLine("BAD: no error"); } catch(ReportException ex) { Console.WriteLine("REFUSED "+ex.Message); }
            return 0;
        }
    }
}
