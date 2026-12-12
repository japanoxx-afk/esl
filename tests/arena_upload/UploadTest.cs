using System;
using System.IO;
using System.Linq;

// ArenaUpload.Scan 시험: run.py 가 만든 리플레이 폴더를 가짜 전적 사이트로 올리고 결과를 한 줄씩 출력합니다.
namespace Esl {
    static class ArenaSecret { internal const string Token="test-token"; }
    static class UploadTest {
        static int Main(string[] args) {
            var lines=ArenaUpload.Scan(args[0],args[1],"test-token",DateTime.UtcNow.AddMinutes(5));
            foreach(var l in lines.OrderBy(x=>x))Console.WriteLine(l);
            Console.WriteLine("--");
            foreach(var l in ArenaUpload.Scan(args[0],args[1],"test-token",DateTime.UtcNow.AddMinutes(5)))Console.WriteLine("again "+l);
            return 0;
        }
    }
}
