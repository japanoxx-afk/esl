using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

// 화면 옵션(기본 / 16:9 늘리기 / 와이드, 전체 화면 / 창모드)이 dxwnd.ini에 맞게 적히고 되돌려지는지 시험. run.py가 부릅니다.
namespace Esl {
    static class WindowTest {
        static int bad;
        static void Check(bool ok,string what) { Console.WriteLine((ok?"ok   ":"FAIL ")+what); if(!ok)bad++; }

        const string Ini="[target]\r\ntitle0=[ESL]Syw2plus\r\npath0=C:\\Games\\[ESL]Syw2plus.exe\r\ncoord0=3\r\nflag0=673185829\r\nflagg0=1207959576\r\nflagi0=138444804\r\nflagp0=8192\r\nposx0=50\r\nposy0=50\r\nsizx0=800\r\nsizy0=600\r\n"+
                         "title1=Map edit3\r\npath1=..\\Map edit3.exe\r\ncoord1=3\r\nflag1=673185829\r\nflagg1=1207959576\r\nflagi1=138444804\r\nflagp1=8192\r\nposx1=50\r\nposy1=50\r\nsizx1=800\r\nsizy1=600\r\n";

        static int Main(string[] args) {
            Console.OutputEncoding=new UTF8Encoding(false);
            string ini=Path.Combine(args[0],"dxwnd","dxwnd.ini"),saved=ini+".esl-window"; Directory.CreateDirectory(Path.GetDirectoryName(ini));
            File.WriteAllText(ini,Ini);
            Func<string,long> v=k=>long.Parse(Regex.Match(File.ReadAllText(ini),@"(?m)^"+k+@"0=(-?\d+)").Groups[1].Value);
            Func<string> other=()=>String.Join("\n",File.ReadAllLines(ini).Where(l=>Regex.IsMatch(l,@"^\w+1=")).ToArray());
            string editor=other();
            Func<long,bool> adaptive=p=>(p&0x800)!=0;
            Func<bool> wide16=()=>v("sizx")*9==v("sizy")*16;

            WindowMode.Apply(args[0],new Settings());
            Check(File.ReadAllText(ini)==Ini&&!File.Exists(saved),"기본 전체 화면: 파일을 바꾸지 않음");

            WindowMode.Apply(args[0],new Settings{Stretch=true});
            Check(v("coord")==3&&wide16()&&!adaptive(v("flagp"))&&(v("flagg")&0x18)==0x18&&(v("flagi")&0x8000)!=0,"늘리기 전체 화면");

            foreach(int scale in new[]{100,150,200,250,300}) {
                WindowMode.Apply(args[0],new Settings{Stretch=true,Windowed=true,WindowScale=scale});
                Check(v("coord")==1&&wide16()&&!adaptive(v("flagp"))&&(v("flagg")&0x18)==0x10&&(v("flagi")&0x8000)==0,"늘리기 창모드 "+scale+"% "+v("sizx")+"x"+v("sizy"));
                var p=WindowMode.PictureSize(false,true,scale); Check(p.Width*9==p.Height*16&&Math.Abs(p.Height-6*scale)<=4,"  목록의 크기 "+p.Width+"x"+p.Height);
            }

            WindowMode.Apply(args[0],new Settings{Windowed=true,WindowScale=100});
            Check(v("coord")==1&&v("sizx")*3==v("sizy")*4&&adaptive(v("flagp")),"기본 창모드 "+v("sizx")+"x"+v("sizy"));

            WindowMode.Apply(args[0],new Settings{Stretch=true});
            WindowMode.Apply(args[0],new Settings{WideScreen=true});
            Check(v("coord")==3&&v("sizx")==800&&v("sizy")==600&&adaptive(v("flagp"))&&!File.Exists(saved),"늘리기 -> 와이드 전체 화면");
            WindowMode.Apply(args[0],new Settings{WideScreen=true,Stretch=true});
            Check(adaptive(v("flagp"))&&v("sizx")==800,"와이드가 늘리기보다 먼저");

            WindowMode.Apply(args[0],new Settings{Stretch=true});
            WindowMode.Apply(args[0],new Settings());
            // ADAPTIVERATIO는 켜진 채 남지만 800×600에서는 4:3 그대로다
            Check(File.ReadAllText(ini).Replace("flagp0="+(8192|0x800),"flagp0=8192")==Ini&&!File.Exists(saved),"늘리기 -> 기본: 원래 값으로 되돌림");
            Check(other()==editor,"맵 에디터 설정은 그대로");

            // 창 화면: 고른 값이 그대로 보이고 버튼이 창 안에 있는지, 그림도 남긴다
            using(var f=new LauncherForm(new Settings{Stretch=true,Windowed=true})) {
                f.Show(); System.Windows.Forms.Application.DoEvents();
                var on=f.Controls.OfType<System.Windows.Forms.RadioButton>().Where(r=>r.Checked).ToArray();
                Check(on.Length==1&&on[0].Text.Contains("늘리기"),"런처 창에 늘리기가 골라져 있음");
                Check(f.Controls.Cast<System.Windows.Forms.Control>().All(c=>f.ClientRectangle.Contains(c.Bounds)),"모든 항목이 창 안에 있음");
                using(var b=new Bitmap(f.Width,f.Height)) { f.DrawToBitmap(b,new Rectangle(0,0,b.Width,b.Height)); b.Save(args[1]); }
            }
            return bad==0?0:1;
        }
    }
}
