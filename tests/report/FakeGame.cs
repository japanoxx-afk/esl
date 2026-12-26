using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

// 가짜 게임: FAKE_GAME 값에 따라 진짜 게임이 바로 끝나는 모습을 흉내 냅니다.
static class FakeGame {
    [DllImport("kernel32.dll")] static extern IntPtr CreateFileMappingA(IntPtr file,IntPtr sec,uint protect,uint high,uint low,byte[] name);
    [DllImport("kernel32.dll")] static extern int GetLastError();
    static int Main() {
        switch(Environment.GetEnvironmentVariable("FAKE_GAME")) {
            case "core":
                File.AppendAllText("ESL_error.log","pid="+Process.GetCurrentProcess().Id+" owner=8 error=Preflight mismatch: test\r\n");
                return 238;
            case "crash": return unchecked((int)0xC0000005);
            case "single": // 진짜 게임의 0x4637E0 과 같은 검사
                CreateFileMappingA(new IntPtr(-1),IntPtr.Zero,4,0,1024,new byte[]{0xC1,0xB6,0xBC,0xB1,0xC0,0xC7,0xB9,0xDD,0xB0,0xDD,0});
                return Marshal.GetLastWin32Error()==0&&GetLastError()!=0xb7?7:0;
        }
        return 0;
    }
}
